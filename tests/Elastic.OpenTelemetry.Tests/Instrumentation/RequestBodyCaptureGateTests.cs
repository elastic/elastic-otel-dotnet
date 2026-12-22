// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Instrumentation.Http;

namespace Elastic.OpenTelemetry.Tests.Instrumentation;

/// <summary>
/// The header rules of request body capture: <c>Content-Encoding</c>, <c>Content-Type</c>, media type patterns and
/// charset.
/// </summary>
public class RequestBodyCaptureGateTests
{
	private const int Utf8CodePage = 65001;

	private static readonly RequestBodyCaptureSettings Defaults = RequestBodyCaptureSettings.Create(true, null, null, null);

	private static RequestBodyCaptureSettings WithPatterns(params string[] patterns) =>
		RequestBodyCaptureSettings.Create(true, null, null, patterns);

	private static RequestBodyCaptureSkipReason? SkipReason(
		string? contentType,
		RequestBodyCaptureSettings? settings = null,
		params string?[]? contentEncodings) =>
		RequestBodyCaptureGate.TryPass(contentType, contentEncodings, settings ?? Defaults, out _, out var skipReason)
			? null
			: skipReason;

	[Theory]
	[InlineData("application/json")]
	[InlineData("APPLICATION/JSON")]
	[InlineData("text/plain")]
	[InlineData("text/csv")]
	[InlineData("application/xml")]
	[InlineData("application/problem+json")]
	[InlineData("application/soap+xml")]
	[InlineData("application/yaml")]
	[InlineData("application/vnd.example+yaml")]
	[InlineData("application/json ; charset=utf-8")]
	[InlineData("text/plain; charset=utf-8;")]
	public void DefaultPatterns_PassTextualMediaTypes(string contentType)
	{
		Assert.True(RequestBodyCaptureGate.TryPass(contentType, null, Defaults, out var encoding, out _));
		Assert.Equal(Utf8CodePage, encoding.CodePage);
	}

	[Theory]
	[InlineData("application/octet-stream")]
	[InlineData("application/x-www-form-urlencoded")]
	[InlineData("image/png")]
	[InlineData("application/jsonx")]
	[InlineData("application/grpc")]
	public void DefaultPatterns_SkipOtherMediaTypes(string contentType) =>
		Assert.Equal(RequestBodyCaptureSkipReason.MediaTypeNotMatched, SkipReason(contentType));

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("not a media type")]
	[InlineData("*/*")]
	public void MissingOrInvalidContentType_IsSkipped(string? contentType) =>
		Assert.Equal(RequestBodyCaptureSkipReason.InvalidContentType, SkipReason(contentType, WithPatterns("*")));

	[Theory]
	[InlineData("multipart/form-data; boundary=x")]
	[InlineData("Multipart/Mixed; boundary=x")]
	public void Multipart_IsSkipped_EvenWhenAPatternMatchesIt(string contentType) =>
		Assert.Equal(RequestBodyCaptureSkipReason.MultipartBody, SkipReason(contentType, WithPatterns("*/*", "*")));

	[Theory]
	[InlineData("text/plain; charset=x-unknown-charset")]
	[InlineData("text/plain; charset=windows-1252")]
	public void UnsupportedCharset_IsSkipped(string contentType) =>
		Assert.Equal(RequestBodyCaptureSkipReason.UnsupportedCharset, SkipReason(contentType));

	[Fact]
	public void Charset_SelectsTheEncoding()
	{
		Assert.True(RequestBodyCaptureGate.TryPass("text/plain; format=flowed; charset=\"ISO-8859-1\"", null, Defaults, out var encoding, out _));
		Assert.Equal(28591, encoding.CodePage);
	}

	[Theory]
	[InlineData("gzip")]
	[InlineData("identity, gzip")]
	[InlineData("identity", "gzip")]
	[InlineData("identity", "identity")]
	public void ContentEncoding_OtherThanASingleIdentity_IsSkipped(params string[] contentEncodings) =>
		Assert.Equal(RequestBodyCaptureSkipReason.ContentEncodingSet, SkipReason("application/json", null, contentEncodings));

	[Theory]
	[InlineData("identity")]
	[InlineData(" Identity\t")]
	public void ContentEncoding_OfIdentity_IsTheSameAsNone(string contentEncoding) =>
		Assert.Null(SkipReason("application/json", null, contentEncoding));

	[Fact]
	public void ContentEncoding_WithNoValues_IsTheSameAsNone() =>
		Assert.Null(SkipReason("application/json", null, []));

	[Fact]
	public void ContentEncoding_IsCheckedBeforeContentType() =>
		Assert.Equal(RequestBodyCaptureSkipReason.ContentEncodingSet, SkipReason("multipart/form-data", null, "gzip"));

	[Theory]
	[InlineData("application/x-www-form-urlencoded", "application/x-www-form-urlencoded", true)]
	[InlineData("application/*", "application/x-www-form-urlencoded", true)]
	[InlineData("application/json", "application/vnd.api+json", false)]
	[InlineData("*+json", "application/vnd.api+json", true)]
	[InlineData("text/?lain", "text/plain", true)]
	[InlineData("text/?lain", "text/pplain", false)]
	[InlineData("text/plain", "TEXT/Plain", true)]
	public void ConfiguredPatterns_MatchTheWholeMediaType_IgnoringCase(string pattern, string contentType, bool expected) =>
		Assert.Equal(expected, SkipReason(contentType, WithPatterns(pattern)) is null);

	[Fact]
	public void EmptyPatternList_MatchesNothing() =>
		Assert.Equal(RequestBodyCaptureSkipReason.MediaTypeNotMatched, SkipReason("text/plain", WithPatterns()));
}
