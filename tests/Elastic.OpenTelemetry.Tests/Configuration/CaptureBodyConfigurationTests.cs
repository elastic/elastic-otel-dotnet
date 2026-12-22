// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Collections;
using System.Text;
using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Configuration.Parsers;
using Elastic.OpenTelemetry.Instrumentation.Http;
using Elastic.OpenTelemetry.Tests.Conformance;
using Xunit.Abstractions;

using static Elastic.OpenTelemetry.Configuration.EnvironmentVariables;

namespace Elastic.OpenTelemetry.Tests.Configuration;

/// <summary>
/// The <c>capture_body</c> options of the cross-EDOT HTTP request body capture specification: parsing, normalisation,
/// precedence and diagnostics.
/// </summary>
public class CaptureBodyConfigurationTests(ITestOutputHelper output)
{
	private const string EnabledKey = CompositeElasticOpenTelemetryOptions.CaptureBodyEnabledKey;
	private const string MaxSizeKey = CompositeElasticOpenTelemetryOptions.CaptureBodyMaxSizeKey;
	private const string MediaTypesKey = CompositeElasticOpenTelemetryOptions.CaptureBodyHttpMediaTypesKey;
	private const string Section = "Elastic:OpenTelemetry:CaptureBody:";

	private static IConfiguration ConfigFrom(Dictionary<string, string?> values) =>
		new ConfigurationBuilder().AddInMemoryCollection(values).Build();

	// ----- cross-EDOT examples -----

	public static TheoryData<string> Examples() => [.. BodyCaptureExample.All.Select(e => e.Name)];

	/// <summary>
	/// Each example's configuration, given as the cross-EDOT environment variables, resolves to the settings the
	/// example expects. Invalid values are ignored as if not set, with a warning.
	/// </summary>
	[Theory]
	[MemberData(nameof(Examples))]
	public void CrossEdotExample_ConfigurationFromEnvironmentVariables(string name)
	{
		var example = BodyCaptureExample.Named(name);
		var sut = new CompositeElasticOpenTelemetryOptions(new Hashtable(example.EnvironmentVariables));

		var maxSizeIsValid = example.MaxSize >= 1;

		Assert.Equal(example.Enabled, sut.CaptureBodyEnabled);
		Assert.Equal(example.Scopes, sut.CaptureBodyScopes);
		Assert.Equal(maxSizeIsValid ? example.MaxSize : RequestBodyCaptureSettings.DefaultMaxSize, sut.CaptureBodyMaxSize);
		Assert.Equal(example.HttpMediaTypes, sut.CaptureBodyHttpMediaTypes);

		if (maxSizeIsValid)
			Assert.Empty(sut.DeferredParsingDiagnostics);
		else
			Assert.Single(sut.DeferredParsingDiagnostics, d => d is { Kind: ConfigParsingDiagnosticKind.InvalidCaptureBodyMaxSize, Source: ConfigSource.Environment });

		var requestBody = HttpServerCaptureSettings.FromOptions(sut).RequestBody;
		Assert.Equal(example.Enabled, requestBody.CapturesHttpServerRequests);
	}

	// ----- enabled -----

	[Theory]
	[InlineData("true", true)]
	[InlineData("TRUE", true)]
	[InlineData(" True\t", true)]
	[InlineData("false", false)]
	[InlineData("FaLsE", false)]
	public void Enabled_AcceptsTrueAndFalse_CaseInsensitively(string text, bool expected)
	{
		var diagnostics = new List<ConfigParsingDiagnostic>();

		Assert.Equal(expected, CaptureBodyParsers.ParseEnabled(text, EnabledKey, ConfigSource.Environment, diagnostics));
		Assert.Empty(diagnostics);
	}

