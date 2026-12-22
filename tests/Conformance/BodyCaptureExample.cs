// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Text;
using System.Text.Json;
using Elastic.OpenTelemetry.Instrumentation.Http;

namespace Elastic.OpenTelemetry.Tests.Conformance;

/// <summary>
/// One case of the cross-EDOT <c>http-request-body-capture/examples.json</c>, vendored as
/// <c>tests/Conformance/CrossEdot/http_request_body_capture_examples.json</c>. Linked into the modern and the .NET
/// Framework test projects, so both integrations are driven by the same cases.
/// </summary>
internal sealed class BodyCaptureExample
{
	private static readonly Lazy<IReadOnlyList<BodyCaptureExample>> Examples = new(Load);

	private BodyCaptureExample(JsonElement defaults, JsonElement example)
	{
		Name = example.GetProperty("name").GetString()!;
		Requirement = OptionalString(example, "requirement");
		Notes = OptionalString(example, "notes");

		var hasConfig = example.TryGetProperty("config", out var config);
		HasConfigOverride = hasConfig;

		JsonElement Setting(string name) => hasConfig && config.TryGetProperty(name, out var value) ? value : defaults.GetProperty(name);

		Enabled = Setting("enabled").GetBoolean();
		Scopes = [.. Setting("scopes").EnumerateArray().Select(e => e.GetString()!)];
		MaxSize = Setting("max_size").GetInt32();
		HttpMediaTypes = [.. Setting("http_media_types").EnumerateArray().Select(e => e.GetString()!)];

		var request = example.GetProperty("request");
		Headers = [.. request.GetProperty("headers").EnumerateObject().Select(p => new KeyValuePair<string, string>(p.Name, p.Value.GetString()!))];

		Body = request.TryGetProperty("body_utf8", out var utf8)
			? Encoding.UTF8.GetBytes(utf8.GetString()!)
			: Convert.FromBase64String(request.GetProperty("body_base64").GetString()!);

		SpanRecording = !example.TryGetProperty("span_recording", out var recording) || recording.GetBoolean();

		var expected = example.GetProperty("expected");
		Captured = expected.GetProperty("captured").GetBoolean();
		Content = OptionalString(expected, "content");
		Reason = OptionalString(expected, "reason");
	}

	/// <summary>Every case, in file order.</summary>
	internal static IReadOnlyList<BodyCaptureExample> All => Examples.Value;

	/// <summary>The case named <paramref name="name"/>.</summary>
	internal static BodyCaptureExample Named(string name) => All.Single(e => e.Name == name);

	internal string Name { get; }

	/// <summary>The requirement level of the behaviour the case shows (MAY, SHOULD), when it is not a MUST.</summary>
	internal string? Requirement { get; }

	internal string? Notes { get; }

	/// <summary><c>true</c> when the case overrides any of the default configuration.</summary>
	internal bool HasConfigOverride { get; }

	internal bool Enabled { get; }

	internal string[] Scopes { get; }

	/// <summary>The configured value as written, which may be invalid (zero or negative).</summary>
	internal int MaxSize { get; }

	internal string[] HttpMediaTypes { get; }

	/// <summary>The request headers, names as written.</summary>
	internal IReadOnlyList<KeyValuePair<string, string>> Headers { get; }

	internal byte[] Body { get; }

	/// <summary><c>false</c> when the span is not recording (sampled out).</summary>
	internal bool SpanRecording { get; }

	internal bool Captured { get; }

	/// <summary>The expected attribute value when <see cref="Captured"/>.</summary>
	internal string? Content { get; }

	/// <summary>The cross-EDOT reason the body is not captured, when it is not.</summary>
	internal string? Reason { get; }

	/// <summary>The <c>Content-Type</c> header value, matched case-insensitively by name.</summary>
	internal string? ContentType => Header("Content-Type");

	/// <summary>The <c>Content-Encoding</c> header value, matched case-insensitively by name.</summary>
	internal string? ContentEncoding => Header("Content-Encoding");

	/// <summary>
	/// The case's configuration as EDOT environment variables. Values are passed as written, so invalid ones go through
	/// the same parsing and diagnostics as a user's.
	/// </summary>
	internal Dictionary<string, string> EnvironmentVariables => new()
	{
		[Elastic.OpenTelemetry.Configuration.EnvironmentVariables.ELASTIC_OTEL_CAPTURE_BODY_ENABLED] = Enabled ? "true" : "false",
		[Elastic.OpenTelemetry.Configuration.EnvironmentVariables.ELASTIC_OTEL_CAPTURE_BODY_SCOPES] = string.Join(",", Scopes),
		[Elastic.OpenTelemetry.Configuration.EnvironmentVariables.ELASTIC_OTEL_CAPTURE_BODY_MAX_SIZE] = MaxSize.ToString(System.Globalization.CultureInfo.InvariantCulture),
		[Elastic.OpenTelemetry.Configuration.EnvironmentVariables.ELASTIC_OTEL_CAPTURE_BODY_HTTP_MEDIA_TYPES] = string.Join(",", HttpMediaTypes),
	};

	/// <summary>
	/// The case's configuration as the options API. Values are passed as written, so an invalid max size goes through
	/// the options validation.
	/// </summary>
	internal CaptureBodyOptions Options => new()
	{
		Enabled = Enabled,
		Scopes = Scopes,
		MaxSize = MaxSize,
		HttpMediaTypes = HttpMediaTypes
	};

	/// <summary>
	/// The EDOT skip reasons that implement the case's cross-EDOT <see cref="Reason"/>. Empty when the request is not
	/// considered for capture at all (feature disabled, span not recording, no body), so no skip is reported.
	/// </summary>
	/// <exception cref="InvalidOperationException">An upstream reason that EDOT .NET does not yet map.</exception>
	internal RequestBodyCaptureSkipReason[] ExpectedSkipReasons => Reason switch
	{
		null => [],
		"feature disabled" or "span not recording" or "empty body" => [],
		"missing or invalid Content-Type" => [RequestBodyCaptureSkipReason.InvalidContentType],
		_ when Reason.StartsWith("media type does not match", StringComparison.Ordinal) => [RequestBodyCaptureSkipReason.MediaTypeNotMatched],
		"multipart" => [RequestBodyCaptureSkipReason.MultipartBody],
		"Content-Encoding is set" => [RequestBodyCaptureSkipReason.ContentEncodingSet],
		"unsupported charset" => [RequestBodyCaptureSkipReason.UnsupportedCharset],
		"decoding error" => [RequestBodyCaptureSkipReason.DecodingError],
		_ => throw new InvalidOperationException($"The cross-EDOT reason '{Reason}' of '{Name}' has no EDOT .NET mapping.")
	};

	public override string ToString() => Name;

	private string? Header(string name) =>
		Headers.Where(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value).FirstOrDefault();

	private static string? OptionalString(JsonElement element, string name) =>
		element.TryGetProperty(name, out var value) ? value.GetString() : null;

	private static IReadOnlyList<BodyCaptureExample> Load()
	{
		var root = CrossEdotCases.Root(CrossEdotCases.BodyCaptureExamples);
		var defaults = root.GetProperty("default_config");

		return [.. root.GetProperty("cases").EnumerateArray().Select(e => new BodyCaptureExample(defaults, e))];
	}
}
