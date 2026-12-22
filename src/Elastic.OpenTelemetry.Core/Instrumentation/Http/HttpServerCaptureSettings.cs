// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Configuration.Parsers;
using Elastic.OpenTelemetry.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Elastic.OpenTelemetry.Instrumentation.Http;

/// <summary>
/// A configured header name and the span attribute key it is captured under.
/// </summary>
internal readonly struct CapturedHeader(string name, string attributeKey)
{
	internal string Name { get; } = name;
	internal string AttributeKey { get; } = attributeKey;
}

/// <summary>
/// Immutable HTTP server capture policy: the normalised request and response header names with their precomputed
/// attribute keys, and the request body capture policy.
/// </summary>
internal sealed class HttpServerCaptureSettings
{
	internal const string RequestHeaderAttributePrefix = "http.request.header.";
	internal const string ResponseHeaderAttributePrefix = "http.response.header.";

	internal static HttpServerCaptureSettings Empty { get; } = new([], [], RequestBodyCaptureSettings.Disabled);

	private HttpServerCaptureSettings(string[] requestHeaderNames, string[] responseHeaderNames, RequestBodyCaptureSettings requestBody)
	{
		RequestHeaderNames = requestHeaderNames;
		ResponseHeaderNames = responseHeaderNames;
		RequestHeaders = CreateCapturedHeaders(requestHeaderNames, RequestHeaderAttributePrefix);
		ResponseHeaders = CreateCapturedHeaders(responseHeaderNames, ResponseHeaderAttributePrefix);
		RequestBody = requestBody;
		IsHeaderCaptureEnabled = requestHeaderNames.Length > 0 || responseHeaderNames.Length > 0;
		IsEnabled = IsHeaderCaptureEnabled || requestBody.CapturesHttpServerRequests;
	}

	internal string[] RequestHeaderNames { get; }
	internal string[] ResponseHeaderNames { get; }

	internal CapturedHeader[] RequestHeaders { get; }
	internal CapturedHeader[] ResponseHeaders { get; }

	/// <summary>
	/// The request body capture policy.
	/// </summary>
	internal RequestBodyCaptureSettings RequestBody { get; }

	/// <summary>
	/// <c>true</c> when at least one request or response header is configured for capture.
	/// </summary>
	internal bool IsHeaderCaptureEnabled { get; }

	/// <summary>
	/// <c>true</c> when any header is configured for capture or request body capture is active.
	/// </summary>
	internal bool IsEnabled { get; }

	/// <summary>
	/// Creates the capture policy from already-normalised name lists. <c>null</c> is treated as an empty list, and a
	/// <c>null</c> request body policy as disabled. The arrays are retained and must not be mutated afterwards.
	/// </summary>
	internal static HttpServerCaptureSettings Create(string[]? requestHeaderNames, string[]? responseHeaderNames, RequestBodyCaptureSettings? requestBody = null)
	{
		requestHeaderNames ??= [];
		responseHeaderNames ??= [];
		requestBody ??= RequestBodyCaptureSettings.Disabled;

		return requestHeaderNames.Length == 0 && responseHeaderNames.Length == 0 && ReferenceEquals(requestBody, RequestBodyCaptureSettings.Disabled)
			? Empty
			: new(requestHeaderNames, responseHeaderNames, requestBody);
	}

	internal static HttpServerCaptureSettings FromOptions(CompositeElasticOpenTelemetryOptions options) =>
		Create(
			options.HttpServerCaptureRequestHeaders,
			options.HttpServerCaptureResponseHeaders,
			RequestBodyCaptureSettings.Create(options.CaptureBodyEnabled, options.CaptureBodyScopes, options.CaptureBodyMaxSize, options.CaptureBodyHttpMediaTypes));

	/// <summary>
	/// <c>true</c> when both policies capture the same request and response header names in the same order, and the
	/// same request bodies.
	/// </summary>
	internal bool HasSamePolicy(HttpServerCaptureSettings other) =>
		ReferenceEquals(this, other) ||
		(OrdinalStringListComparer.Instance.Equals(RequestHeaderNames, other.RequestHeaderNames) &&
		 OrdinalStringListComparer.Instance.Equals(ResponseHeaderNames, other.ResponseHeaderNames) &&
		 RequestBody.HasSamePolicy(other.RequestBody));

	private static CapturedHeader[] CreateCapturedHeaders(string[] names, string prefix)
	{
		if (names.Length == 0)
			return [];

		var headers = new CapturedHeader[names.Length];
		for (var i = 0; i < names.Length; i++)
			headers[i] = new(names[i], prefix + names[i]);

		return headers;
	}
}

