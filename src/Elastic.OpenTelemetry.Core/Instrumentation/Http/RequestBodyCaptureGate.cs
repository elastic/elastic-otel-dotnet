// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Elastic.OpenTelemetry.Instrumentation.Http;

/// <summary>
/// The request body capture rules that depend only on the request headers, shared by the ASP.NET Core and ASP.NET
/// (.NET Framework) integrations.
/// </summary>
internal static class RequestBodyCaptureGate
{
	private const string IdentityCoding = "identity";

	/// <summary>
	/// Decides from the request headers whether the body can be captured and, if so, how to decode it.
	/// </summary>
	/// <param name="contentType">The <c>Content-Type</c> value, or <c>null</c> when absent.</param>
	/// <param name="contentEncodings">The <c>Content-Encoding</c> values, or <c>null</c> when absent.</param>
	/// <param name="settings">The capture policy.</param>
	/// <param name="encoding">The encoding to decode the body with, when the request passes.</param>
	/// <param name="skipReason">Why the body is not captured, when the request does not pass.</param>
	internal static bool TryPass(
		string? contentType,
		IReadOnlyList<string?>? contentEncodings,
		RequestBodyCaptureSettings settings,
		[NotNullWhen(true)] out Encoding? encoding,
		out RequestBodyCaptureSkipReason skipReason)
	{
		encoding = null;
		skipReason = default;

		if (HasContentCoding(contentEncodings))
			skipReason = RequestBodyCaptureSkipReason.ContentEncodingSet;
		else if (!RequestContentType.TryParse(contentType, out var parsed))
			skipReason = RequestBodyCaptureSkipReason.InvalidContentType;
		else if (parsed.IsMultipart)
			skipReason = RequestBodyCaptureSkipReason.MultipartBody;
		else if (!settings.MatchesMediaType(parsed.MediaType))
			skipReason = RequestBodyCaptureSkipReason.MediaTypeNotMatched;
		else if (!RequestBodyDecoder.TryGetEncoding(parsed.Charset, out encoding))
			skipReason = RequestBodyCaptureSkipReason.UnsupportedCharset;
		else
			return true;

		return false;
	}

	// A compressed body would be captured compressed, so any coding other than a single "identity" stops capture.
	private static bool HasContentCoding(IReadOnlyList<string?>? contentEncodings) =>
		contentEncodings is { Count: > 0 } &&
		!(contentEncodings.Count == 1 && string.Equals(contentEncodings[0]?.Trim(' ', '\t'), IdentityCoding, StringComparison.OrdinalIgnoreCase));
}
