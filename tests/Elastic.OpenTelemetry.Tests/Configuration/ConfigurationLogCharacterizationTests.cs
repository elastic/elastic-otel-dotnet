// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Collections;
using Elastic.OpenTelemetry.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

using static Elastic.OpenTelemetry.Configuration.EnvironmentVariables;

namespace Elastic.OpenTelemetry.Tests.Configuration;

/// <summary>
/// Checks diagnostic log text, levels and ordering for environment, configuration and options inputs.
/// </summary>
public class ConfigurationLogCharacterizationTests
{
	[Fact]
	public void LogConfigSources_Defaults()
	{
		var sut = new CompositeElasticOpenTelemetryOptions(new Hashtable());

		AssertLines(sut.LogConfigSources,
			"Debug|Configured value for LogTargets: '<null>' from [Default]",
			"Debug|Configured value for LogDirectory: '<null>' from [Default]",
			"Debug|Configured value for LogLevel: 'Warning' from [Default]",
			"Debug|Configured value for Signals: 'All' from [Default]",
			"Debug|Configured value for Tracing: 'All' from [Default]",
			"Debug|Configured value for Metrics: 'All' from [Default]",
			"Debug|Configured value for Logging: 'All' from [Default]",
			"Debug|Configured value for SkipOtlpExporter: 'False' from [Default]",
			"Debug|Configured value for SkipInstrumentationAssemblyScanning: 'False' from [Default]",
			"Debug|Configured value for OpAmpEndpoint: '<null>' from [Default]",
			"Debug|Configured value for OpAmpHeaders: '<null>' from [Default]",
			"Debug|Configured value for ResourceAttributes: '<null>' from [Default]",
			"Debug|Configured value for ServiceName: '<null>' from [Default]",
			"Debug|Configured value for HttpServer:CaptureRequestHeaders: '<null>' from [Default]",
			"Debug|Configured value for HttpServer:CaptureResponseHeaders: '<null>' from [Default]",
			"Debug|Configured value for CaptureBody:Enabled: 'False' from [Default]",
			"Debug|Configured value for CaptureBody:Scopes: '[http.server.request]' from [Default]",
			"Debug|Configured value for CaptureBody:MaxSize: '1024' from [Default]",
			"Debug|Configured value for CaptureBody:HttpMediaTypes: '[text/*, */json, *+json, */xml, *+xml, */yaml, *+yaml]' from [Default]");
	}