	[Theory]
	[InlineData("1")]
	[InlineData("0")]
	[InlineData("yes")]
	[InlineData("on")]
	[InlineData("truee")]
	[InlineData("t")]
	public void Enabled_RejectsEveryOtherValue_WithAWarning(string text)
	{
		var diagnostics = new List<ConfigParsingDiagnostic>();

		Assert.Null(CaptureBodyParsers.ParseEnabled(text, EnabledKey, ConfigSource.Environment, diagnostics));

		var diagnostic = Assert.Single(diagnostics);
		Assert.Equal(ConfigParsingDiagnosticKind.InvalidCaptureBodyEnabled, diagnostic.Kind);
		Assert.Equal(text, diagnostic.Value);
		Assert.Equal(EnabledKey, diagnostic.SettingKey);
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData(" \t\r\n")]
	public void Enabled_EmptyValue_IsNotSet_WithoutAWarning(string? text)
	{
		var diagnostics = new List<ConfigParsingDiagnostic>();

		Assert.Null(CaptureBodyParsers.ParseEnabled(text, EnabledKey, ConfigSource.Environment, diagnostics));
		Assert.Empty(diagnostics);
	}

	[Fact]
	public void Enabled_InvalidEnvironmentValue_LeavesTheIConfigurationValue()
	{
		var sut = new CompositeElasticOpenTelemetryOptions(
			ConfigFrom(new() { [Section + "Enabled"] = "true" }),
			new Hashtable { { ELASTIC_OTEL_CAPTURE_BODY_ENABLED, "1" } });

		Assert.True(sut.CaptureBodyEnabled);
		Assert.Contains(sut.DeferredParsingDiagnostics, d => d is { Kind: ConfigParsingDiagnosticKind.InvalidCaptureBodyEnabled, Source: ConfigSource.Environment });
	}

	// ----- max_size -----

	[Theory]
	[InlineData("1", 1)]
	[InlineData("1024", 1024)]
	[InlineData(" 4096 ", 4096)]
	[InlineData("+5", 5)]
	[InlineData("007", 7)]
	[InlineData("2147483647", int.MaxValue)]
	[InlineData("2147483648", int.MaxValue)]
	[InlineData("99999999999999999999999", int.MaxValue)]
	public void MaxSize_AcceptsIntegersOfOneOrMore(string text, int expected)
	{
		var diagnostics = new List<ConfigParsingDiagnostic>();

		Assert.Equal(expected, CaptureBodyParsers.ParseMaxSize(text, MaxSizeKey, ConfigSource.Environment, diagnostics));
		Assert.Empty(diagnostics);
	}

	[Theory]
	[InlineData("0")]
	[InlineData("000")]
	[InlineData("-1")]
	[InlineData("-0")]
	[InlineData("1.5")]
	[InlineData("1e3")]
	[InlineData("0x10")]
	[InlineData("ten")]
	[InlineData("1 024")]
	[InlineData("+")]
	public void MaxSize_RejectsAnythingButAnIntegerOfOneOrMore_WithAWarning(string text)
	{
		var diagnostics = new List<ConfigParsingDiagnostic>();

		Assert.Null(CaptureBodyParsers.ParseMaxSize(text, MaxSizeKey, ConfigSource.Environment, diagnostics));

		var diagnostic = Assert.Single(diagnostics);
		Assert.Equal(ConfigParsingDiagnosticKind.InvalidCaptureBodyMaxSize, diagnostic.Kind);
		Assert.Equal(text, diagnostic.Value);
	}

	[Theory]
	[InlineData("0")]
	[InlineData("-1")]
	public void MaxSize_InvalidValue_FallsBackToTheDefault(string text)
	{
		var sut = new CompositeElasticOpenTelemetryOptions(new Hashtable { { ELASTIC_OTEL_CAPTURE_BODY_MAX_SIZE, text } });

		Assert.Equal(1024, sut.CaptureBodyMaxSize);
		Assert.Single(sut.DeferredParsingDiagnostics, d => d.Kind == ConfigParsingDiagnosticKind.InvalidCaptureBodyMaxSize);
	}

