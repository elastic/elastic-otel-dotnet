// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Instrumentation.Http;

namespace Elastic.OpenTelemetry.Tests.Instrumentation;

public class RequestContentTypeTests
{
	[Theory]
	[InlineData("application/json", "application/json")]
	[InlineData("APPLICATION/JSON", "APPLICATION/JSON")]
	[InlineData("  application/json  ", "application/json")]
	[InlineData("\tapplication/json\t; charset=utf-8", "application/json")]
	[InlineData("application/vnd.example+json; v=1", "application/vnd.example+json")]
	[InlineData("text/plain;", "text/plain")]
	[InlineData("text/plain;;", "text/plain")]
	public void MediaType_IsThePartBeforeTheFirstSemicolon_Trimmed(string value, string mediaType)
	{
		Assert.True(RequestContentType.TryParse(value, out var contentType));
		Assert.Equal(mediaType, contentType.MediaType);
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("   ")]
	[InlineData("; charset=utf-8")]
	[InlineData("not a media type")]
	[InlineData("application")]
	[InlineData("application/")]
	[InlineData("/json")]
	[InlineData("text/plain extra")]
	[InlineData("text/pl@in")]
	[InlineData("tëxt/plain")]
	[InlineData("text/plain/x")]
	[InlineData("*/*")]
	[InlineData("text/*")]
	public void MissingInvalidOrWildcardMediaType_IsRejected(string? value) =>
		Assert.False(RequestContentType.TryParse(value, out _));

	[Theory]
	[InlineData("text/plain", null)]
	[InlineData("text/plain; charset=utf-8", "utf-8")]
	[InlineData("text/plain;charset=UTF-8", "UTF-8")]
	[InlineData("text/plain; Charset=Utf-8", "Utf-8")]
	[InlineData("text/plain; charset = utf-8 ; format=flowed", "utf-8")]
	[InlineData("text/plain; format=flowed; charset=iso-8859-1", "iso-8859-1")]
	[InlineData("text/plain; charset=utf-8;", "utf-8")]
	[InlineData("text/plain; charset=iso-8859-1; charset=utf-8", "iso-8859-1")]
	[InlineData("text/plain; charset=\"utf-8\"", "utf-8")]
	[InlineData("text/plain; charset=\"u\\tf-8\"", "utf-8")]
	[InlineData("text/plain; charset=\"utf-8", "utf-8")]
	[InlineData("text/plain; charset", null)]
	[InlineData("text/plain; charset=", null)]
	[InlineData("text/plain; charset=\"\"", null)]
	public void Charset_IsTheFirstCharsetParameter_Unquoted(string value, string? charset)
	{
		Assert.True(RequestContentType.TryParse(value, out var contentType));
		Assert.Equal(charset, contentType.Charset);
	}

	[Theory]
	[InlineData("text/plain; =x; charset=utf-8")]
	[InlineData("text/plain; flag; charset=utf-8")]
	[InlineData("text/plain; ;; charset=utf-8")]
	[InlineData("text/plain; title=\"a;charset=latin1\"; charset=utf-8")]
	[InlineData("text/plain; title=\"a\\\"b\"; charset=utf-8")]
	public void MalformedOrQuotedParameters_DoNotHideALaterCharset(string value)
	{
		Assert.True(RequestContentType.TryParse(value, out var contentType));
		Assert.Equal("text/plain", contentType.MediaType);
		Assert.Equal("utf-8", contentType.Charset);
	}

	[Theory]
	[InlineData("multipart/form-data; boundary=x", true)]
	[InlineData("Multipart/Mixed", true)]
	[InlineData("multipart/related", true)]
	[InlineData("multipartx/related", false)]
	[InlineData("text/plain", false)]
	public void IsMultipart_IsTrueForMultipartMediaTypes(string value, bool isMultipart)
	{
		Assert.True(RequestContentType.TryParse(value, out var contentType));
		Assert.Equal(isMultipart, contentType.IsMultipart);
	}
}