	[Fact]
	public void LogConfigSources_EverythingFromEnvironment()
	{
		var sut = new CompositeElasticOpenTelemetryOptions(new Hashtable
		{
			{ ELASTIC_OTEL_LOG_TARGETS, "file;stdout" },
			{ OTEL_DOTNET_AUTO_LOG_DIRECTORY, "/var/log/edot" },
			{ OTEL_LOG_LEVEL, "debug" },
			{ ELASTIC_OTEL_SKIP_OTLP_EXPORTER, "true" },
			{ ELASTIC_OTEL_SKIP_ASSEMBLY_SCANNING, "1" },
			{ ELASTIC_OTEL_OPAMP_ENDPOINT, "http://localhost:4320" },
			{ ELASTIC_OTEL_OPAMP_HEADERS, "Authorization=ApiKey SECRET1, X-Other=SECRET2" },
			{ OTEL_RESOURCE_ATTRIBUTES, "service.name=svc,service.version=1.2.3" },
			{ OTEL_SERVICE_NAME, "explicit" },
			{ ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS, "X-Request-Id, Accept" },
			{ ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_RESPONSE_HEADERS, "Content-Type" },
			{ ELASTIC_OTEL_CAPTURE_BODY_ENABLED, "TRUE" },
			{ ELASTIC_OTEL_CAPTURE_BODY_SCOPES, "http.server.*" },
			{ ELASTIC_OTEL_CAPTURE_BODY_MAX_SIZE, "2048" },
			{ ELASTIC_OTEL_CAPTURE_BODY_HTTP_MEDIA_TYPES, "Application/JSON, text/*" },
			{ OTEL_DOTNET_AUTO_METRICS_INSTRUMENTATION_ENABLED, "false" },
			{ "OTEL_DOTNET_AUTO_TRACES_ASPNETCORE_INSTRUMENTATION_ENABLED", "false" },
			{ "OTEL_DOTNET_AUTO_LOGS_ILOGGER_INSTRUMENTATION_ENABLED", "true" },
			{ DOTNET_RUNNING_IN_CONTAINER, "true" }
		});

		AssertLines(sut.LogConfigSources,
			"Information|Configured value for LogTargets: 'File, StdOut' from [Environment]",
			"Information|Configured value for LogDirectory: '/var/log/edot' from [Environment]",
			"Information|Configured value for LogLevel: 'Debug' from [Environment]",
			// Signals.All is ~0, so All without Metrics has no named combination and is formatted as a number.
			"Information|Configured value for Signals: '-3' from [Environment]",
			"Information|Configured value for Tracing: 'All Except: AspNetCore' from [Environment]",
			"Debug|Configured value for Metrics: 'All' from [Default]",
			"Information|Configured value for Logging: 'All' from [Environment]",
			"Information|Configured value for SkipOtlpExporter: 'True' from [Environment]",
			"Information|Configured value for SkipInstrumentationAssemblyScanning: 'True' from [Environment]",
			"Information|Configured value for OpAmpEndpoint: 'http://localhost:4320' from [Environment]",
			"Information|Configured value for OpAmpHeaders: 'Authorization=<redacted>,X-Other=<redacted>' from [Environment]",
			"Information|Configured value for ResourceAttributes: 'service.name=svc,service.version=1.2.3' from [Environment]",
			"Information|Configured value for ServiceName: 'explicit' from [Environment]",
			"Information|Configured value for HttpServer:CaptureRequestHeaders: '[x-request-id, accept]' from [Environment]",
			"Information|Configured value for HttpServer:CaptureResponseHeaders: '[content-type]' from [Environment]",
			"Information|Configured value for CaptureBody:Enabled: 'True' from [Environment]",
			"Information|Configured value for CaptureBody:Scopes: '[http.server.*]' from [Environment]",
			"Information|Configured value for CaptureBody:MaxSize: '2048' from [Environment]",
			"Information|Configured value for CaptureBody:HttpMediaTypes: '[application/json, text/*]' from [Environment]");
	}

	[Fact]
	public void LogConfigSources_EverythingFromIConfiguration()
	{
		var sut = new CompositeElasticOpenTelemetryOptions(FullConfiguration(), new Hashtable());

		AssertLines(sut.LogConfigSources,
			"Information|Configured value for LogTargets: 'StdOut' from [IConfiguration]",
			"Information|Configured value for LogDirectory: 'C:\\cfg' from [IConfiguration]",
			"Information|Configured value for LogLevel: 'Error' from [IConfiguration]",
			"Debug|Configured value for Signals: 'All' from [Default]",
			"Debug|Configured value for Tracing: 'All' from [Default]",
			"Debug|Configured value for Metrics: 'All' from [Default]",
			"Debug|Configured value for Logging: 'All' from [Default]",
			"Information|Configured value for SkipOtlpExporter: 'True' from [IConfiguration]",
			"Information|Configured value for SkipInstrumentationAssemblyScanning: 'True' from [IConfiguration]",
			"Information|Configured value for OpAmpEndpoint: 'http://cfg:4320' from [IConfiguration]",
			"Information|Configured value for OpAmpHeaders: 'Authorization=<redacted>' from [IConfiguration]",
			"Information|Configured value for ResourceAttributes: 'service.name=cfg-svc' from [IConfiguration]",
			"Information|Configured value for ServiceName: 'cfg-explicit' from [IConfiguration]",
			"Debug|Configured value for HttpServer:CaptureRequestHeaders: '<null>' from [Default]",
			"Debug|Configured value for HttpServer:CaptureResponseHeaders: '<null>' from [Default]",
			"Debug|Configured value for CaptureBody:Enabled: 'False' from [Default]",
			"Debug|Configured value for CaptureBody:Scopes: '[http.server.request]' from [Default]",
			"Debug|Configured value for CaptureBody:MaxSize: '1024' from [Default]",
			"Debug|Configured value for CaptureBody:HttpMediaTypes: '[text/*, */json, *+json, */xml, *+xml, */yaml, *+yaml]' from [Default]");
	}

