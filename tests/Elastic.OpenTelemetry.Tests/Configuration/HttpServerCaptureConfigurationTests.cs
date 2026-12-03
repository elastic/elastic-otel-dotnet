// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Collections;
using System.Text;
using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Configuration.Parsers;
using Elastic.OpenTelemetry.Instrumentation.Http;
using Xunit.Abstractions;

using static Elastic.OpenTelemetry.Configuration.EnvironmentVariables;

namespace Elastic.OpenTelemetry.Tests.Configuration;

public class HttpServerCaptureConfigurationTests(ITestOutputHelper output)
{
	private const string RequestKey = CompositeElasticOpenTelemetryOptions.HttpServerCaptureRequestHeadersKey;
	private const string ResponseKey = CompositeElasticOpenTelemetryOptions.HttpServerCaptureResponseHeadersKey;
	private const string RequestConfigKey = "Elastic:OpenTelemetry:HttpServer:CaptureRequestHeaders";
	private const string ResponseConfigKey = "Elastic:OpenTelemetry:HttpServer:CaptureResponseHeaders";

	private static string[]? Parse(string? input, List<ConfigParsingDiagnostic>? diagnostics = null) =>
		SharedParsers.HeaderNameListParser(input, RequestKey, ConfigSource.Environment, diagnostics);

	private static IConfiguration ConfigFrom() => new ConfigurationBuilder().Build();

	private static IConfiguration ConfigFrom(Dictionary<string, string?> layer) =>
		new ConfigurationBuilder().AddInMemoryCollection(layer).Build();

	private static IConfiguration ConfigFrom(Dictionary<string, string?> lower, Dictionary<string, string?> higher) =>
		new ConfigurationBuilder().AddInMemoryCollection(lower).AddInMemoryCollection(higher).Build();

	private static void AssertNames(string[] expected, string[]? actual)
	{
		Assert.NotNull(actual);
		Assert.Equal(expected, actual);
	}

	// ----- Normalisation -----

	[Fact]
	public void Parser_SplitsTrimsLowerCasesDeduplicatesAndPreservesFirstSeenOrder()
	{
		var result = Parse(" X-Request-Id , accept,ACCEPT, x-request-id ,User-Agent");

		AssertNames(["x-request-id", "accept", "user-agent"], result);
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("   ")]
	[InlineData("\t")]
	public void Parser_NullEmptyOrWhitespace_IsNotSet(string? input) => Assert.Null(Parse(input));

	[Theory]
	[InlineData(",")]
	[InlineData(" , ,, ")]
	public void Parser_CommaOnly_IsExplicitEmptyList(string input)
	{
		var result = Parse(input);

		Assert.NotNull(result);
		Assert.Empty(result);
	}

	[Fact]
	public void Parser_DropsBareAsteriskWithDiagnostic_AndKeepsAsteriskWithinANameWithDiagnostic()
	{
		var diagnostics = new List<ConfigParsingDiagnostic>();

		var result = Parse("*, x-*, accept", diagnostics);

		AssertNames(["x-*", "accept"], result);
		Assert.Equal(2, diagnostics.Count);

		var removed = Assert.Single(diagnostics, d => d.Kind == ConfigParsingDiagnosticKind.HeaderNameWildcardIgnored);
		Assert.Equal(RequestKey, removed.SettingKey);
		Assert.Equal(ConfigSource.Environment, removed.Source);

		var literal = Assert.Single(diagnostics, d => d.Kind == ConfigParsingDiagnosticKind.HeaderNameAsteriskIsLiteral);
		Assert.Equal("x-*", literal.Value);
		Assert.Equal(RequestKey, literal.SettingKey);
		Assert.Equal(ConfigSource.Environment, literal.Source);
	}

