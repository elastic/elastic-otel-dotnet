// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Text;
using Elastic.OpenTelemetry.Instrumentation.Http;

namespace Elastic.OpenTelemetry.Tests.Instrumentation;

/// <summary>
/// Charset resolution, and strict decoding of captured bytes: text up to the first invalid sequence, never a
/// replacement character.
/// </summary>
public class RequestBodyDecoderTests
{
	private static Encoding Strict(string charset)
	{
		Assert.True(RequestBodyDecoder.TryGetEncoding(charset, out var encoding));
		return encoding;
	}

	[Theory]
	[InlineData(null, 65001)]
	[InlineData("", 65001)]
	[InlineData("utf-8", 65001)]
	[InlineData("UTF-8", 65001)]
	[InlineData("Utf-8", 65001)]
	[InlineData("utf8", 65001)]
	[InlineData("ISO-8859-1", 28591)]
	[InlineData("latin1", 28591)]
	[InlineData("us-ascii", 20127)]
	[InlineData("utf-16", 1200)]
	[InlineData("utf16", 1200)]
	[InlineData("utf-16be", 1201)]
	[InlineData("utf-32", 12000)]
	[InlineData("utf32", 12000)]
	public void Charset_ResolvesToAStrictEncoding(string? charset, int codePage)
	{
		Assert.True(RequestBodyDecoder.TryGetEncoding(charset, out var encoding));
		Assert.Equal(codePage, encoding.CodePage);
		Assert.IsType<DecoderExceptionFallback>(encoding.DecoderFallback);
	}

	[Theory]
	[InlineData("x-unknown-charset")]
	[InlineData("windows-1252")]
	public void UnsupportedCharset_IsNotResolved(string charset)
	{
		Assert.False(RequestBodyDecoder.TryGetEncoding(charset, out var encoding));
		Assert.Null(encoding);
	}

	[Fact]
	public void ResolvedEncodings_DoNotChangeTheSharedInstances()
	{
		Assert.True(RequestBodyDecoder.TryGetEncoding("utf-16", out var encoding));

		Assert.NotSame(Encoding.Unicode, encoding);
		Assert.IsType<DecoderReplacementFallback>(Encoding.Unicode.DecoderFallback);
	}

	private static (bool Decoded, string Text) Decode(byte[] bytes, string charset, bool complete, int? count = null)
	{
		// A larger, dirty buffer: only the first count bytes may be read.
		var buffer = new byte[(count ?? bytes.Length) + 8];
		buffer.AsSpan().Fill(0xFF);
		bytes.AsSpan(0, count ?? bytes.Length).CopyTo(buffer);

		var decoded = RequestBodyDecoder.TryDecode(buffer, count ?? bytes.Length, Strict(charset), complete, out var text);
		Assert.DoesNotContain('�', text);
		return (decoded, text);
	}

	private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