	[Theory]
	// The category-specific level wins over the default level.
	[InlineData("Trace", "Information", "Information|Configured value for LogLevel: 'Trace' from [IConfiguration]", LogLevel.Trace)]
	[InlineData(null, "Information", "Information|Configured value for LogLevel: 'Information' from [IConfiguration]", LogLevel.Information)]
	// An unparseable level is still assigned (as null) from IConfiguration; the effective level stays Warning.
	[InlineData(null, "banana", "Information|Configured value for LogLevel: '<null>' from [IConfiguration]", LogLevel.Warning)]
	public void LogConfigSources_LogLevelFallsBackToLoggingSection(string? categoryLevel, string? defaultLevel, string expectedLine, LogLevel expectedLevel)
	{
		var values = new Dictionary<string, string?> { { "Elastic:OpenTelemetry:SkipOtlpExporter", "true" } };

		if (categoryLevel is not null)
			values.Add("Logging:LogLevel:Elastic.OpenTelemetry", categoryLevel);
		if (defaultLevel is not null)
			values.Add("Logging:LogLevel:Default", defaultLevel);

		var sut = new CompositeElasticOpenTelemetryOptions(new ConfigurationBuilder().AddInMemoryCollection(values).Build(), new Hashtable());

		Assert.Equal(expectedLevel, sut.LogLevel);
		Assert.Contains(expectedLine, Capture(sut.LogConfigSources));
	}

	[Fact]
	public void LogConfigSources_LoggingSectionFallback_DoesNotOverrideEnvironmentOrElasticSection()
	{
		var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
		{
			{ "Logging:LogLevel:Elastic.OpenTelemetry", "Trace" },
			{ "Elastic:OpenTelemetry:LogLevel", "Error" }
		}).Build();

		var fromSection = new CompositeElasticOpenTelemetryOptions(config, new Hashtable());
		var fromEnvironment = new CompositeElasticOpenTelemetryOptions(config, new Hashtable { { OTEL_LOG_LEVEL, "critical" } });

