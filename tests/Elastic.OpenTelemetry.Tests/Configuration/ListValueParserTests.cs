// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Configuration.Parsers;

namespace Elastic.OpenTelemetry.Tests.Configuration;

/// <summary>
/// The shared comma-separated list rules used by every list-valued EDOT option. The cases are those of the cross-EDOT
/// comma-separated list specification draft (comma-separated cases and the valid list-form cases), coded inline.
/// </summary>
public class ListValueParserTests
{
	public static TheoryData<string, string?, string[]?> CommaSeparatedCases => new()
	{
		{ "two entries", "GET /a/*,GET /b/*", ["GET /a/*", "GET /b/*"] },
		{ "whitespace around entries is removed", " GET /a/* ,  GET /b/* ", ["GET /a/*", "GET /b/*"] },
		{ "tab, carriage return and line feed are removed", "\tGET /a/*\r\n,\nGET /b/*\t", ["GET /a/*", "GET /b/*"] },
		{ "non-breaking spaces are not trimmed", " GET /a/* ", [" GET /a/* "] },
		{ "U+FEFF is not trimmed", "﻿GET /a/*﻿", ["﻿GET /a/*﻿"] },
		{ "vertical tab and form feed are not trimmed", "\u000BGET /a/*\f", ["\u000BGET /a/*\f"] },
		{ "whitespace inside an entry is kept", "GET  /a/*", ["GET  /a/*"] },
		{ "empty entries are dropped", "GET /a/*,,GET /b/*,", ["GET /a/*", "GET /b/*"] },
		{ "order is kept", "b,a,c", ["b", "a", "c"] },
		{ "punctuation is kept as part of the entry", "(?-i)GET /a/*", ["(?-i)GET /a/*"] },
		{ "an entry of only * is kept", "*", ["*"] },
		{ "none and [] are literal entries, not reserved words", "none,[]", ["none", "[]"] },
		{ "absent value is not set", null, null },
		{ "empty value is not set", "", null },
		{ "whitespace-only value is not set", "   ", null },
		{ "a value of only the four trim characters is not set", " \t\r\n", null },
		{ "a value of only a non-breaking space is set", " ", [" "] },
		{ "a lone comma is an empty list", ",", [] },
		{ "a value of only commas and spaces is an empty list", " , , ", [] },
	};

	[Theory]
	[MemberData(nameof(CommaSeparatedCases))]
	public void ParseCommaSeparated(string description, string? value, string[]? expected)
	{
		_ = description;
		Assert.Equal(expected, ListValueParser.ParseCommaSeparated(value));
	}

	public static TheoryData<string, string?[], string[]> ListCases => new()
	{
		{ "an empty list is set to an empty list", [], [] },
		{ "empty, whitespace-only and null items are dropped", ["", " \t\r\n", null], [] },
		{ "an item keeps a literal comma", ["a,b", " c "], ["a,b", "c"] },
		{ "only the four trim characters are trimmed, inner whitespace and order are kept", ["\tb b\r\n", null, "", " a﻿"], ["b b", " a﻿"] },
		{ "string items are not interpreted as booleans, numbers or null", ["true", "42", "null"], ["true", "42", "null"] },
	};

	[Theory]
	[MemberData(nameof(ListCases))]
	public void ParseList(string description, string?[] items, string[] expected)
	{
		_ = description;
		Assert.Equal(expected, ListValueParser.ParseList(items));
	}

	[Fact]
	public void ParseList_ReturnsANewArray()
	{
		var items = new[] { "a" };

		var result = ListValueParser.ParseList(items);
		items[0] = "b";

		Assert.Equal(["a"], result);
	}

	[Theory]
	[InlineData(' ', true)]
	[InlineData('\t', true)]
	[InlineData('\r', true)]
	[InlineData('\n', true)]
	[InlineData(' ', false)]
	[InlineData('﻿', false)]
	[InlineData('\u000B', false)]
	[InlineData('\f', false)]
	[InlineData(' ', false)]
	[InlineData('\u0085', false)]
	public void IsTrimCharacter_MatchesExactlyTheFourTrimCharacters(char c, bool expected) =>
		Assert.Equal(expected, ListValueParser.IsTrimCharacter(c));
}