	[Fact]
	public void MaxSize_InvalidEnvironmentValue_LeavesTheIConfigurationValue()
	{
		var sut = new CompositeElasticOpenTelemetryOptions(
			ConfigFrom(new() { [Section + "MaxSize"] = "2048" }),
			new Hashtable { { ELASTIC_OTEL_CAPTURE_BODY_MAX_SIZE, "0" } });

		Assert.Equal(2048, sut.CaptureBodyMaxSize);
	}

	[Theory]
	[InlineData(0)]
	[InlineData(-5)]
	[InlineData(int.MinValue)]
	public void MaxSize_InvalidOptionsValue_IsIgnoredWithAWarning_AndALowerSourceApplies(int maxSize)
	{
		var sut = new CompositeElasticOpenTelemetryOptions(
			ConfigFrom(new() { [Section + "MaxSize"] = "300" }),
			new ElasticOpenTelemetryOptions { CaptureBody = new CaptureBodyOptions { MaxSize = maxSize } },
			new Hashtable());

		Assert.Equal(300, sut.CaptureBodyMaxSize);
		Assert.Contains(sut.DeferredParsingDiagnostics, d => d is { Kind: ConfigParsingDiagnosticKind.InvalidCaptureBodyMaxSize, Source: ConfigSource.Options });
	}

	[Fact]
	public void MaxSize_IntMaxValue_DoesNotAllocateUpFront()
	{
		var settings = RequestBodyCaptureSettings.Create(true, null, int.MaxValue, null);

		Assert.Equal(int.MaxValue, settings.MaxSize);
	}

	// ----- scopes -----

	public static TheoryData<string, string?, string[]?> CommaSeparatedConformanceCases()
	{
		var data = new TheoryData<string, string?, string[]?>();

		foreach (var testCase in CrossEdotCases.Read(CrossEdotCases.CommaSeparatedLists))
		{
			var value = testCase.GetProperty("value");
			var expected = testCase.GetProperty("expected");

			data.Add(
				testCase.GetProperty("description").GetString()!,
				value.ValueKind == System.Text.Json.JsonValueKind.Null ? null : value.GetString(),
				expected.ValueKind == System.Text.Json.JsonValueKind.Null ? null : [.. expected.EnumerateArray().Select(e => e.GetString()!)]);
		}

		return data;
	}

	[Theory]
	[MemberData(nameof(CommaSeparatedConformanceCases))]
	public void Scopes_FollowTheCrossEdotCommaSeparatedListRules(string description, string? value, string[]? expected)
	{
		_ = description;
		Assert.Equal(expected, CaptureBodyParsers.ParseScopes(value));
	}

	[Fact]
	public void CommaSeparatedConformanceFile_IsNotEmpty() =>
		Assert.NotEmpty(CrossEdotCases.Read(CrossEdotCases.CommaSeparatedLists));

	[Theory]
	[InlineData(new[] { "http.server.request" }, true)]
	[InlineData(new[] { "http.*" }, true)]
	[InlineData(new[] { "*" }, true)]
	[InlineData(new[] { "http.server.?equest" }, true)]
	[InlineData(new[] { "messaging.*", "http.server.*" }, true)]
	[InlineData(new[] { "HTTP.server.request" }, false)]
	[InlineData(new[] { "http.server.response" }, false)]
	[InlineData(new[] { "http.client.*" }, false)]
	[InlineData(new string[0], false)]
	public void Scopes_SelectHttpServerRequestCapture_CaseSensitively(string[] scopes, bool active)
	{
		Assert.Equal(active, RequestBodyCaptureSettings.Create(true, scopes, null, null).CapturesHttpServerRequests);
		Assert.False(RequestBodyCaptureSettings.Create(false, scopes, null, null).CapturesHttpServerRequests);
	}

	[Fact]
	public void Scopes_ExplicitEmptyList_OverridesALowerSource_AndCapturesNothing()
	{
		var sut = new CompositeElasticOpenTelemetryOptions(
			ConfigFrom(new() { [Section + "Scopes"] = "http.server.request" }),
			new Hashtable { { ELASTIC_OTEL_CAPTURE_BODY_ENABLED, "true" }, { ELASTIC_OTEL_CAPTURE_BODY_SCOPES, "," } });

		Assert.Empty(sut.CaptureBodyScopes);
		Assert.False(HttpServerCaptureSettings.FromOptions(sut).RequestBody.CapturesHttpServerRequests);
	}

