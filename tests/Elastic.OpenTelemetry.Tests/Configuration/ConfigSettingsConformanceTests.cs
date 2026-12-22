// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Collections;
using System.Text.RegularExpressions;
using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Configuration.Instrumentations;

namespace Elastic.OpenTelemetry.Tests.Configuration;

/// <summary>
/// Checks binding, typed property values, precedence, equality, hashing and diagnostics for every setting.
/// </summary>
/// <remarks>
/// Each declaration needs a row. Literal names and keys keep the expected user-facing contract independent
/// of the declarations.
/// </remarks>
public partial class ConfigSettingsConformanceTests
{
	private const string Section = "Elastic:OpenTelemetry:";

	/// <param name="Name">The name the setting is logged under.</param>
	/// <param name="AssertValue">Checks the configured value through the typed options property.</param>
	/// <param name="EnvironmentVariable">The environment variable it is bound from, if any.</param>
	/// <param name="ConfigurationKey">The full <see cref="IConfiguration"/> key it is bound from, if any.</param>
	/// <param name="Text">A valid, non-default value as a user would write it in either of those.</param>
	/// <param name="Logged">How that value appears in the log.</param>
	/// <param name="Options">Public options that configure the same value, if the setting can be set that way.</param>
	/// <param name="Sensitive">Whether the value must be redacted wherever it is logged.</param>
	/// <param name="DerivedDefault">Whether the unconfigured value is derived rather than declared.</param>
	/// <param name="Environment">
	/// For the settings derived from the family of instrumentation variables rather than bound from one
	/// variable: an environment that gives the setting the <paramref name="Logged"/> value.
	/// </param>
	private sealed record Row(
		string Name,
		Action<CompositeElasticOpenTelemetryOptions> AssertValue,
		string? EnvironmentVariable = null,
		string? ConfigurationKey = null,
		string? Text = null,
		string? Logged = null,
		Func<ElasticOpenTelemetryOptions>? Options = null,
		bool Sensitive = false,
		bool DerivedDefault = false,
		Hashtable? Environment = null);

