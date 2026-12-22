// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Tests.Conformance;

namespace Elastic.OpenTelemetry.Tests.Configuration;

public class WildcardPatternTests
{
	public static TheoryData<string, string, string, bool> WildcardConformanceCases()
	{
		var data = new TheoryData<string, string, string, bool>();

		foreach (var testCase in CrossEdotCases.Read(CrossEdotCases.WildcardPatterns))
		{
			data.Add(
				testCase.GetProperty("description").GetString()!,
				testCase.GetProperty("pattern").GetString()!,
				testCase.GetProperty("input").GetString()!,
				testCase.GetProperty("match").GetBoolean());
		}

		return data;
	}

	[Theory]
	[MemberData(nameof(WildcardConformanceCases))]
	public void MatchesTheCrossEdotConformanceCases(string description, string pattern, string input, bool expected)
	{
		_ = description;
		Assert.Equal(expected, new WildcardPattern(pattern).IsMatch(input.AsSpan()));
	}

	[Fact]
	public void ConformanceFileIsNotEmpty() =>
		Assert.NotEmpty(CrossEdotCases.Read(CrossEdotCases.WildcardPatterns));

	// The JSON cases exclude unpaired surrogates, so the native string handling is tested here.
	public static TheoryData<string, string, string, bool> SurrogateCases => new()
	{
		{ "? matches one unpaired high surrogate", "a?b", "a\uD83Db", true },
		{ "? matches one unpaired low surrogate", "a?b", "a\uDE00b", true },
		{ "? matches a surrogate pair as one character", "a?b", "a😀b", true },
		{ "?? does not match one surrogate pair", "a??b", "a😀b", false },
		{ "a literal unpaired low surrogate does not match the second half of a pair", "*\uDE00", "😀", false },
		{ "a literal unpaired high surrogate does not match the first half of a pair", "\uD83D*", "😀", false },
		{ "a literal unpaired high surrogate followed by ? is two characters", "\uD83D?", "😀", false },
		{ "a literal unpaired high surrogate matches the same unpaired surrogate", "\uD83D?", "\uD83Dx", true },
		{ "a literal pair matches the same pair", "x😀*", "x😀yz", true },
		{ "* backtracks one code point at a time over pairs", "*😀", "😁😀", true },
		{ "a reversed pair is two unpaired surrogates", "??", "\uDE00\uD83D", true },
	};

	[Theory]
	[MemberData(nameof(SurrogateCases))]
	public void TreatsEachCodePointAsOneCharacter(string description, string pattern, string input, bool expected)
	{
		_ = description;
		Assert.Equal(expected, new WildcardPattern(pattern).IsMatch(input.AsSpan()));
	}

	public static TheoryData<string, string, bool, bool> CaseCases => new()
	{
		{ "Application/JSON", "application/json", false, false },
		{ "Application/JSON", "application/json", true, true },
		{ "*/JSON", "application/json", true, true },
		{ "*+Json", "application/VND.API+JSON", true, true },
		{ "text/?SV", "text/csv", true, true },
		{ "*/json", "application/json", false, true },
		{ "*/JSON", "application/json", false, false },
		// Only ASCII letters fold: non-ASCII characters keep comparing by value.
		{ "É*", "é", true, false },
		{ "ı", "i", true, false },
		{ "*K", "k", true, false },
		// Digits and punctuation are not letters and never fold.
		{ "@", "`", true, false },
		{ "[", "{", true, false },
	};

	[Theory]
	[MemberData(nameof(CaseCases))]
	public void FoldsOnlyAsciiLettersWhenIgnoringCase(string pattern, string input, bool ignoreAsciiCase, bool expected) =>
		Assert.Equal(expected, new WildcardPattern(pattern, ignoreAsciiCase).IsMatch(input.AsSpan()));

	[Fact]
	public void ExposesTheConfiguredPattern()
	{
		var matcher = new WildcardPattern("*/JSON", ignoreAsciiCase: true);

		Assert.Equal("*/JSON", matcher.Pattern);
		Assert.Equal("*/JSON", matcher.ToString());
		Assert.True(matcher.IgnoreAsciiCase);
	}

	[Fact]
	public void RejectsANullPattern() =>
		Assert.Throws<ArgumentNullException>(() => new WildcardPattern(null!));

	[Theory]
	[InlineData("*a*a*a*a*a*a*a*a*b")]
	[InlineData("*a*?*a*?*a*?*a*c")]
	[InlineData("a*a*a*a*a*a*a*a*a*a*a*a*a*a*a*a*a*a*a*a*b")]
	public void LongNearMissInputsDoNotMatch(string pattern)
	{
		// A matcher that retries every earlier '*' takes exponential time here; retrying only the most recent '*'
		// keeps the work within pattern length x input length, so this completes in well under a second.
		var input = new string('a', 100_000);
		var stopwatch = Stopwatch.StartNew();

		Assert.False(new WildcardPattern(pattern).IsMatch(input.AsSpan()));
		Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"Matching took {stopwatch.Elapsed}.");
	}
}