		Assert.Contains("Information|Configured value for LogLevel: 'Error' from [IConfiguration]", Capture(fromSection.LogConfigSources));
		Assert.Contains("Information|Configured value for LogLevel: 'Critical' from [Environment]", Capture(fromEnvironment.LogConfigSources));
	}

	[Fact]
	public void LogConfigSources_MixedSources_AndCentralConfig()
	{
		var environment = new Hashtable
		{
			{ OTEL_LOG_LEVEL, "info" },
			{ ELASTIC_OTEL_SKIP_OTLP_EXPORTER, "true" },
			{ ELASTIC_OTEL_OPAMP_ENDPOINT, "http://env:4320" },
			{ OTEL_DOTNET_AUTO_INSTRUMENTATION_ENABLED, "false" }
		};

		var options = new ElasticOpenTelemetryOptions
		{
			// An empty directory is ignored; an empty endpoint is not.
			LogDirectory = "",
			SkipInstrumentationAssemblyScanning = true,
			OpAmpClientOptions = new OpAmpClientOptions { Endpoint = "", Headers = "Authorization=Bearer SECRET5,SECRET6" }
		};

		var sut = new CompositeElasticOpenTelemetryOptions(FullConfiguration(), options, environment)
		{
			ResourceAttributes = "from=property"
		};

		sut.SetLogLevelFromCentralConfig("trace", NullLogger.Instance);

		AssertLines(sut.LogConfigSources,
			"Information|Configured value for LogTargets: 'StdOut' from [IConfiguration]",
			"Information|Configured value for LogDirectory: 'C:\\cfg' from [IConfiguration]",
			"Information|Configured value for LogLevel: 'Trace' from [CentralConfig]",
			"Information|Configured value for Signals: 'None' from [Environment]",
			"Debug|Configured value for Tracing: 'All' from [Default]",
			"Debug|Configured value for Metrics: 'All' from [Default]",
			"Debug|Configured value for Logging: 'All' from [Default]",
			"Information|Configured value for SkipOtlpExporter: 'True' from [Environment]",
			"Information|Configured value for SkipInstrumentationAssemblyScanning: 'True' from [Options]",
			"Information|Configured value for OpAmpEndpoint: '' from [Options]",
			"Information|Configured value for OpAmpHeaders: 'Authorization=<redacted>,<redacted>' from [Options]",
			"Information|Configured value for ResourceAttributes: 'from=property' from [Property]",
			"Information|Configured value for ServiceName: 'cfg-explicit' from [IConfiguration]",
			"Debug|Configured value for HttpServer:CaptureRequestHeaders: '<null>' from [Default]",
			"Debug|Configured value for HttpServer:CaptureResponseHeaders: '<null>' from [Default]",
			"Debug|Configured value for CaptureBody:Enabled: 'False' from [Default]",
			"Debug|Configured value for CaptureBody:Scopes: '[http.server.request]' from [Default]",
			"Debug|Configured value for CaptureBody:MaxSize: '1024' from [Default]",
			"Debug|Configured value for CaptureBody:HttpMediaTypes: '[text/*, */json, *+json, */xml, *+xml, */yaml, *+yaml]' from [Default]");
	}

	[Fact]
	public void LogApplicationConfigurationValues_EmitsOneRedactedLinePerConfiguredKey()
	{
		var sut = new CompositeElasticOpenTelemetryOptions(FullConfiguration(), new Hashtable());

		var lines = Capture(sut.LogApplicationConfigurationValues);

		string[] expected =
		[
			"Information|IConfiguration [MemoryConfigurationProvider] 'LogDirectory' = 'C:\\cfg'",
			"Information|IConfiguration [MemoryConfigurationProvider] 'LogLevel' = 'Error'",
			"Information|IConfiguration [MemoryConfigurationProvider] 'LogTargets' = 'stdout'",
			"Information|IConfiguration [MemoryConfigurationProvider] 'OTEL_EXPORTER_OTLP_HEADERS' = '<redacted>'",
			"Information|IConfiguration [MemoryConfigurationProvider] 'OTEL_RESOURCE_ATTRIBUTES' = 'service.name=cfg-svc'",
			"Information|IConfiguration [MemoryConfigurationProvider] 'OTEL_SERVICE_NAME' = 'cfg-explicit'",
			"Information|IConfiguration [MemoryConfigurationProvider] 'OpAmpEndpoint' = 'http://cfg:4320'",
			"Information|IConfiguration [MemoryConfigurationProvider] 'OpAmpHeaders' = 'Authorization=<redacted>'",
			"Information|IConfiguration [MemoryConfigurationProvider] 'SkipInstrumentationAssemblyScanning' = 'true'",
			"Information|IConfiguration [MemoryConfigurationProvider] 'SkipOtlpExporter' = 'true'"
		];

		Assert.Equal(expected, lines.Order(StringComparer.Ordinal).ToArray());
	}

	/// <summary>
	/// Application configuration keys follow the same declaration order as the configuration summary.
	/// </summary>
	[Fact]
	public void LogApplicationConfigurationValues_OrderOfElasticSectionKeys()
	{
		var sut = new CompositeElasticOpenTelemetryOptions(FullConfiguration(), new Hashtable());

		var keys = Capture(sut.LogApplicationConfigurationValues)
			.Select(l => l.Split('\'')[1])
			.Where(k => !k.StartsWith("OTEL_", StringComparison.Ordinal));

		string[] expected = ["LogTargets", "LogDirectory", "LogLevel", "SkipOtlpExporter", "SkipInstrumentationAssemblyScanning", "OpAmpEndpoint", "OpAmpHeaders"];

		Assert.Equal(expected, keys.ToArray());
	}

	private static IConfiguration FullConfiguration() =>
		new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
		{
			{ "Elastic:OpenTelemetry:LogTargets", "stdout" },
			{ "Elastic:OpenTelemetry:LogDirectory", "C:\\cfg" },
			{ "Elastic:OpenTelemetry:LogLevel", "Error" },
			{ "Elastic:OpenTelemetry:SkipOtlpExporter", "true" },
			{ "Elastic:OpenTelemetry:SkipInstrumentationAssemblyScanning", "true" },
			{ "Elastic:OpenTelemetry:OpAmpEndpoint", "http://cfg:4320" },
			{ "Elastic:OpenTelemetry:OpAmpHeaders", "Authorization=ApiKey SECRET3" },
			{ "OTEL_RESOURCE_ATTRIBUTES", "service.name=cfg-svc" },
			{ "OTEL_SERVICE_NAME", "cfg-explicit" },
			{ "OTEL_EXPORTER_OTLP_HEADERS", "Authorization=ApiKey SECRET4" },
			{ "Logging:LogLevel:Default", "Information" }
		}).Build();

	private static void AssertLines(Action<ILogger> act, params string[] expected) =>
		Assert.Equal(expected, Capture(act));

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