/// <summary>
/// Normalises configured HTTP header names. Every configuration source uses this, so the same input produces the
/// same list and the same diagnostics regardless of where it came from.
/// </summary>
internal static class HeaderNameNormalizer
{
	/// <summary>
	/// Normalises a comma-separated value (environment variable, central configuration or scalar
	/// <c>IConfiguration</c> value).
	/// </summary>
	/// <returns>
	/// <c>null</c> when the value is not set (null, empty or only trim characters); otherwise a new array owned by
	/// the caller, empty when no header name survives (an explicit empty list).
	/// </returns>
	internal static string[]? NormalizeCommaSeparated(
		string? value,
		string settingKey,
		ConfigSource source,
		ICollection<ConfigParsingDiagnostic>? diagnostics) =>
		ListValueParser.ParseCommaSeparated(value) is { } entries
			? ApplyHeaderNameRules(entries, settingKey, source, diagnostics)
			: null;

	/// <summary>
	/// Normalises a list value (an <c>IConfiguration</c> array section or a list set through options). Each item is one
	/// entry and is never split at commas.
	/// </summary>
	/// <returns>A new array owned by the caller; empty when no header name survives.</returns>
	internal static string[] Normalize(
		IEnumerable<string?> items,
		string settingKey,
		ConfigSource source,
		ICollection<ConfigParsingDiagnostic>? diagnostics) =>
		ApplyHeaderNameRules(ListValueParser.ParseList(items), settingKey, source, diagnostics);

	/// <summary>
	/// Applies the header name rules to already parsed (trimmed, non-empty) entries: drops a bare <c>*</c> (reserved)
	/// and names which are not valid RFC 9110 tokens, then lower-cases and de-duplicates, preserving first-seen order.
	/// A kept name that contains <c>*</c> is reported once, because it is matched literally and not as a wildcard.
	/// </summary>
	private static string[] ApplyHeaderNameRules(
		string[] entries,
		string settingKey,
		ConfigSource source,
		ICollection<ConfigParsingDiagnostic>? diagnostics)
	{
		List<string>? names = null;
		HashSet<string>? seen = null;

		foreach (var name in entries)
		{
			if (name == "*")
			{
				diagnostics?.Add(new(ConfigParsingDiagnosticKind.HeaderNameWildcardIgnored, settingKey, source, name));
				continue;
			}

			// Validate before case folding so that a non-ASCII character cannot fold into an accepted ASCII name.
			if (!HttpTokens.IsToken(name.AsSpan()))
			{
				diagnostics?.Add(new(ConfigParsingDiagnosticKind.InvalidHeaderName, settingKey, source, name));
				continue;
			}

			var lowerCaseName = name.ToLowerInvariant();

			seen ??= [with(StringComparer.Ordinal)];
			if (!seen.Add(lowerCaseName))
				continue;

			// A name is exact and '*' is a valid token character, so the name is kept. Without this report an entry
			// such as "x-forwarded-*" would match no header and give no sign of why.
			if (name.IndexOf('*') >= 0)
				diagnostics?.Add(new(ConfigParsingDiagnosticKind.HeaderNameAsteriskIsLiteral, settingKey, source, name));

			(names ??= []).Add(lowerCaseName);
		}

		return names?.ToArray() ?? [];
	}
}

/// <summary>
/// The HTTP server header and request body capture lifecycle owned by one components instance: the tracing settings it reads, whether capture
/// is still active, and the once-only diagnostic flags shared by its Core subscriber and Framework enrichers.
/// </summary>
/// <remarks>
/// Capture callbacks check <see cref="IsActive"/> first and then read
/// <c>TraceSettings.Current.HttpServerCapture</c> once. <see cref="Deactivate"/> is permanent and independent of
/// freezing the settings holder, so retained delegates cannot be revived by a later swap.
/// </remarks>
internal sealed class HttpServerCaptureRegistration(SettingsHolder<TraceRuntimeSettings> traceSettings)
{
	private static readonly string[] CredentialHeaderNames = ["authorization", "proxy-authorization", "cookie", "set-cookie"];

	private readonly int[] _credentialWarningLogged = new int[CredentialHeaderNames.Length];
	private int _inactive;
	private int _configurationLogged;
	private int _formWarningLogged;
	private int _handlerFailureLogged;
	private int _integratedPipelineWarningLogged;
#if NET
	private volatile bool _hasStartedRequestBodyCapture;
#endif