	[Fact]
	public void Parser_ReportsEachKeptNameContainingAnAsteriskOnce()
	{
		var diagnostics = new List<ConfigParsingDiagnostic>();

		var result = Parse("X-Forwarded-*, x-forwarded-*, content-type, *-id", diagnostics);

		AssertNames(["x-forwarded-*", "content-type", "*-id"], result);
		Assert.All(diagnostics, d => Assert.Equal(ConfigParsingDiagnosticKind.HeaderNameAsteriskIsLiteral, d.Kind));

		// The duplicate that differs only by case is not reported again, and the value is the entry as configured.
		Assert.Equal(["X-Forwarded-*", "*-id"], diagnostics.Select(d => d.Value));
	}

	[Theory]
	[InlineData("x request")]      // space
	[InlineData("x:request")]      // separator
	[InlineData("x\"y")]           // quote
	[InlineData("(x)")]            // parentheses
	[InlineData("x/y")]            // slash
	[InlineData("\u00FCnicode")]   // non-ASCII letter
	[InlineData("\u212A")]         // Kelvin sign: lower-cases to ASCII 'k' and must be rejected before folding
	[InlineData("x\u0000y")]       // control
	public void Parser_RejectsNonTokenNames_WithDiagnostic(string invalid)
	{
		var diagnostics = new List<ConfigParsingDiagnostic>();

		var result = Parse($"{invalid},accept", diagnostics);

		AssertNames(["accept"], result);
		var diagnostic = Assert.Single(diagnostics);
		Assert.Equal(ConfigParsingDiagnosticKind.InvalidHeaderName, diagnostic.Kind);
		Assert.Equal(invalid, diagnostic.Value);
	}

	[Fact]
	public void Parser_AcceptsEveryTokenCharacter() =>
		AssertNames(
			["!#$%&'*+-.^_`|~0123456789abcdefghijklmnopqrstuvwxyz"],
			Parse("!#$%&'*+-.^_`|~0123456789AbCdEfGhIjKlMnOpQrStUvWxYz"));

	[Fact]
	public void Parser_AllEntriesInvalid_IsExplicitEmptyList()
	{
		var diagnostics = new List<ConfigParsingDiagnostic>();

		var result = Parse("*, bad name", diagnostics);

		Assert.NotNull(result);
		Assert.Empty(result);
		Assert.Equal(2, diagnostics.Count);
	}

	// ----- Cross-EDOT header capture specification draft cases, coded inline -----

	public static TheoryData<string, string?, string[]?> SpecificationParsingCases => new()
	{
		{ "two names", "x-request-id,accept", ["x-request-id", "accept"] },
		{ "names are changed to lower case", "X-Request-ID,Accept", ["x-request-id", "accept"] },
		{ "whitespace around entries is removed", "  X-Request-ID ,\tAccept  ", ["x-request-id", "accept"] },
		{ "empty entries are dropped", "x-a,,x-b,", ["x-a", "x-b"] },
		{ "configured order is kept", "b,a,c", ["b", "a", "c"] },
		{ "a duplicate name is removed and the first occurrence keeps its position", "b,a,b,c,a", ["b", "a", "c"] },
		{ "names that differ only by case are duplicates", "Accept,accept,ACCEPT", ["accept"] },
		{ "hyphen and underscore are different characters", "x-id,x_id", ["x-id", "x_id"] },
		{ "an entry of only * is reserved and removed", "x-a,*,x-b", ["x-a", "x-b"] },
		{ "a value of only * is set to an empty list", "*", [] },
		{ "* inside a name is a literal token character, not a wildcard", "x-*", ["x-*"] },
		{ "every token character is accepted", "a!#$%&'*+-.^_`|~0", ["a!#$%&'*+-.^_`|~0"] },
		{ "a name with a space is not valid", "x request,x-ok", ["x-ok"] },
		{ "a name with a colon is not valid", "x:id,x-ok", ["x-ok"] },
		{ "an HTTP/2 pseudo-header name is not valid", ":authority,x-ok", ["x-ok"] },
		{ "names with a slash, parentheses or a quotation mark are not valid", "x/y,(x),x\"y,x-ok", ["x-ok"] },
		{ "a name with a non-ASCII letter is not valid", "ünicode,x-ok", ["x-ok"] },
		{ "the Kelvin sign is not valid, although its lower case is the ASCII letter k", "K,x-ok", ["x-ok"] },
		{ "a no-break space is not a trim character, so the entry keeps it and is not valid", " x-a,x-ok", ["x-ok"] },
		{ "U+FEFF is not a trim character", "﻿x-a,x-ok", ["x-ok"] },
		{ "vertical tab and form feed are not trim characters", "\u000Bx-a,x-b\f,x-ok", ["x-ok"] },
		{ "a value of only a no-break space is set to an empty list", " ", [] },
		{ "a name with a control character is not valid", "x\u0000y,x-ok", ["x-ok"] },
		{ "when every entry is removed, the value is set to an empty list", "x request,*,x:id", [] },
		{ "none and false are literal header names", "none,false", ["none", "false"] },
		{ "credential header names are accepted", "Authorization,Proxy-Authorization,Cookie,Set-Cookie", ["authorization", "proxy-authorization", "cookie", "set-cookie"] },
		{ "lower case does not use the rules of a locale", "X-ID", ["x-id"] },
		{ "absent value is not set", null, null },
		{ "empty value is not set", "", null },
		{ "a value of only spaces is not set", "   ", null },
		{ "a value of only the four trim characters is not set", " \t\r\n", null },
		{ "a lone comma is an empty list", ",", [] },
	};

