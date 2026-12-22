// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Elastic.OpenTelemetry.Instrumentation.Http;

/// <summary>
/// Decodes captured request body bytes to text, strictly: the result is the text before the first byte sequence that is
/// invalid in the charset, and no replacement character is ever produced.
/// </summary>
internal static class RequestBodyDecoder
{
	private const int Utf8CodePage = 65001;

	// Strict encodings report invalid input instead of replacing it, so decoding can stop at the first invalid sequence.
	private static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

	// Every byte is valid ISO-8859-1, so no fallback is ever invoked; the exception fallback only keeps it uniform.
	private static readonly Encoding StrictLatin1 =
		Encoding.GetEncoding("iso-8859-1", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

	/// <summary>
	/// Resolves a <c>charset</c> value to the encoding <see cref="TryDecode"/> decodes with. An absent or empty value means
	/// UTF-8. Names are case-insensitive, and a few common unregistered names such as <c>utf8</c> are accepted.
	/// </summary>
	/// <remarks>
	/// UTF-8 and ISO-8859-1 are always supported. Other charsets are supported when the runtime provides them: on modern
	/// .NET these are UTF-16, UTF-32 and US-ASCII, unless the application registers an encoding provider.
	/// </remarks>
	/// <returns><c>false</c> when the charset is not supported.</returns>
	internal static bool TryGetEncoding(string? charset, [NotNullWhen(true)] out Encoding? encoding)
	{
		if (string.IsNullOrEmpty(charset))
		{
			encoding = StrictUtf8;
			return true;
		}

		var name = MapAlias(charset!);

		if (string.Equals(name, "utf-8", StringComparison.OrdinalIgnoreCase))
		{
			encoding = StrictUtf8;
			return true;
		}

		if (string.Equals(name, "iso-8859-1", StringComparison.OrdinalIgnoreCase) ||
			string.Equals(name, "latin1", StringComparison.OrdinalIgnoreCase))
		{
			encoding = StrictLatin1;
			return true;
		}

		try
		{
			// This overload returns a new instance with the given fallbacks, so no shared encoding is changed.
			encoding = Encoding.GetEncoding(name, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
			return true;
		}
		catch (ArgumentException)
		{
			// An unknown name.
		}
		catch (NotSupportedException)
		{
			// A known name with no implementation on this runtime.
		}

		encoding = null;
		return false;
	}

	/// <summary>
	/// Decodes the first <paramref name="count"/> bytes of <paramref name="buffer"/>.
	/// </summary>
	/// <param name="buffer">The captured bytes.</param>
	/// <param name="count">How many bytes of <paramref name="buffer"/> were captured.</param>
	/// <param name="encoding">An encoding from <see cref="TryGetEncoding"/>.</param>
	/// <param name="complete">
	/// <c>true</c> when the captured bytes are the whole body. When <c>false</c>, an incomplete character at the end is
	/// where the capture stopped and is omitted; when <c>true</c>, it is invalid input like any other.
	/// </param>
	/// <param name="text">The decoded text; empty when nothing decoded.</param>
	/// <returns>
	/// <c>false</c> when there was at least one byte but no text decoded before the first invalid sequence, in which case
	/// the body is not captured.
	/// </returns>
	internal static bool TryDecode(byte[] buffer, int count, Encoding encoding, bool complete, out string text)
	{
		if (count == 0)
		{
			text = string.Empty;
			return true;
		}

		var maxCharCount = encoding.GetMaxCharCount(count);
		var chars = ArrayPool<char>.Shared.Rent(maxCharCount);

		try
		{
			var charsWritten = Decode(buffer, count, encoding, complete, chars);
			text = charsWritten == 0 ? string.Empty : new string(chars, 0, charsWritten);
			return charsWritten > 0;
		}
		finally
		{
			// The characters are request content; clear them before the array can be reused.
			Array.Clear(chars, 0, Math.Min(maxCharCount, chars.Length));
			ArrayPool<char>.Shared.Return(chars);
		}
	}

	private static int Decode(byte[] buffer, int count, Encoding encoding, bool complete, char[] chars)
	{
#if NET
		// The UTF-8 path reports invalid input as a status rather than an exception, so a client sending invalid UTF-8
		// cannot make every request pay for one.
		if (encoding.CodePage == Utf8CodePage)
		{
			System.Text.Unicode.Utf8.ToUtf16(buffer.AsSpan(0, count), chars, out _, out var charsWritten,
				replaceInvalidSequences: false, isFinalBlock: complete);

			// Done, NeedMoreData (an incomplete tail when not complete) and InvalidData all leave the characters decoded
			// before the point where decoding stopped.
			return charsWritten;
		}
#endif
		try
		{
			return encoding.GetDecoder().GetChars(buffer, 0, count, chars, 0, flush: complete);
		}
		catch (DecoderFallbackException ex)
		{
			if (ex.Index <= 0)
				return 0;

			// The reported index can follow a pending sequence, such as a UTF-16 high surrogate before an odd byte.
			// Do not flush that incomplete tail when decoding the valid prefix.
			return encoding.GetDecoder().GetChars(buffer, 0, Math.Min(ex.Index, count), chars, 0, flush: false);
		}
	}

	// Common names that are not registered charset names, so the runtime does not resolve them.
	private static string MapAlias(string name) =>
		string.Equals(name, "utf8", StringComparison.OrdinalIgnoreCase) ? "utf-8" :
		string.Equals(name, "utf16", StringComparison.OrdinalIgnoreCase) ? "utf-16" :
		string.Equals(name, "utf32", StringComparison.OrdinalIgnoreCase) ? "utf-32" :
		name;
}
