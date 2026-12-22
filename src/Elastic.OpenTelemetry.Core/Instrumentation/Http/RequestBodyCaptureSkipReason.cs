// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

namespace Elastic.OpenTelemetry.Instrumentation.Http;

/// <summary>
/// Why the body of a request that has one was not captured, logged at Debug level.
/// </summary>
internal enum RequestBodyCaptureSkipReason
{
	/// <summary>The server cannot tell whether a request has a body (ASP.NET Core).</summary>
	BodyDetectionUnavailable,

	/// <summary>The request has a <c>Content-Encoding</c> other than <c>identity</c>.</summary>
	ContentEncodingSet,

	/// <summary>The <c>Content-Type</c> is missing or is not a valid media type.</summary>
	InvalidContentType,

	/// <summary>The media type matches no configured pattern.</summary>
	MediaTypeNotMatched,

	/// <summary>The media type is multipart, which is never captured.</summary>
	MultipartBody,

	/// <summary>The declared charset is not supported by the runtime.</summary>
	UnsupportedCharset,

	/// <summary>The request body can be rewound and read again, which capture does not support (ASP.NET Core).</summary>
	SeekableBody,

	/// <summary>No text decoded before the first byte sequence that is invalid in the charset.</summary>
	DecodingError,

	/// <summary>The application did not read the body (ASP.NET Framework).</summary>
	BodyNotRead,

	/// <summary>The application read the body without buffering (ASP.NET Framework).</summary>
	BufferlessRead,

	/// <summary>The application read the body buffered, but its content was not kept (ASP.NET Framework).</summary>
	BufferedBodyNotKept,

	/// <summary>The request body could not be read (ASP.NET Framework).</summary>
	BodyUnavailable,

	/// <summary>The request declared a body, but no body bytes were read.</summary>
	EmptyBody,

	/// <summary>Capture was turned off before the request ended.</summary>
	CaptureDisabled
}