	private static readonly Row[] Rows =
	[
		new("LogTargets", o => Assert.Equal(LogTargets.StdOut, o.LogTargets),
			"ELASTIC_OTEL_LOG_TARGETS", Section + "LogTargets", "stdout", "StdOut",
			() => new ElasticOpenTelemetryOptions { LogTargets = LogTargets.StdOut }, DerivedDefault: true),

		new("LogDirectory", o => Assert.Equal("/var/log/edot", o.LogDirectory),
			"OTEL_DOTNET_AUTO_LOG_DIRECTORY", Section + "LogDirectory", "/var/log/edot", "/var/log/edot",
			() => new ElasticOpenTelemetryOptions { LogDirectory = "/var/log/edot" }, DerivedDefault: true),

		new("LogLevel", o => Assert.Equal(LogLevel.Error, o.LogLevel),
			"OTEL_LOG_LEVEL", Section + "LogLevel", "error", "Error",
			() => new ElasticOpenTelemetryOptions { LogLevel = LogLevel.Error }),

		new("Signals", o => Assert.Equal(Signals.All & ~Signals.Traces, o.Signals), Logged: "-2",
			Environment: new Hashtable { { "OTEL_DOTNET_AUTO_TRACES_INSTRUMENTATION_ENABLED", "false" } }),

		new("Tracing", o => Assert.True(o.Tracing.SetEquals(TraceInstrumentations.All.Except([TraceInstrumentation.Elasticsearch]))),
			Logged: "All Except: Elasticsearch",
			Environment: new Hashtable { { "OTEL_DOTNET_AUTO_TRACES_ELASTICSEARCH_INSTRUMENTATION_ENABLED", "false" } }),

		new("Metrics", o => Assert.True(o.Metrics.SetEquals(MetricInstrumentations.All.Except([MetricInstrumentation.Process]))),
			Logged: "All Except: Process",
			Environment: new Hashtable { { "OTEL_DOTNET_AUTO_METRICS_PROCESS_INSTRUMENTATION_ENABLED", "false" } }),

		new("Logging", o => Assert.Empty(o.Logging), Logged: "None",
			Environment: new Hashtable { { "OTEL_DOTNET_AUTO_LOGS_ILOGGER_INSTRUMENTATION_ENABLED", "false" } }),

		new("SkipOtlpExporter", o => Assert.True(o.SkipOtlpExporter),
			"ELASTIC_OTEL_SKIP_OTLP_EXPORTER", Section + "SkipOtlpExporter", "true", "True",
			() => new ElasticOpenTelemetryOptions { SkipOtlpExporter = true }),

		new("SkipInstrumentationAssemblyScanning", o => Assert.True(o.SkipInstrumentationAssemblyScanning),
			"ELASTIC_OTEL_SKIP_ASSEMBLY_SCANNING", Section + "SkipInstrumentationAssemblyScanning", "true", "True",
			() => new ElasticOpenTelemetryOptions { SkipInstrumentationAssemblyScanning = true }),

		new("OpAmpEndpoint", o => Assert.Equal("http://localhost:4320", o.OpAmpEndpoint),
			"ELASTIC_OTEL_OPAMP_ENDPOINT", Section + "OpAmpEndpoint", "http://localhost:4320", "http://localhost:4320",
			() => new ElasticOpenTelemetryOptions { OpAmpClientOptions = new OpAmpClientOptions { Endpoint = "http://localhost:4320" } }),

		new("OpAmpHeaders", o => Assert.Equal("Authorization=ApiKey SECRET", o.OpAmpHeaders),
			"ELASTIC_OTEL_OPAMP_HEADERS", Section + "OpAmpHeaders", "Authorization=ApiKey SECRET", "Authorization=<redacted>",
			() => new ElasticOpenTelemetryOptions { OpAmpClientOptions = new OpAmpClientOptions { Headers = "Authorization=ApiKey SECRET" } }, Sensitive: true),

		// Bound from root-level IConfiguration keys, not from the Elastic:OpenTelemetry section.
		new("ResourceAttributes", o => Assert.Equal("service.name=svc", o.ResourceAttributes),
			"OTEL_RESOURCE_ATTRIBUTES", "OTEL_RESOURCE_ATTRIBUTES", "service.name=svc", "service.name=svc"),

		new("ServiceName", o => Assert.Equal("svc", o.ServiceName),
			"OTEL_SERVICE_NAME", "OTEL_SERVICE_NAME", "svc", "svc"),

		new("HttpServer:CaptureRequestHeaders", o =>
			{
				Assert.NotNull(o.HttpServerCaptureRequestHeaders);
				Assert.Equal(["x-request-id"], o.HttpServerCaptureRequestHeaders);
			},
			"ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS", Section + "HttpServer:CaptureRequestHeaders", "X-Request-Id", "[x-request-id]",
			() => new ElasticOpenTelemetryOptions { HttpServer = new HttpServerOptions { CaptureRequestHeaders = ["X-Request-Id"] } }),

		new("HttpServer:CaptureResponseHeaders", o =>
			{
				Assert.NotNull(o.HttpServerCaptureResponseHeaders);
				Assert.Equal(["x-response-id"], o.HttpServerCaptureResponseHeaders);
			},
			"ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_RESPONSE_HEADERS", Section + "HttpServer:CaptureResponseHeaders", "X-Response-Id", "[x-response-id]",
			() => new ElasticOpenTelemetryOptions { HttpServer = new HttpServerOptions { CaptureResponseHeaders = ["X-Response-Id"] } }),

		new("CaptureBody:Enabled", o => Assert.True(o.CaptureBodyEnabled),
			"ELASTIC_OTEL_CAPTURE_BODY_ENABLED", Section + "CaptureBody:Enabled", "true", "True",
			() => new ElasticOpenTelemetryOptions { CaptureBody = new CaptureBodyOptions { Enabled = true } }),

		new("CaptureBody:Scopes", o => Assert.Equal(["http.*"], o.CaptureBodyScopes),
			"ELASTIC_OTEL_CAPTURE_BODY_SCOPES", Section + "CaptureBody:Scopes", "http.*", "[http.*]",
			() => new ElasticOpenTelemetryOptions { CaptureBody = new CaptureBodyOptions { Scopes = ["http.*"] } }),

		new("CaptureBody:MaxSize", o => Assert.Equal(4096, o.CaptureBodyMaxSize),
			"ELASTIC_OTEL_CAPTURE_BODY_MAX_SIZE", Section + "CaptureBody:MaxSize", "4096", "4096",
			() => new ElasticOpenTelemetryOptions { CaptureBody = new CaptureBodyOptions { MaxSize = 4096 } }),

		new("CaptureBody:HttpMediaTypes", o => Assert.Equal(["application/json"], o.CaptureBodyHttpMediaTypes),
			"ELASTIC_OTEL_CAPTURE_BODY_HTTP_MEDIA_TYPES", Section + "CaptureBody:HttpMediaTypes", "Application/JSON", "[application/json]",
			() => new ElasticOpenTelemetryOptions { CaptureBody = new CaptureBodyOptions { HttpMediaTypes = ["Application/JSON"] } })
	];

	public static TheoryData<string> DeclaredSettings()
	{
		var data = new TheoryData<string>();

		foreach (var setting in ConfigSettings.All)
			data.Add(setting.Name);

		return data;
	}