	[Theory]
	[InlineData("utf-8")]
	[InlineData("iso-8859-1")]
	[InlineData("utf-16")]
	[InlineData("us-ascii")]
	public void NoBytes_IsAnEmptySuccess(string charset)
	{
		Assert.True(RequestBodyDecoder.TryDecode([], 0, Strict(charset), complete: true, out var text));
		Assert.Equal(string.Empty, text);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void ValidUtf8_DecodesCompletely(bool complete) =>
		Assert.Equal((true, "{\"name\":\"café ✓ 𝄞\"}"), Decode(Utf8("{\"name\":\"café ✓ 𝄞\"}"), "utf-8", complete));

	[Theory]
	[InlineData("é", 1)]
	[InlineData("✓", 1)]
	[InlineData("✓", 2)]
	[InlineData("𝄞", 1)]
	[InlineData("𝄞", 2)]
	[InlineData("𝄞", 3)]
	public void TruncatedUtf8_DropsTheCutCharacter(string character, int bytesOfIt)
	{
		var bytes = Utf8("ab" + character);
		var (decoded, text) = Decode(bytes, "utf-8", complete: false, count: 2 + bytesOfIt);

		Assert.True(decoded);
		Assert.Equal("ab", text);
	}

	[Fact]
	public void IncompleteUtf8AtTheEndOfACompleteBody_IsInvalid_AndTheTextBeforeItIsKept()
	{
		var bytes = Utf8("ab✓")[..4];
		Assert.Equal((true, "ab"), Decode(bytes, "utf-8", complete: true));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void InvalidUtf8_StopsAtTheFirstInvalidSequence(bool complete) =>
		Assert.Equal((true, "ok"), Decode([(byte)'o', (byte)'k', 0xC0, 0xAF, (byte)'x', (byte)'y'], "utf-8", complete));

	[Theory]
	[InlineData(new byte[] { 0xFF, 0xFE, 0xFD })]
	[InlineData(new byte[] { 0x80, (byte)'a' })]
	[InlineData(new byte[] { 0xED, 0xA0, 0x80 })]
	public void InvalidUtf8AtTheStart_DecodesNothing(byte[] bytes)
	{
		Assert.Equal((false, string.Empty), Decode(bytes, "utf-8", complete: true));
		Assert.Equal((false, string.Empty), Decode(bytes, "utf-8", complete: false));
	}

	[Fact]
	public void Latin1_DecodesEveryByte()
	{
		var bytes = new byte[256];
		for (var i = 0; i < bytes.Length; i++)
			bytes[i] = (byte)i;

		var (decoded, text) = Decode(bytes, "iso-8859-1", complete: false);

		Assert.True(decoded);
		Assert.Equal(256, text.Length);
		Assert.Equal('é', text[0xE9]);
	}

	[Fact]
	public void Ascii_StopsAtTheFirstNonAsciiByte() =>
		Assert.Equal((true, "abc"), Decode([(byte)'a', (byte)'b', (byte)'c', 0xE9, (byte)'d'], "us-ascii", complete: true));

	[Fact]
	public void Utf16_DecodesCompleteCharacters() =>
		Assert.Equal((true, "café"), Decode(Encoding.Unicode.GetBytes("café"), "utf-16", complete: true));

	[Fact]
	public void TruncatedUtf16_DropsTheCutCodeUnit()
	{
		var bytes = Encoding.Unicode.GetBytes("ab");
		Assert.Equal((true, "a"), Decode(bytes, "utf-16", complete: false, count: 3));
	}

	[Fact]
	public void TruncatedUtf16_DropsTheCutSurrogatePair()
	{
		var bytes = Encoding.Unicode.GetBytes("a𝄞");
		Assert.Equal((true, "a"), Decode(bytes, "utf-16", complete: false, count: 4));
	}

	[Fact]
	public void UnpairedUtf16Surrogate_StopsDecoding()
	{
		var bytes = Encoding.Unicode.GetBytes("ab").Concat(new byte[] { 0x00, 0xDC }).Concat(Encoding.Unicode.GetBytes("cd")).ToArray();
		Assert.Equal((true, "ab"), Decode(bytes, "utf-16", complete: true));
	}

	[Theory]
	[InlineData("utf-16", new byte[] { 0x6F, 0x00, 0x6B, 0x00, 0x00, 0xD8, 0x00 }, "ok")]
	[InlineData("utf-16be", new byte[] { 0x00, 0x6F, 0x00, 0x6B, 0xD8, 0x00, 0x00 }, "ok")]
	[InlineData("utf-16", new byte[] { 0x00, 0xD8, 0x00 }, "")]
	[InlineData("utf-16be", new byte[] { 0xD8, 0x00, 0x00 }, "")]
	public void Utf16HighSurrogateBeforeAnOddByte_KeepsOnlyTheValidPrefix(string charset, byte[] bytes, string expected)
	{
		Assert.Equal((expected.Length > 0, expected), Decode(bytes, charset, complete: true));
		Assert.Equal((expected.Length > 0, expected), Decode(bytes, charset, complete: false));
	}

	[Fact]
	public void Utf8Decoding_OfInvalidInput_DoesNotThrowInternally()
	{
		var bytes = new byte[] { (byte)'o', (byte)'k', 0xFF };
		var firstChance = 0;

		void OnFirstChance(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e)
		{
			if (e.Exception is DecoderFallbackException)
				Interlocked.Increment(ref firstChance);
		}

		AppDomain.CurrentDomain.FirstChanceException += OnFirstChance;
		try
		{
			for (var i = 0; i < 10; i++)
				Assert.Equal((true, "ok"), Decode(bytes, "utf-8", complete: true));
		}
		finally
		{
			AppDomain.CurrentDomain.FirstChanceException -= OnFirstChance;
		}

		Assert.Equal(0, firstChance);
	}
}
