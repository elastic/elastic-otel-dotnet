// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

namespace Elastic.OpenTelemetry.Configuration;

/// <summary>
/// A configured wildcard pattern, matched against a whole input as defined by the cross-EDOT wildcard pattern rules.
/// </summary>
/// <remarks>
/// <para>
/// <c>*</c> matches zero or more characters of any kind, <c>?</c> matches exactly one character and every other
/// character is literal; there is no escape syntax. A character is one Unicode code point, and an unpaired surrogate
/// is one character. Code points are compared without Unicode normalization.
/// </para>
/// <para>
/// Matching takes at most O(pattern length × input length) time and does not allocate, so inputs from untrusted callers
/// are safe to match.
/// </para>
/// </remarks>
internal sealed class WildcardPattern
{
	private static readonly char[] Wildcards = ['*', '?'];

	private readonly bool _hasWildcards;

	/// <summary>
	/// Prepares <paramref name="pattern"/> for matching.
	/// </summary>
	/// <param name="pattern">The pattern. Any string is a valid pattern; an empty pattern matches only an empty input.</param>
	/// <param name="ignoreAsciiCase">
	/// When <c>true</c>, ASCII letters compare case-insensitively; every other character still compares by value.
	/// </param>
	internal WildcardPattern(string pattern, bool ignoreAsciiCase = false)
	{
		Pattern = pattern ?? throw new ArgumentNullException(nameof(pattern));
		IgnoreAsciiCase = ignoreAsciiCase;
		_hasWildcards = pattern.IndexOfAny(Wildcards) >= 0;
	}

	/// <summary>
	/// The pattern, as configured.
	/// </summary>
	internal string Pattern { get; }

	/// <summary>
	/// Whether ASCII letters compare case-insensitively.
	/// </summary>
	internal bool IgnoreAsciiCase { get; }

	/// <summary>
	/// <c>true</c> when the pattern matches the whole of <paramref name="input"/>.
	/// </summary>
	internal bool IsMatch(ReadOnlySpan<char> input)
	{
		var pattern = Pattern.AsSpan();

		if (!_hasWildcards)
			return LiteralEquals(pattern, input);

		var p = 0;
		var i = 0;
		var starPattern = -1;
		var starInput = 0;

		while (i < input.Length)
		{
			if (p < pattern.Length)
			{
				var patternChar = pattern[p];

				if (patternChar == '*')
				{
					starPattern = p++;
					starInput = i;
					continue;
				}

				if (patternChar == '?')
				{
					p++;
					i += CodePointLength(input, i);
					continue;
				}

				var length = CodePointLength(pattern, p);
				if (length == CodePointLength(input, i) && CharsEqual(pattern[p], input[i]) && (length == 1 || pattern[p + 1] == input[i + 1]))
				{
					p += length;
					i += length;
					continue;
				}
			}

			// Retrying only the most recent '*' keeps matching within the time bound: let it absorb one more code point,
			// or fail if there is none.
			if (starPattern < 0)
				return false;

			p = starPattern + 1;
			starInput += CodePointLength(input, starInput);
			i = starInput;
		}

		while (p < pattern.Length && pattern[p] == '*')
			p++;

		return p == pattern.Length;
	}

	/// <inheritdoc />
	public override string ToString() => Pattern;

	// Equal char sequences are equal code point sequences, so a literal pattern needs no code point walk.
	private bool LiteralEquals(ReadOnlySpan<char> pattern, ReadOnlySpan<char> input)
	{
		if (pattern.Length != input.Length)
			return false;

		if (!IgnoreAsciiCase)
			return pattern.SequenceEqual(input);

		for (var i = 0; i < pattern.Length; i++)
		{
			if (!CharsEqual(pattern[i], input[i]))
				return false;
		}

		return true;
	}

	private bool CharsEqual(char left, char right) =>
		left == right || (IgnoreAsciiCase && ToLowerAscii(left) == ToLowerAscii(right));

	private static char ToLowerAscii(char c) => c is >= 'A' and <= 'Z' ? (char)(c | 0x20) : c;

	private static int CodePointLength(ReadOnlySpan<char> value, int index) =>
		char.IsHighSurrogate(value[index]) && index + 1 < value.Length && char.IsLowSurrogate(value[index + 1]) ? 2 : 1;
}