	[GeneratedRegex(@"Configured value for ([\w:]+): '")]
	private static partial Regex ConfiguredValueName();

	[Fact]
	public void Declarations_AreExactlyTheExpectedSettings_InLoggingOrder()
	{
		var expected = Rows.Select(r =>
			$"{r.Name} env={r.EnvironmentVariable} key={r.ConfigurationKey} options={r.Options is not null} sensitive={r.Sensitive} derivedDefault={r.DerivedDefault}");

		var declared = ConfigSettings.All.Select(s =>
			$"{s.Name} env={s.EnvironmentVariable} key={s.ConfigurationKey} options={s.HasOptionsSource} sensitive={s.Redact is not null} derivedDefault={s.DerivedDefault}");

		Assert.Equal(expected.ToArray(), declared.ToArray());
		Assert.Equal(Enumerable.Range(0, ConfigSettings.All.Count), ConfigSettings.All.Select(s => s.Ordinal));
	}

	[Fact]
	public void EverySetting_IsLoggedOnce_InDeclarationOrder()
	{
		var sut = new CompositeElasticOpenTelemetryOptions(new Hashtable());

		var logged = Capture(sut.LogConfigSources).Select(l => ConfiguredValueName().Match(l).Groups[1].Value);

		Assert.Equal(ConfigSettings.All.Select(s => s.Name).ToArray(), logged.ToArray());
	}

	[Theory]
	[MemberData(nameof(DeclaredSettings))]
	public void Setting_IsBoundFromItsEnvironmentVariable(string name)
	{
		var row = RowFor(name);

		if (row.EnvironmentVariable is null)
		{
			// Derived from the instrumentation variables, which also move Signals, so only this line is checked.
			Assert.NotNull(row.Environment);
			var derived = new CompositeElasticOpenTelemetryOptions(row.Environment);
			row.AssertValue(derived);
			Assert.Contains($"Information|Configured value for {name}: '{row.Logged}' from [Environment]", Capture(derived.LogConfigSources));
			return;
		}

		var sut = new CompositeElasticOpenTelemetryOptions(new Hashtable { { row.EnvironmentVariable, row.Text } });

		AssertOnlyThisSettingIsConfigured(sut, row, ConfigSource.Environment);
	}

	[Theory]
	[MemberData(nameof(DeclaredSettings))]
	public void Setting_IsBoundFromItsConfigurationKey(string name)
	{
		var row = RowFor(name);

		if (row.ConfigurationKey is null)
			return;

		var sut = new CompositeElasticOpenTelemetryOptions(Configuration(row), new Hashtable());

		AssertOnlyThisSettingIsConfigured(sut, row, ConfigSource.IConfiguration);
	}

	[Theory]
	[MemberData(nameof(DeclaredSettings))]
	public void Setting_IsCopiedFromOptions(string name)
	{
		var row = RowFor(name);

		if (row.Options is null)
			return;

		var sut = new CompositeElasticOpenTelemetryOptions(new ConfigurationBuilder().Build(), row.Options(), new Hashtable());

		AssertOnlyThisSettingIsConfigured(sut, row, ConfigSource.Options);
	}

	[Theory]
	[MemberData(nameof(DeclaredSettings))]
	public void Setting_FollowsSourcePrecedence(string name)
	{
		var row = RowFor(name);

		if (row.EnvironmentVariable is null || row.ConfigurationKey is null)
			return;

		var environment = new Hashtable { { row.EnvironmentVariable, row.Text } };

		// Environment variables win over IConfiguration.
		var fromBoth = new CompositeElasticOpenTelemetryOptions(Configuration(row), environment);
		AssertOnlyThisSettingIsConfigured(fromBoth, row, ConfigSource.Environment);

		if (row.Options is null)
			return;

		// Options win over both.
		var fromAll = new CompositeElasticOpenTelemetryOptions(Configuration(row), row.Options(), environment);
		AssertOnlyThisSettingIsConfigured(fromAll, row, ConfigSource.Options);
	}

	[Theory]
	[MemberData(nameof(DeclaredSettings))]
	public void Setting_TakesPartInEqualityAndHashing(string name)
	{
		var row = RowFor(name);

		Hashtable ConfiguredEnvironment() => row.EnvironmentVariable is null
			? [with(row.Environment!)]
			: new Hashtable { { row.EnvironmentVariable, row.Text } };

		var configured = new CompositeElasticOpenTelemetryOptions(ConfiguredEnvironment());
		var configuredAgain = new CompositeElasticOpenTelemetryOptions(ConfiguredEnvironment());
		var defaults = new CompositeElasticOpenTelemetryOptions(new Hashtable());

		Assert.NotEqual(defaults, configured);
		Assert.NotEqual(configured, defaults);
		Assert.Equal(configured, configuredAgain);
		Assert.Equal(configured.GetHashCode(), configuredAgain.GetHashCode());
	}