	[Theory]
	[MemberData(nameof(SpecificationParsingCases))]
	public void Specification_CommaSeparatedValue(string description, string? value, string[]? expected)
	{
		_ = description;
		Assert.Equal(expected, Parse(value));
	}

	public static TheoryData<string, string?[], string[]> SpecificationListParsingCases => new()
	{
		{ "each item is one name", ["X-Request-ID", "Accept"], ["x-request-id", "accept"] },
		{ "items are trimmed, and empty and null items are dropped", [" Accept ", "", null, "x-a"], ["accept", "x-a"] },
		{ "an item is not split at a comma, and a comma is not a token character", ["x-a,x-b", "x-ok"], ["x-ok"] },
		{ "duplicate items are removed", ["Accept", "accept"], ["accept"] },
		{ "an item of only * is removed", ["*"], [] },
		{ "an empty list is set to an empty list", [], [] },
		{ "an item with a no-break space is not trimmed and is not valid", [" x-a", "x-ok"], ["x-ok"] },
	};

	[Theory]
	[MemberData(nameof(SpecificationListParsingCases))]
	public void Specification_ListValue(string description, string?[] items, string[] expected)
	{
		_ = description;
		Assert.Equal(expected, HeaderNameNormalizer.Normalize(items, RequestKey, ConfigSource.Options, null));
	}

	[Fact]
	public void Environment_NoBreakSpaceOnly_IsExplicitEmptyList_AndClearsIConfigurationValue()
	{
		var config = ConfigFrom(new() { [RequestConfigKey] = "x-a" });
		var env = new Hashtable { [ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS] = " " };

		var sut = new CompositeElasticOpenTelemetryOptions(config, env);

		Assert.NotNull(sut.HttpServerCaptureRequestHeaders);
		Assert.Empty(sut.HttpServerCaptureRequestHeaders);
		Assert.Contains(sut.DeferredParsingDiagnostics, d => d is { Kind: ConfigParsingDiagnosticKind.InvalidHeaderName, Value: " " });
	}

	[Fact]
	public void Options_ArrayMutatedAfterConstruction_DoesNotChangeSettings()
	{
		var names = new[] { "X-Request-Id", "Accept" };
		var options = new ElasticOpenTelemetryOptions { HttpServer = new() { CaptureRequestHeaders = names } };

		var sut = new CompositeElasticOpenTelemetryOptions(options);
		names[0] = "mutated";

		AssertNames(["x-request-id", "accept"], sut.HttpServerCaptureRequestHeaders);
		AssertNames(["x-request-id", "accept"], HttpServerCaptureSettings.FromOptions(sut).RequestHeaderNames);
	}

