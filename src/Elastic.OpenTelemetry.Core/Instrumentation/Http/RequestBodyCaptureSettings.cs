// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Configuration.Parsers;

namespace Elastic.OpenTelemetry.Instrumentation.Http;

/// <summary>
/// The immutable request body capture policy: the effective <c>capture_body</c> options.
/// </summary>
internal sealed class RequestBodyCaptureSettings
{
	/// <summary>
	/// The span attribute the captured text is written to.
	/// </summary>
	internal const string AttributeName = "http.request.body.content";

	/// <summary>
	/// The scope of HTTP server request body capture, the only scope EDOT .NET supports.
	/// </summary>
	internal const string HttpServerRequestScope = "http.server.request";

	internal const int DefaultMaxSize = 1024;

	internal const string FormMediaType = "application/x-www-form-urlencoded";

	internal static readonly string[] DefaultScopes = [HttpServerRequestScope];

	internal static readonly string[] DefaultHttpMediaTypes = ["text/*", "*/json", "*+json", "*/xml", "*+xml", "*/yaml", "*+yaml"];

	internal static RequestBodyCaptureSettings Disabled { get; } = new(false, DefaultScopes, DefaultMaxSize, DefaultHttpMediaTypes);

	private readonly WildcardPattern[] _mediaTypePatterns;

	private RequestBodyCaptureSettings(bool enabled, string[] scopes, int maxSize, string[] httpMediaTypes)
	{
		Enabled = enabled;
		Scopes = scopes;
		MaxSize = maxSize;
		HttpMediaTypes = httpMediaTypes;

		_mediaTypePatterns = new WildcardPattern[httpMediaTypes.Length];
		for (var i = 0; i < httpMediaTypes.Length; i++)
			_mediaTypePatterns[i] = new(httpMediaTypes[i], ignoreAsciiCase: true);

		CapturesHttpServerRequests = enabled && MatchesHttpServerRequestScope(scopes);
	}

	/// <summary>
	/// The configured <c>enabled</c> value.
	/// </summary>
	internal bool Enabled { get; }

	/// <summary>
	/// The configured scope patterns.
	/// </summary>
	internal string[] Scopes { get; }

	/// <summary>
	/// The maximum number of body bytes captured before decoding; always 1 or more.
	/// </summary>
	internal int MaxSize { get; }

	/// <summary>
	/// The normalised media type patterns.
	/// </summary>
	internal string[] HttpMediaTypes { get; }

	/// <summary>
	/// <c>true</c> when HTTP server request bodies are captured: capture is enabled and a scope pattern matches
	/// <see cref="HttpServerRequestScope"/>.
	/// </summary>
	internal bool CapturesHttpServerRequests { get; }

	/// <summary>
	/// <c>true</c> when capture is active and a media type pattern matches form data, which is captured without redaction.
	/// </summary>
	internal bool CapturesFormData => CapturesHttpServerRequests && MatchesMediaType(FormMediaType);

	/// <summary>
	/// Creates the policy from parsed values. A <c>null</c> value, or a max size below 1, selects the default. The arrays
	/// are retained and must not be mutated afterwards.
	/// </summary>
	internal static RequestBodyCaptureSettings Create(bool? enabled, string[]? scopes, int? maxSize, string[]? httpMediaTypes)
	{
		var effectiveEnabled = enabled ?? false;
		var effectiveScopes = scopes ?? DefaultScopes;
		var effectiveMaxSize = maxSize is >= 1 ? maxSize.Value : DefaultMaxSize;
		var effectiveMediaTypes = httpMediaTypes ?? DefaultHttpMediaTypes;

		return !effectiveEnabled &&
			ReferenceEquals(effectiveScopes, DefaultScopes) &&
			effectiveMaxSize == DefaultMaxSize &&
			ReferenceEquals(effectiveMediaTypes, DefaultHttpMediaTypes)
			? Disabled
			: new(effectiveEnabled, effectiveScopes, effectiveMaxSize, effectiveMediaTypes);
	}

	/// <summary>
	/// <c>true</c> when a media type pattern matches the whole of <paramref name="mediaType"/>, ignoring ASCII case.
	/// </summary>
	internal bool MatchesMediaType(string mediaType)
	{
		foreach (var pattern in _mediaTypePatterns)
		{
			if (pattern.IsMatch(mediaType.AsSpan()))
				return true;
		}

		return false;
	}

	/// <summary>
	/// <c>true</c> when both policies capture the same bodies in the same way. Two inactive policies are the same,
	/// whatever their other values.
	/// </summary>
	internal bool HasSamePolicy(RequestBodyCaptureSettings other) =>
		ReferenceEquals(this, other) ||
		(!CapturesHttpServerRequests && !other.CapturesHttpServerRequests) ||
		(CapturesHttpServerRequests == other.CapturesHttpServerRequests &&
		 MaxSize == other.MaxSize &&
		 OrdinalStringListComparer.Instance.Equals(HttpMediaTypes, other.HttpMediaTypes));

	/// <summary>
	/// A one-line description of the policy for diagnostics.
	/// </summary>
	internal string Describe() =>
		CapturesHttpServerRequests
			? $"enabled, max size {MaxSize} bytes, HTTP media types [{ListValueParser.Format(HttpMediaTypes)}]"
			: "disabled";

	private static bool MatchesHttpServerRequestScope(string[] scopes)
	{
		foreach (var scope in scopes)
		{
			if (new WildcardPattern(scope).IsMatch(HttpServerRequestScope.AsSpan()))
				return true;
		}

		return false;
	}
}