	[Fact]
	public void Scopes_AreKeptAsConfigured()
	{
		var sut = new CompositeElasticOpenTelemetryOptions(new Hashtable { { ELASTIC_OTEL_CAPTURE_BODY_SCOPES, " HTTP.Server.* , a b " } });

		Assert.Equal(["HTTP.Server.*", "a b"], sut.CaptureBodyScopes);
		Assert.Empty(sut.DeferredParsingDiagnostics);
	}

	[Fact]
	public void Scopes_IConfigurationArray_IsReadAsAList()
	{
		var sut = new CompositeElasticOpenTelemetryOptions(ConfigFrom(new()
		{
			[Section + "Scopes:0"] = "a,b",
			[Section + "Scopes:1"] = " http.server.request "
		}));

		Assert.Equal(["a,b", "http.server.request"], sut.CaptureBodyScopes);
	}

	[Theory]
	[InlineData("""{"Enabled":true,"Scopes":[]}""", true)]
	[InlineData("""{"Enabled":true,"HttpMediaTypes":[]}""", true)]
	[InlineData("""{"Enabled":true,"Scopes":""}""", true)]
	[InlineData("""{"Enabled":true,"HttpMediaTypes":""}""", true)]
	[InlineData("""{"Enabled":true,"Scopes":","}""", false)]
	[InlineData("""{"Enabled":true,"HttpMediaTypes":","}""", false)]
	[InlineData("""{"Enabled":false,"Scopes":[],"HttpMediaTypes":[]}""", false)]
	public void IConfiguration_EmptyArraysAreUnset_WhileCommaOrDisabledPreventsCapture(string bodyOptions, bool captures)
	{
		using var json = new MemoryStream(Encoding.UTF8.GetBytes(
			"""{"Elastic":{"OpenTelemetry":{"CaptureBody":""" + bodyOptions + "}}}"));
		var configuration = new ConfigurationBuilder().AddJsonStream(json).Build();
		var sut = new CompositeElasticOpenTelemetryOptions(configuration, new Hashtable());
		var requestBody = HttpServerCaptureSettings.FromOptions(sut).RequestBody;

		Assert.Equal(captures, requestBody.CapturesHttpServerRequests && requestBody.MatchesMediaType("text/plain"));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void Options_EmptyBodyLists_OverrideNonEmptyLowerSources(bool clearScopes)
	{
		var options = new ElasticOpenTelemetryOptions
		{
			CaptureBody = new()
			{
				Scopes = clearScopes ? [] : null,
				HttpMediaTypes = clearScopes ? null : []
			}
		};
		var environment = new Hashtable
		{
			{ ELASTIC_OTEL_CAPTURE_BODY_ENABLED, "true" },
			{ ELASTIC_OTEL_CAPTURE_BODY_SCOPES, "*" },
			{ ELASTIC_OTEL_CAPTURE_BODY_HTTP_MEDIA_TYPES, "*" }
		};
		var sut = new CompositeElasticOpenTelemetryOptions(ConfigFrom([]), options, environment);
		var requestBody = HttpServerCaptureSettings.FromOptions(sut).RequestBody;

		Assert.False(requestBody.CapturesHttpServerRequests && requestBody.MatchesMediaType("text/plain"));
	}

	// ----- http_media_types -----

	private static string[] ParseMediaTypes(string text, List<ConfigParsingDiagnostic>? diagnostics = null) =>
		CaptureBodyParsers.ParseHttpMediaTypes(text, MediaTypesKey, ConfigSource.Environment, diagnostics)
			?? throw new InvalidOperationException("A non-empty value always parses to a list.");

	[Fact]
	public void MediaTypes_AreLowerCasedDeduplicatedAndKeptInFirstSeenOrder()
	{
		var diagnostics = new List<ConfigParsingDiagnostic>();

		Assert.Equal(["application/json", "text/*", "*+xml"], ParseMediaTypes(" Application/JSON ,text/*, application/json, *+XML,TEXT/*", diagnostics));
		Assert.Empty(diagnostics);
	}

	[Theory]
	[InlineData("application/json; charset=utf-8", nameof(ConfigParsingDiagnosticKind.MediaTypePatternHasParameters))]
	[InlineData("text/*;q=0.5", nameof(ConfigParsingDiagnosticKind.MediaTypePatternHasParameters))]
	[InlineData("application/ json", nameof(ConfigParsingDiagnosticKind.MediaTypePatternInvalidCharacter))]
	[InlineData("text/é", nameof(ConfigParsingDiagnosticKind.MediaTypePatternInvalidCharacter))]
	[InlineData("text/pl\u0001ain", nameof(ConfigParsingDiagnosticKind.MediaTypePatternInvalidCharacter))]
	[InlineData("json", nameof(ConfigParsingDiagnosticKind.MediaTypePatternCannotMatch))]
	[InlineData("multipart/*", nameof(ConfigParsingDiagnosticKind.MediaTypePatternMultipart))]
	[InlineData("MULTIPART/form-data", nameof(ConfigParsingDiagnosticKind.MediaTypePatternMultipart))]
	public void MediaTypes_PatternsThatCanNeverMatch_AreRemovedWithAWarning(string pattern, string kind)
	{
		var diagnostics = new List<ConfigParsingDiagnostic>();

		var result = ParseMediaTypes($"{pattern},text/plain", diagnostics);

		Assert.Equal(["text/plain"], result);
		var diagnostic = Assert.Single(diagnostics);
		Assert.Equal(Enum.Parse<ConfigParsingDiagnosticKind>(kind), diagnostic.Kind);
		Assert.Equal(pattern, diagnostic.Value);
		Assert.Equal(MediaTypesKey, diagnostic.SettingKey);
	}

	[Theory]
	[InlineData("*")]
	[InlineData("*/*")]
	[InlineData("multi*")]
	[InlineData("?ultipart/*")]
	[InlineData("application/*")]
	public void MediaTypes_WildcardsThatCanMatchOtherTypes_AreKept(string pattern) =>
		Assert.Equal([pattern], ParseMediaTypes(pattern));

	[Fact]
	public void MediaTypes_AllPatternsRemoved_IsAnExplicitEmptyList_ThatOverridesALowerSource()
	{
		var sut = new CompositeElasticOpenTelemetryOptions(
			ConfigFrom(new() { [Section + "HttpMediaTypes"] = "application/json" }),
			new Hashtable { { ELASTIC_OTEL_CAPTURE_BODY_HTTP_MEDIA_TYPES, "application/json; charset=utf-8" } });

		Assert.Empty(sut.CaptureBodyHttpMediaTypes);
	}

	[Fact]
	public void MediaTypes_DefaultList_IsTheCrossEdotDefault()
	{
		var sut = new CompositeElasticOpenTelemetryOptions(new Hashtable());

		Assert.Equal(["text/*", "*/json", "*+json", "*/xml", "*+xml", "*/yaml", "*+yaml"], sut.CaptureBodyHttpMediaTypes);
		Assert.False(sut.CaptureBodyEnabled);
		Assert.Equal(["http.server.request"], sut.CaptureBodyScopes);
		Assert.Equal(1024, sut.CaptureBodyMaxSize);
	}

	[Fact]
	public void MediaTypes_FromOptions_AreNormalisedAndOwned()
	{
		var patterns = new[] { "Text/Plain", null!, " ", "text/plain;x=y" };
		var sut = new CompositeElasticOpenTelemetryOptions(
			new ElasticOpenTelemetryOptions { CaptureBody = new CaptureBodyOptions { HttpMediaTypes = patterns } });

		patterns[0] = "changed/after";

		Assert.Equal(["text/plain"], sut.CaptureBodyHttpMediaTypes);
		Assert.Contains(sut.DeferredParsingDiagnostics, d => d is { Kind: ConfigParsingDiagnosticKind.MediaTypePatternHasParameters, Source: ConfigSource.Options });
	}

	[Fact]
	public void MediaTypes_IConfigurationArray_IsNotSplitOnCommas_AndIsNormalised()
	{
		var sut = new CompositeElasticOpenTelemetryOptions(ConfigFrom(new()
		{
			[Section + "HttpMediaTypes:0"] = "Application/JSON",
			[Section + "HttpMediaTypes:1"] = "text/plain,text/csv"
		}));

		// An array item keeps a literal comma; as a media type pattern it can still match nothing but is valid ASCII.
		Assert.Equal(["application/json", "text/plain,text/csv"], sut.CaptureBodyHttpMediaTypes);
	}

	[Theory]
	[InlineData(new[] { "application/x-www-form-urlencoded" }, true)]
	[InlineData(new[] { "application/*" }, true)]
	[InlineData(new[] { "*/*" }, true)]
	[InlineData(new[] { "*" }, true)]
	[InlineData(new[] { "*/x-www-form-urlencoded" }, true)]
	[InlineData(new[] { "text/*", "*/json", "*+json", "*/xml", "*+xml", "*/yaml", "*+yaml" }, false)]
	[InlineData(new[] { "application/json" }, false)]
	public void FormData_IsDetectedByEvaluatingThePatterns(string[] patterns, bool capturesForms)
	{
		Assert.Equal(capturesForms, RequestBodyCaptureSettings.Create(true, null, null, patterns).CapturesFormData);
		Assert.False(RequestBodyCaptureSettings.Create(false, null, null, patterns).CapturesFormData);
	}

	// ----- policy -----

	[Fact]
	public void Policy_DefaultsAreTheDisabledSingleton()
	{
		Assert.Same(RequestBodyCaptureSettings.Disabled, RequestBodyCaptureSettings.Create(null, null, null, null));
		Assert.Same(HttpServerCaptureSettings.Empty, HttpServerCaptureSettings.FromOptions(new CompositeElasticOpenTelemetryOptions(new Hashtable())));
	}

	[Fact]
	public void Policy_BodyOnly_EnablesHttpServerCapture()
	{
		var settings = HttpServerCaptureSettings.FromOptions(new CompositeElasticOpenTelemetryOptions(new Hashtable { { ELASTIC_OTEL_CAPTURE_BODY_ENABLED, "true" } }));

		Assert.True(settings.IsEnabled);
		Assert.False(settings.IsHeaderCaptureEnabled);
		Assert.True(settings.RequestBody.CapturesHttpServerRequests);
	}

	[Fact]
	public void Policy_Comparison_IgnoresInactivePolicies_AndComparesActiveOnes()
	{
		var disabled = RequestBodyCaptureSettings.Create(false, null, 10, ["text/plain"]);
		var outOfScope = RequestBodyCaptureSettings.Create(true, ["messaging.*"], null, null);
		var active = RequestBodyCaptureSettings.Create(true, null, null, null);

		Assert.True(disabled.HasSamePolicy(RequestBodyCaptureSettings.Disabled));
		Assert.True(outOfScope.HasSamePolicy(disabled));
		Assert.False(active.HasSamePolicy(disabled));
		Assert.True(active.HasSamePolicy(RequestBodyCaptureSettings.Create(true, ["*"], null, null)));
		Assert.False(active.HasSamePolicy(RequestBodyCaptureSettings.Create(true, null, 2048, null)));
		Assert.False(active.HasSamePolicy(RequestBodyCaptureSettings.Create(true, null, null, ["text/*"])));

		Assert.False(HttpServerCaptureSettings.Create(null, null, active).HasSamePolicy(HttpServerCaptureSettings.Empty));
	}

	[Fact]
	public void Options_DifferingOnlyInBodySettings_AreNotEqual()
	{
		var a = new CompositeElasticOpenTelemetryOptions(new Hashtable { { ELASTIC_OTEL_CAPTURE_BODY_ENABLED, "true" } });
		var b = new CompositeElasticOpenTelemetryOptions(new Hashtable { { ELASTIC_OTEL_CAPTURE_BODY_ENABLED, "true" }, { ELASTIC_OTEL_CAPTURE_BODY_MAX_SIZE, "10" } });
		var c = new CompositeElasticOpenTelemetryOptions(new Hashtable { { ELASTIC_OTEL_CAPTURE_BODY_ENABLED, "true" } });

		Assert.NotEqual(a, b);
		Assert.Equal(a, c);
		Assert.Equal(a.GetHashCode(), c.GetHashCode());
	}

	// ----- diagnostics -----

	[Fact]
	public void EmitDeferredParsingDiagnostics_LogsInvalidSettingsAndPatterns_AsWarnings()
	{
		var sut = new CompositeElasticOpenTelemetryOptions(new Hashtable
		{
			{ ELASTIC_OTEL_CAPTURE_BODY_ENABLED, "yes" },
			{ ELASTIC_OTEL_CAPTURE_BODY_MAX_SIZE, "0" },
			{ ELASTIC_OTEL_CAPTURE_BODY_HTTP_MEDIA_TYPES, "application/json;charset=utf-8,multipart/*,text/plain" }
		});
		var logger = new TestLogger(output);

		sut.EmitDeferredParsingDiagnostics(logger);

		Assert.Equal(4, logger.Messages.Count);
		Assert.All(logger.Messages, m => Assert.Contains("[Warning]", m));
		Assert.Single(logger.Messages, m => m.Contains("'yes'") && m.Contains($"'{EnabledKey}' from [Environment]") && m.Contains("true or false"));
		Assert.Single(logger.Messages, m => m.Contains("'0'") && m.Contains($"'{MaxSizeKey}' from [Environment]") && m.Contains("an integer of 1 or more"));
		Assert.Single(logger.Messages, m => m.Contains("'application/json;charset=utf-8'") && m.Contains("parameters"));
		Assert.Single(logger.Messages, m => m.Contains("'multipart/*'") && m.Contains("multipart bodies are never captured"));
	}

	[Fact]
	public void Registration_LogsTheEffectiveBodyPolicy_AndWarnsOnceAboutFormData()
	{
		var options = new CompositeElasticOpenTelemetryOptions(new Hashtable
		{
			{ ELASTIC_OTEL_CAPTURE_BODY_ENABLED, "true" },
			{ ELASTIC_OTEL_CAPTURE_BODY_HTTP_MEDIA_TYPES, "application/*" }
		});
		var registration = new HttpServerCaptureRegistration(new SettingsHolder<TraceRuntimeSettings>(TraceRuntimeSettings.FromOptions(options)));
		var logger = new TestLogger(output);

		registration.LogEffectiveConfiguration(logger);
		registration.LogEffectiveConfiguration(logger);

		Assert.Single(logger.Messages, m => m.Contains("[Information]") && m.Contains("HTTP request body capture is enabled") &&
			m.Contains("Max size: 1024 bytes") && m.Contains("HTTP media types: [application/*]"));
		Assert.Single(logger.Messages, m => m.Contains("[Warning]") && m.Contains("application/x-www-form-urlencoded"));
	}

	[Fact]
	public void Registration_LogsADisabledBodyPolicy_AtDebug_WithoutAFormWarning()
	{
		var options = new CompositeElasticOpenTelemetryOptions(new Hashtable { { ELASTIC_OTEL_CAPTURE_BODY_HTTP_MEDIA_TYPES, "*" } });
		var registration = new HttpServerCaptureRegistration(new SettingsHolder<TraceRuntimeSettings>(TraceRuntimeSettings.FromOptions(options)));
		var logger = new TestLogger(output);

		registration.LogEffectiveConfiguration(logger);

		Assert.Single(logger.Messages, m => m.Contains("[Debug]") && m.Contains("HTTP request body capture is disabled"));
		Assert.DoesNotContain(logger.Messages, m => m.Contains("application/x-www-form-urlencoded"));
	}
}