	[Fact]
	public void Options_NullEntriesAndWhitespace_AreDropped()
	{
		var options = new ElasticOpenTelemetryOptions { HttpServer = new() { CaptureResponseHeaders = [null!, " ", "Content-Type"] } };

		var sut = new CompositeElasticOpenTelemetryOptions(options);

		AssertNames(["content-type"], sut.HttpServerCaptureResponseHeaders);
	}

	// ----- Sources -----

	[Fact]
	public void Environment_PopulatesBothCells()
	{
		var sut = new CompositeElasticOpenTelemetryOptions(new Hashtable
		{
			{ ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS, "X-Request-Id" },
			{ ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_RESPONSE_HEADERS, "Content-Type,Server" },
		});

		AssertNames(["x-request-id"], sut.HttpServerCaptureRequestHeaders);
		AssertNames(["content-type", "server"], sut.HttpServerCaptureResponseHeaders);
	}

	[Fact]
	public void Defaults_AreNotSet()
	{
		var sut = new CompositeElasticOpenTelemetryOptions(new Hashtable());

		Assert.Null(sut.HttpServerCaptureRequestHeaders);
		Assert.Null(sut.HttpServerCaptureResponseHeaders);
		Assert.Same(HttpServerCaptureSettings.Empty, HttpServerCaptureSettings.FromOptions(sut));
	}

