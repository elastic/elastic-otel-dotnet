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
/// Immutable HTTP server header-capture policy: the normalised request and response header names and their
/// precomputed attribute keys.
/// </summary>
internal sealed class HttpServerCaptureSettings
{
	internal const string RequestHeaderAttributePrefix = "http.request.header.";
	internal const string ResponseHeaderAttributePrefix = "http.response.header.";

	internal static HttpServerCaptureSettings Empty { get; } = new([], []);

	private HttpServerCaptureSettings(string[] requestHeaderNames, string[] responseHeaderNames)
	{
		RequestHeaderNames = requestHeaderNames;
		ResponseHeaderNames = responseHeaderNames;
		RequestHeaders = CreateCapturedHeaders(requestHeaderNames, RequestHeaderAttributePrefix);
		ResponseHeaders = CreateCapturedHeaders(responseHeaderNames, ResponseHeaderAttributePrefix);
		IsEnabled = requestHeaderNames.Length > 0 || responseHeaderNames.Length > 0;
	}

	internal string[] RequestHeaderNames { get; }
	internal string[] ResponseHeaderNames { get; }

	internal CapturedHeader[] RequestHeaders { get; }
	internal CapturedHeader[] ResponseHeaders { get; }

	/// <summary>
	/// <c>true</c> when at least one request or response header is configured for capture.
	/// </summary>
	internal bool IsEnabled { get; }

	/// <summary>
	/// Creates the capture policy from already-normalised name lists. <c>null</c> is treated as an empty list.
	/// The arrays are retained and must not be mutated afterwards.
	/// </summary>
	internal static HttpServerCaptureSettings Create(string[]? requestHeaderNames, string[]? responseHeaderNames)
	{
		requestHeaderNames ??= [];
		responseHeaderNames ??= [];

		return requestHeaderNames.Length == 0 && responseHeaderNames.Length == 0
			? Empty
			: new(requestHeaderNames, responseHeaderNames);
	}

	internal static HttpServerCaptureSettings FromOptions(CompositeElasticOpenTelemetryOptions options) =>
		Create(options.HttpServerCaptureRequestHeaders, options.HttpServerCaptureResponseHeaders);

	/// <summary>
	/// <c>true</c> when both policies capture the same request and response header names in the same order.
	/// </summary>
	internal bool HasSameHeaderLists(HttpServerCaptureSettings other) =>
		ReferenceEquals(this, other) ||
		(HeaderNameNormalizer.ListEquals(RequestHeaderNames, other.RequestHeaderNames) &&
		 HeaderNameNormalizer.ListEquals(ResponseHeaderNames, other.ResponseHeaderNames));

	internal static string FormatNames(string[] names) => string.Join(", ", names);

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
			if (!IsToken(name))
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

	/// <summary>
	/// Ordinal, order-sensitive list equality. <c>null</c> equals only <c>null</c>, so "not set" and an explicit
	/// empty list remain distinct.
	/// </summary>
	internal static bool ListEquals(string[]? left, string[]? right)
	{
		if (ReferenceEquals(left, right))
			return true;

		if (left is null || right is null || left.Length != right.Length)
			return false;

		for (var i = 0; i < left.Length; i++)
		{
			if (!string.Equals(left[i], right[i], StringComparison.Ordinal))
				return false;
		}

		return true;
	}

	/// <summary>
	/// A hash consistent with <see cref="ListEquals"/>.
	/// </summary>
	internal static int ListHashCode(string[]? names)
	{
		if (names is null)
			return 0;

		unchecked
		{
			var hash = 17;
			foreach (var name in names)
				hash = (hash * 31) + StringComparer.Ordinal.GetHashCode(name);

			// Keeps an explicit empty list distinct from null.
			return (hash * 31) + names.Length + 1;
		}
	}

	// The RFC 9110 token grammar: one or more tchar.
	internal static bool IsToken(string name)
	{
		if (name.Length == 0)
			return false;

		foreach (var c in name)
		{
			var isTokenChar = c switch
			{
				>= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' => true,
				'!' or '#' or '$' or '%' or '&' or '\'' or '*' or '+' or '-' or '.' or '^' or '_' or '`' or '|' or '~' => true,
				_ => false
			};

			if (!isTokenChar)
				return false;
		}

		return true;
	}
}

/// <summary>
/// The header-capture lifecycle owned by one components instance: the tracing settings it reads, whether capture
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
	private int _handlerFailureLogged;
	private int _integratedPipelineWarningLogged;

	internal SettingsHolder<TraceRuntimeSettings> TraceSettings { get; } = traceSettings;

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
				settings.IsEnabled ? LogLevel.Information : LogLevel.Debug,
				settings.IsEnabled ? "enabled" : "disabled",
				HttpServerCaptureSettings.FormatNames(settings.RequestHeaderNames),
				HttpServerCaptureSettings.FormatNames(settings.ResponseHeaderNames));

#if NETSTANDARD2_0
			if (settings.IsEnabled)
				logger.LogHttpServerCaptureUnsupportedTarget("netstandard2.0");
#elif NETSTANDARD2_1
			if (settings.IsEnabled)
				logger.LogHttpServerCaptureUnsupportedTarget("netstandard2.1");
#endif
		}

		WarnCredentialHeaders(logger, settings);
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
