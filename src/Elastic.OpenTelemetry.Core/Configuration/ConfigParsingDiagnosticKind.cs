// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

namespace Elastic.OpenTelemetry.Configuration;

/// <summary>
/// The kind of problem found while normalising a configured value.
/// </summary>
internal enum ConfigParsingDiagnosticKind
{
	/// <summary>
	/// The problem kind is unspecified.
	/// </summary>
	Unspecified = 0,

	/// <summary>
	/// The header name is invalid.
	/// </summary>
	InvalidHeaderName = 1,

	/// <summary>
	/// The entry is exactly <c>*</c>, which is reserved and removed.
	/// </summary>
	HeaderNameWildcardIgnored = 2,

	/// <summary>
	/// The header name contains <c>*</c>. It is kept and matched literally, because there is no wildcard matching.
	/// </summary>
	HeaderNameAsteriskIsLiteral = 3,

	/// <summary>
	/// The body capture <c>enabled</c> value is neither <c>true</c> nor <c>false</c>; it is treated as not set.
	/// </summary>
	InvalidCaptureBodyEnabled = 4,

	/// <summary>
	/// The body capture <c>max_size</c> value is not an integer of 1 or more; it is treated as not set.
	/// </summary>
	InvalidCaptureBodyMaxSize = 5,

	/// <summary>
	/// The media type pattern contains parameters (<c>;</c>), so it can never match a media type and is removed.
	/// </summary>
	MediaTypePatternHasParameters = 6,

	/// <summary>
	/// The media type pattern contains whitespace, a control character or a non-ASCII character, so it can never match a
	/// media type and is removed.
	/// </summary>
	MediaTypePatternInvalidCharacter = 7,

	/// <summary>
	/// The media type pattern contains neither <c>/</c> nor a wildcard, so it can never match a media type and is removed.
	/// </summary>
	MediaTypePatternCannotMatch = 8,

	/// <summary>
	/// The media type pattern only matches multipart media types, which are never captured, so it is removed.
	/// </summary>
	MediaTypePatternMultipart = 9
}