	[Fact]
	public void IConfiguration_ArrayForm_ReadsImmediateChildValues()
	{
		var json = """
			{ "Elastic": { "OpenTelemetry": { "HttpServer": {
				"CaptureRequestHeaders": [ "X-Request-Id", " accept ", "" ],
				"CaptureResponseHeaders": [ "Content-Type" ]
			} } } }
			""";

		var config = new ConfigurationBuilder().AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json))).Build();

		var sut = new CompositeElasticOpenTelemetryOptions(config, new Hashtable());

		AssertNames(["x-request-id", "accept"], sut.HttpServerCaptureRequestHeaders);
		AssertNames(["content-type"], sut.HttpServerCaptureResponseHeaders);
	}

	[Fact]
	public void IConfiguration_ArrayChildIsNotSplitOnCommas()
	{
		var diagnostics = new List<ConfigParsingDiagnostic>();
		var config = ConfigFrom(new() { [$"{RequestConfigKey}:0"] = "a,b", [$"{RequestConfigKey}:1"] = "c" });
		var names = ConfigurationParser.ReadHeaderNameList(config, RequestConfigKey, RequestKey, diagnostics);

		AssertNames(["c"], names);
		Assert.Equal(ConfigParsingDiagnosticKind.InvalidHeaderName, Assert.Single(diagnostics).Kind);
	}

	[Fact]
	public void IConfiguration_ScalarForm_IsCommaSeparated()
	{
		var config = ConfigFrom(new() { [RequestConfigKey] = "X-Request-Id, Accept" });

		var sut = new CompositeElasticOpenTelemetryOptions(config, new Hashtable());

		AssertNames(["x-request-id", "accept"], sut.HttpServerCaptureRequestHeaders);
	}

	[Theory]
	[InlineData(null)]   // Microsoft JSON provider 8 and 9 representation of an empty array
	[InlineData("")]     // Microsoft JSON provider 10+ representation of an empty array
	[InlineData("  ")]
	public void IConfiguration_EmptyScalarOrEmptyArray_IsNotSet_AndLeavesLowerSourceUntouched(string? value)
	{
		var config = ConfigFrom(new() { [RequestConfigKey] = value });
		// Not set, so the binder assigns nothing and a lower-precedence source is left untouched.
		Assert.Null(ConfigurationParser.ReadHeaderNameList(config, RequestConfigKey, RequestKey, []));
	}

	[Fact]
	public void IConfiguration_EmptyJsonArray_IsNotSet()
	{
		var json = """{ "Elastic": { "OpenTelemetry": { "HttpServer": { "CaptureRequestHeaders": [] } } } }""";
		var config = new ConfigurationBuilder().AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json))).Build();

		var sut = new CompositeElasticOpenTelemetryOptions(config, new Hashtable());

		Assert.Null(sut.HttpServerCaptureRequestHeaders);
	}

	[Fact]
	public void IConfiguration_ComposedArrayProviders_RetainLowerChildren()
	{
		// Provider overlay is by index; a shorter higher array does not remove lower children. The parser reads the
		// already-composed configuration and does not promise whole-list replacement between providers.
		var config = ConfigFrom(
			new() { [$"{RequestConfigKey}:0"] = "a", [$"{RequestConfigKey}:1"] = "b", [$"{RequestConfigKey}:2"] = "c" },
			new() { [$"{RequestConfigKey}:0"] = "z" });

		var sut = new CompositeElasticOpenTelemetryOptions(config, new Hashtable());

		AssertNames(["z", "b", "c"], sut.HttpServerCaptureRequestHeaders);
	}

	[Fact]
	public void IConfiguration_ArrayChildrenSurviveHigherScalar_AndChildFormWins()
	{
		var config = ConfigFrom(
			new() { [$"{RequestConfigKey}:0"] = "a" },
			new() { [RequestConfigKey] = "scalar" });

		var sut = new CompositeElasticOpenTelemetryOptions(config, new Hashtable());

		AssertNames(["a"], sut.HttpServerCaptureRequestHeaders);
	}

	[Theory]
	[InlineData("c", new[] { "c" })]
	[InlineData(",", new string[0])]
	public void IConfiguration_ConsistentScalarProviders_ReplaceOrClear(string higher, string[] expected)
	{
		var config = ConfigFrom(new() { [RequestConfigKey] = "a,b" }, new() { [RequestConfigKey] = higher });

		var sut = new CompositeElasticOpenTelemetryOptions(config, new Hashtable());

		AssertNames(expected, sut.HttpServerCaptureRequestHeaders);
	}

	// ----- Precedence and replacement -----

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("   ")]
	public void Environment_AbsentNullOrEmpty_LeavesIConfigurationValueIntact(string? environmentValue)
	{
		var config = ConfigFrom(new() { [RequestConfigKey] = "from-config" });
		var environment = new Hashtable();
		if (environmentValue is not null)
			environment[ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS] = environmentValue;
		else
			environment[ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS] = null;

		var sut = new CompositeElasticOpenTelemetryOptions(config, environment);

		AssertNames(["from-config"], sut.HttpServerCaptureRequestHeaders);
	}

	[Fact]
	public void Environment_Comma_ClearsIConfigurationValue()
	{
		var config = ConfigFrom(new() { [RequestConfigKey] = "from-config" });

		var sut = new CompositeElasticOpenTelemetryOptions(config, new Hashtable
		{
			{ ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS, "," }
		});

		Assert.NotNull(sut.HttpServerCaptureRequestHeaders);
		Assert.Empty(sut.HttpServerCaptureRequestHeaders);
		Assert.False(HttpServerCaptureSettings.FromOptions(sut).IsEnabled);
	}

	[Fact]
	public void Environment_ReplacesIConfigurationList_WithoutMerging()
	{
		var config = ConfigFrom(new() { [RequestConfigKey] = "a,b" });

		var sut = new CompositeElasticOpenTelemetryOptions(config, new Hashtable
		{
			{ ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS, "c" }
		});

		AssertNames(["c"], sut.HttpServerCaptureRequestHeaders);
	}

	[Fact]
	public void Options_ReplaceEnvironmentAndIConfiguration_AndEmptyOptionsListIsExplicit()
	{
		var config = ConfigFrom(new() { [RequestConfigKey] = "a", [ResponseConfigKey] = "b" });
		var environment = new Hashtable
		{
			{ ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS, "c" },
			{ ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_RESPONSE_HEADERS, "d" },
		};
		var options = new ElasticOpenTelemetryOptions
		{
			HttpServer = new() { CaptureRequestHeaders = ["e"], CaptureResponseHeaders = [] }
		};

		var sut = new CompositeElasticOpenTelemetryOptions(config, options, environment);

		AssertNames(["e"], sut.HttpServerCaptureRequestHeaders);
		Assert.NotNull(sut.HttpServerCaptureResponseHeaders);
		Assert.Empty(sut.HttpServerCaptureResponseHeaders);
	}

	[Fact]
	public void Options_NullProperty_LeavesLowerSourceIntact()
	{
		var environment = new Hashtable { { ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS, "c" } };
		var options = new ElasticOpenTelemetryOptions { HttpServer = new() { CaptureResponseHeaders = ["x"] } };

		var sut = new CompositeElasticOpenTelemetryOptions(ConfigFrom(), options, environment);

		AssertNames(["c"], sut.HttpServerCaptureRequestHeaders);
		AssertNames(["x"], sut.HttpServerCaptureResponseHeaders);
	}

	// ----- Equality -----

	private static CompositeElasticOpenTelemetryOptions WithRequestHeaders(IReadOnlyList<string>? names) =>
		new(new ElasticOpenTelemetryOptions { HttpServer = new() { CaptureRequestHeaders = names } });

	[Fact]
	public void Equality_EqualNormalisedLists_AreEqualWithEqualHashes()
	{
		var left = WithRequestHeaders(["X-Request-Id", "Accept"]);
		var right = WithRequestHeaders(["x-request-id", " accept", "ACCEPT"]);

		Assert.Equal(left, right);
		Assert.Equal(left.GetHashCode(), right.GetHashCode());
	}

	[Theory]
	[InlineData(new[] { "a" }, new[] { "b" })]
	[InlineData(new[] { "a", "b" }, new[] { "b", "a" })]
	[InlineData(new[] { "a" }, new[] { "a", "b" })]
	public void Equality_DifferentLists_AreNotEqual(string[] left, string[] right) =>
		Assert.NotEqual(WithRequestHeaders(left), WithRequestHeaders(right));

	[Fact]
	public void Equality_NullAndExplicitEmpty_AreNotEqual()
	{
		var notSet = WithRequestHeaders(null);
		var empty = WithRequestHeaders([]);

		Assert.NotEqual(notSet, empty);
		Assert.NotEqual(notSet.GetHashCode(), empty.GetHashCode());
	}

	[Fact]
	public void Equality_RequestAndResponseListsAreDistinct()
	{
		var request = new CompositeElasticOpenTelemetryOptions(new ElasticOpenTelemetryOptions { HttpServer = new() { CaptureRequestHeaders = ["a"] } });
		var response = new CompositeElasticOpenTelemetryOptions(new ElasticOpenTelemetryOptions { HttpServer = new() { CaptureResponseHeaders = ["a"] } });

		Assert.NotEqual(request, response);
	}

	// ----- Source logging -----

	[Fact]
	public void LogConfigSources_FormatsHeaderListsWithNamesAndSources()
	{
		var environment = new Hashtable { { ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS, "X-Request-Id,Accept" } };
		var options = new ElasticOpenTelemetryOptions { HttpServer = new() { CaptureResponseHeaders = [] } };
		var sut = new CompositeElasticOpenTelemetryOptions(ConfigFrom(), options, environment);
		var logger = new TestLogger(output);

		sut.LogConfigSources(logger);

		Assert.Contains(logger.Messages, m => m.Contains("[Information]") && m.EndsWith($"{RequestKey}: '[x-request-id, accept]' from [Environment]", StringComparison.Ordinal));
		Assert.Contains(logger.Messages, m => m.Contains("[Information]") && m.EndsWith($"{ResponseKey}: '[]' from [Options]", StringComparison.Ordinal));
		Assert.DoesNotContain(logger.Messages, m => m.Contains("System.String[]"));
	}

	[Fact]
	public void LogConfigSources_NotSetHeaderListLogsNullAtDebug()
	{
		var sut = new CompositeElasticOpenTelemetryOptions(new Hashtable());
		var logger = new TestLogger(output);

		sut.LogConfigSources(logger);

		Assert.Contains(logger.Messages, m => m.Contains("[Debug]") && m.EndsWith($"{RequestKey}: '<null>' from [Default]", StringComparison.Ordinal));
		Assert.Contains(logger.Messages, m => m.Contains("[Debug]") && m.EndsWith($"{ResponseKey}: '<null>' from [Default]", StringComparison.Ordinal));
	}

	// ----- Deferred parser diagnostics -----

	[Theory]
	[InlineData(RequestKey, false)]
	[InlineData(RequestKey, true)]
	[InlineData(ResponseKey, false)]
	[InlineData(ResponseKey, true)]
	public void IConfiguration_ParserDiagnostics_UseTheSettingName_NotTheFullConfigurationPath(string settingKey, bool array)
	{
		var configurationKey = $"Elastic:OpenTelemetry:{settingKey}" + (array ? ":0" : "");
		var sut = new CompositeElasticOpenTelemetryOptions(ConfigFrom(new() { [configurationKey] = "bad name" }), new Hashtable());

		var diagnostic = Assert.Single(sut.DeferredParsingDiagnostics);

		Assert.Equal(settingKey, diagnostic.SettingKey);
		Assert.Equal(ConfigSource.IConfiguration, diagnostic.Source);
		Assert.Equal(ConfigParsingDiagnosticKind.InvalidHeaderName, diagnostic.Kind);
	}

	[Fact]
	public void ParserDiagnostics_AreCollectedFromEverySource_WithSource()
	{
		var config = ConfigFrom(new() { [RequestConfigKey] = "bad name" });
		var environment = new Hashtable { { ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_RESPONSE_HEADERS, "*" } };
		var options = new ElasticOpenTelemetryOptions { HttpServer = new() { CaptureRequestHeaders = ["(x)"] } };

		var sut = new CompositeElasticOpenTelemetryOptions(config, options, environment);

		Assert.Contains(sut.DeferredParsingDiagnostics, d => d is { Kind: ConfigParsingDiagnosticKind.InvalidHeaderName, Source: ConfigSource.IConfiguration, Value: "bad name" });
		Assert.Contains(sut.DeferredParsingDiagnostics, d => d is { Kind: ConfigParsingDiagnosticKind.HeaderNameWildcardIgnored, Source: ConfigSource.Environment, SettingKey: ResponseKey });
		Assert.Contains(sut.DeferredParsingDiagnostics, d => d is { Kind: ConfigParsingDiagnosticKind.InvalidHeaderName, Source: ConfigSource.Options, Value: "(x)" });
	}

	[Fact]
	public void EmitDeferredParsingDiagnostics_LogsOnlyOnce()
	{
		var sut = new CompositeElasticOpenTelemetryOptions(new Hashtable
		{
			{ ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS, "*,bad name" }
		});
		var logger = new TestLogger(output);

		sut.EmitDeferredParsingDiagnostics(logger);
		sut.EmitDeferredParsingDiagnostics(logger);

		Assert.Equal(2, logger.Messages.Count);
		Assert.Single(logger.Messages, m => m.Contains("Ignoring '*'") && m.Contains($"'{RequestKey}' from [Environment]"));
		Assert.Single(logger.Messages, m => m.Contains("Ignoring 'bad name'") && m.Contains($"'{RequestKey}' from [Environment]"));
	}

	[Fact]
	public void EmitDeferredParsingDiagnostics_WarnsThatAnAsteriskWithinANameIsNotAWildcard()
	{
		var sut = new CompositeElasticOpenTelemetryOptions(new Hashtable
		{
			{ ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS, "x-forwarded-*,content-type" }
		});
		var logger = new TestLogger(output);

		sut.EmitDeferredParsingDiagnostics(logger);

		// The name is kept: the cross-EDOT specification defines it as a literal header name.
		AssertNames(["x-forwarded-*", "content-type"], sut.HttpServerCaptureRequestHeaders);

		var message = Assert.Single(logger.Messages);
		Assert.Contains("[Warning]", message);
		Assert.Contains("'x-forwarded-*'", message);
		Assert.Contains($"'{RequestKey}' from [Environment]", message);
		Assert.Contains("not a wildcard", message);
	}
}