	[Theory]
	[MemberData(nameof(DeclaredSettings))]
	public void Setting_IsReportedWhenPresentInApplicationConfiguration(string name)
	{
		var row = RowFor(name);

		if (row.ConfigurationKey is null)
			return;

		var sut = new CompositeElasticOpenTelemetryOptions(Configuration(row), new Hashtable());

		// Section keys are reported by name, root-level keys by the key itself.
		var expected = row.ConfigurationKey.StartsWith(Section, StringComparison.Ordinal)
			? $"Information|IConfiguration [MemoryConfigurationProvider] '{row.Name}' = '{(row.Sensitive ? row.Logged : row.Text)}'"
			: $"Information|IConfiguration [MemoryConfigurationProvider] '{row.ConfigurationKey}' = '{row.Text}'";

		Assert.Equal(expected, Assert.Single(Capture(sut.LogApplicationConfigurationValues)));
	}

	[Theory]
	[MemberData(nameof(DeclaredSettings))]
	public void Setting_IsRedactedEverywhere_WhenSensitive(string name)
	{
		var row = RowFor(name);

		if (!row.Sensitive)
		{
			if (row.EnvironmentVariable is not null)
				Assert.Equal(row.Text, EnvironmentVariables.RedactIfSensitive(row.EnvironmentVariable, row.Text!));

			return;
		}

		// A sensitive setting needs a sample that would be noticed if it leaked, from every source.
		Assert.Contains("SECRET", row.Text);
		Assert.NotNull(row.EnvironmentVariable);
		Assert.NotNull(row.ConfigurationKey);
		Assert.NotNull(row.Options);

		// The environment variable is never logged at all: this is what the bootstrap log and the
		// environment variable dump in the preamble go through.
		Assert.Contains(row.EnvironmentVariable, EnvironmentVariables.SensitiveEnvironmentVariables);
		Assert.Equal("<redacted>", EnvironmentVariables.RedactIfSensitive(row.EnvironmentVariable, row.Text!));

		CompositeElasticOpenTelemetryOptions[] fromEachSource =
		[
			new(new Hashtable { { row.EnvironmentVariable, row.Text } }),
			new(Configuration(row), new Hashtable()),
			new(new ConfigurationBuilder().Build(), row.Options(), new Hashtable())
		];

		foreach (var sut in fromEachSource)
		{
			var lines = Capture(sut.LogConfigSources).Concat(Capture(sut.LogApplicationConfigurationValues)).ToArray();

			Assert.DoesNotContain(lines, l => l.Contains("SECRET", StringComparison.Ordinal));
			Assert.Contains(lines, l => l.Contains($"Configured value for {name}: '{row.Logged}' from [", StringComparison.Ordinal));
		}
	}

	private static Row RowFor(string name) =>
		Rows.SingleOrDefault(r => r.Name == name)
			?? throw new InvalidOperationException($"Setting '{name}' is declared in {nameof(ConfigSettings)} but has no row in {nameof(ConfigSettingsConformanceTests)}.{nameof(Rows)}.");

	private static IConfiguration Configuration(Row row) =>
		new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { { row.ConfigurationKey!, row.Text } }).Build();

	/// <summary>
	/// Asserts that the setting is logged with its expected value from <paramref name="source"/>, and that
	/// every other setting is still at its default: binding one setting must not touch another.
	/// </summary>
	private static void AssertOnlyThisSettingIsConfigured(CompositeElasticOpenTelemetryOptions sut, Row row, ConfigSource source)
	{
		row.AssertValue(sut);
		var lines = Capture(sut.LogConfigSources);

		Assert.Equal(ConfigSettings.All.Count, lines.Count);

		for (var i = 0; i < lines.Count; i++)
		{
			var setting = ConfigSettings.All[i];

			if (setting.Name == row.Name)
			{
				Assert.Equal($"Information|Configured value for {row.Name}: '{row.Logged}' from [{source}]", lines[i]);
			}
			else
			{
				Assert.StartsWith($"Debug|Configured value for {setting.Name}: '", lines[i]);
				Assert.EndsWith("' from [Default]", lines[i]);
			}
		}
	}

	private static List<string> Capture(Action<ILogger> act)
	{
		var logger = new CapturingLogger();
		act(logger);
		return logger.Lines;
	}

	/// <summary>Captures each entry as <c>{Level}|{formatted message}</c>, with no timestamp or other prefix.</summary>
	private sealed class CapturingLogger : ILogger
	{
		public List<string> Lines { get; } = [];

		public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

		public bool IsEnabled(LogLevel logLevel) => true;

		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
			Lines.Add($"{logLevel}|{formatter(state, exception)}");
	}
}