	internal SettingsHolder<TraceRuntimeSettings> TraceSettings { get; } = traceSettings;

#if NETFRAMEWORK
	/// <summary>
	/// The Activity custom property under which ASP.NET (.NET Framework) body capture keeps its per-request state. Unique
	/// to this registration, so each registration only ever sees its own state.
	/// </summary>
	internal string RequestBodyStatePropertyName { get; } = $"Elastic.OpenTelemetry.RequestBodyCapture.{Guid.NewGuid():N}";
#endif

#if NET
	/// <summary>
	/// <c>true</c> once ASP.NET Core request body capture has been installed on a request through this registration.
	/// Until then no request can carry capture state to clean up, so the end of a request need not touch it.
	/// </summary>
	internal bool HasStartedRequestBodyCapture => _hasStartedRequestBodyCapture;

	internal void MarkRequestBodyCaptureStarted() => _hasStartedRequestBodyCapture = true;
#endif

	internal bool IsActive => Volatile.Read(ref _inactive) == 0;

	internal void Deactivate() => Volatile.Write(ref _inactive, 1);

	/// <summary>
	/// Returns <c>true</c> exactly once, for the first capture failure reported through this registration.
	/// </summary>
	internal bool TryClaimHandlerFailureLog() => Interlocked.Exchange(ref _handlerFailureLogged, 1) == 0;

	/// <summary>
	/// Returns <c>true</c> exactly once, for the first response skipped because the IIS pipeline is not integrated.
	/// </summary>
	internal bool TryClaimIntegratedPipelineWarning() => Interlocked.Exchange(ref _integratedPipelineWarningLogged, 1) == 0;

	/// <summary>
	/// Logs the effective capture configuration once per registration, and a credential warning once per
	/// configured credential header name.
	/// </summary>
	internal void LogEffectiveConfiguration(ILogger logger)
	{
		var settings = TraceSettings.Current.HttpServerCapture;

		if (Interlocked.Exchange(ref _configurationLogged, 1) == 0)
		{
			logger.LogHttpServerCaptureConfigured(
				settings.IsHeaderCaptureEnabled ? LogLevel.Information : LogLevel.Debug,
				settings.IsHeaderCaptureEnabled ? "enabled" : "disabled",
				ListValueParser.Format(settings.RequestHeaderNames),
				ListValueParser.Format(settings.ResponseHeaderNames));

			var requestBody = settings.RequestBody;
			logger.LogHttpServerBodyCaptureConfigured(
				requestBody.CapturesHttpServerRequests ? LogLevel.Information : LogLevel.Debug,
				requestBody.CapturesHttpServerRequests ? "enabled" : "disabled",
				requestBody.Enabled,
				ListValueParser.Format(requestBody.Scopes),
				requestBody.MaxSize,
				ListValueParser.Format(requestBody.HttpMediaTypes));

#if NETSTANDARD2_0
			if (settings.IsEnabled)
				logger.LogHttpServerCaptureUnsupportedTarget("netstandard2.0");
#elif NETSTANDARD2_1
			if (settings.IsEnabled)
				logger.LogHttpServerCaptureUnsupportedTarget("netstandard2.1");
#endif
		}

		WarnCredentialHeaders(logger, settings);
		WarnFormDataCapture(logger, settings);
	}

	/// <summary>
	/// Warns once per registration when the body capture policy admits form data, which is captured without redaction.
	/// </summary>
	internal void WarnFormDataCapture(ILogger logger, HttpServerCaptureSettings settings)
	{
		if (settings.RequestBody.CapturesFormData && Interlocked.Exchange(ref _formWarningLogged, 1) == 0)
			logger.LogHttpServerBodyCaptureFormMediaType();
	}

	/// <summary>
	/// Logs a warning once per credential header name present in <paramref name="settings"/>. Call outside any
	/// configuration or components lock, including after a committed live policy change.
	/// </summary>
	internal void WarnCredentialHeaders(ILogger logger, HttpServerCaptureSettings settings)
	{
		if (!settings.IsEnabled)
			return;

		for (var i = 0; i < CredentialHeaderNames.Length; i++)
		{
			var name = CredentialHeaderNames[i];

			if (Array.IndexOf(settings.RequestHeaderNames, name) < 0 && Array.IndexOf(settings.ResponseHeaderNames, name) < 0)
				continue;

			if (Interlocked.Exchange(ref _credentialWarningLogged[i], 1) == 0)
				logger.LogHttpServerCaptureCredentialHeader(name);
		}
	}
}
