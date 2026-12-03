// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Configuration.Instrumentations;
using Elastic.OpenTelemetry.Configuration.Parsers;
using Elastic.OpenTelemetry.Instrumentation.Http;
using Microsoft.Extensions.Logging;
using static Elastic.OpenTelemetry.Configuration.EnvironmentVariables;
using static Elastic.OpenTelemetry.Configuration.Parsers.SharedParsers;

namespace Elastic.OpenTelemetry.Configuration;

/// <summary>
/// Configuration setting definitions, in binding and diagnostic output order.
/// </summary>
/// <remarks>
/// Each setting also needs a typed options property and a conformance test row.
/// Derived defaults require explicit resolved-value equality and hashing.
/// </remarks>
internal static class ConfigSettings
{
	/// <summary>
	/// The <see cref="Microsoft.Extensions.Configuration.IConfiguration"/> section settings are bound from.
	/// </summary>
	internal const string ElasticSection = "Elastic:OpenTelemetry";

	// Static field initialisers run in textual order, so this must stay above the declarations.
	private static readonly List<ConfigSetting> Declared = [];

	/// <inheritdoc cref="ElasticOpenTelemetryOptions.LogTargets"/>
	internal static readonly ConfigSetting<LogTargets?> LogTargets = Declare(new ConfigSetting<LogTargets?>(nameof(LogTargets), null)
	{
		EnvironmentVariable = ELASTIC_OTEL_LOG_TARGETS,
		InElasticSection = true,
		Parse = LogTargetsParser,
		FromOptions = static options => options.LogTargets,
		// When not configured: None unless global logging is enabled, then StdOut in a container, otherwise File.
		DerivedDefault = true
	});

	/// <inheritdoc cref="ElasticOpenTelemetryOptions.LogDirectory"/>
	internal static readonly ConfigSetting<string?> LogDirectory = Declare(new ConfigSetting<string?>(nameof(LogDirectory), null)
	{
		EnvironmentVariable = OTEL_DOTNET_AUTO_LOG_DIRECTORY,
		InElasticSection = true,
		Parse = StringParser,
		FromOptions = static options => StringParser(options.LogDirectory),
		// When not configured: a platform-specific directory. Whether it was configured also feeds GlobalLogEnabled.
		DerivedDefault = true
	});

	/// <inheritdoc cref="ElasticOpenTelemetryOptions.LogLevel"/>
	/// <remarks>
	/// Also accepts the application's <c>Logging:LogLevel</c> fallback and central configuration.
	/// </remarks>
	internal static readonly ConfigSetting<LogLevel?> LogLevel = Declare(new ConfigSetting<LogLevel?>(nameof(LogLevel), Microsoft.Extensions.Logging.LogLevel.Warning)
	{
		EnvironmentVariable = OTEL_LOG_LEVEL,
		InElasticSection = true,
		Parse = LogLevelParser,
		FromOptions = static options => options.LogLevel
	});

	// Signals, Tracing, Metrics and Logging have no environment variable of their own. They are derived from
	// OTEL_DOTNET_AUTO_INSTRUMENTATION_ENABLED, OTEL_DOTNET_AUTO_{SIGNAL}_INSTRUMENTATION_ENABLED and
	// OTEL_DOTNET_AUTO_{SIGNAL}_{NAME}_INSTRUMENTATION_ENABLED by EnvironmentParser.ParseInstrumentationVariables.

	/// <inheritdoc cref="CompositeElasticOpenTelemetryOptions.Signals"/>
	internal static readonly ConfigSetting<Signals?> Signals = Declare(new ConfigSetting<Signals?>(nameof(Signals), Configuration.Signals.All));

	/// <inheritdoc cref="CompositeElasticOpenTelemetryOptions.Tracing"/>
	internal static readonly ConfigSetting<TraceInstrumentations> Tracing = Declare(new ConfigSetting<TraceInstrumentations>(nameof(Tracing), TraceInstrumentations.All)
	{
		Comparer = HashSet<TraceInstrumentation>.CreateSetComparer()
	});

	/// <inheritdoc cref="CompositeElasticOpenTelemetryOptions.Metrics"/>
	internal static readonly ConfigSetting<MetricInstrumentations> Metrics = Declare(new ConfigSetting<MetricInstrumentations>(nameof(Metrics), MetricInstrumentations.All)
	{
		Comparer = HashSet<MetricInstrumentation>.CreateSetComparer()
	});

	/// <inheritdoc cref="CompositeElasticOpenTelemetryOptions.Logging"/>
	internal static readonly ConfigSetting<LogInstrumentations> Logging = Declare(new ConfigSetting<LogInstrumentations>(nameof(Logging), LogInstrumentations.All)
	{
		Comparer = HashSet<LogInstrumentation>.CreateSetComparer()
	});

	/// <inheritdoc cref="ElasticOpenTelemetryOptions.SkipOtlpExporter"/>
	internal static readonly ConfigSetting<bool?> SkipOtlpExporter = Declare(new ConfigSetting<bool?>(nameof(SkipOtlpExporter), false)
	{
		EnvironmentVariable = ELASTIC_OTEL_SKIP_OTLP_EXPORTER,
		InElasticSection = true,
		Parse = BoolParser,
		FromOptions = static options => options.SkipOtlpExporter
	});

	/// <inheritdoc cref="ElasticOpenTelemetryOptions.SkipInstrumentationAssemblyScanning"/>
	internal static readonly ConfigSetting<bool?> SkipInstrumentationAssemblyScanning = Declare(new ConfigSetting<bool?>(nameof(SkipInstrumentationAssemblyScanning), false)
	{
		EnvironmentVariable = ELASTIC_OTEL_SKIP_ASSEMBLY_SCANNING,
		InElasticSection = true,
		Parse = BoolParser,
		FromOptions = static options => options.SkipInstrumentationAssemblyScanning
	});

	/// <inheritdoc cref="OpAmpClientOptions.Endpoint"/>
	internal static readonly ConfigSetting<string?> OpAmpEndpoint = Declare(new ConfigSetting<string?>(nameof(OpAmpEndpoint), null)
	{
		EnvironmentVariable = ELASTIC_OTEL_OPAMP_ENDPOINT,
		InElasticSection = true,
		Parse = StringParser,
		FromOptions = static options => options.OpAmpClientOptions.Endpoint
	});

	/// <inheritdoc cref="OpAmpClientOptions.Headers"/>
	internal static readonly ConfigSetting<string?> OpAmpHeaders = Declare(new ConfigSetting<string?>(nameof(OpAmpHeaders), null)
	{
		EnvironmentVariable = ELASTIC_OTEL_OPAMP_HEADERS,
		InElasticSection = true,
		Parse = StringParser,
		FromOptions = static options => options.OpAmpClientOptions.Headers,
		Redact = RedactHeaderValues
	});

	/// <summary>
	/// The OpenTelemetry resource attributes, used to resolve the service identity for OpAMP.
	/// </summary>
	internal static readonly ConfigSetting<string?> ResourceAttributes = Declare(new ConfigSetting<string?>(nameof(ResourceAttributes), null)
	{
		EnvironmentVariable = OTEL_RESOURCE_ATTRIBUTES,
		// Read from the root of IConfiguration, where the OpenTelemetry SDK reads it, not from the Elastic section.
		RootConfigurationKey = OTEL_RESOURCE_ATTRIBUTES,
		Parse = StringParser
	});

	/// <summary>
	/// The explicitly configured OpenTelemetry service name, used as the service identity for OpAMP.
	/// </summary>
	internal static readonly ConfigSetting<string?> ServiceName = Declare(new ConfigSetting<string?>(nameof(ServiceName), null)
	{
		EnvironmentVariable = OTEL_SERVICE_NAME,
		// Read from the root of IConfiguration, where the OpenTelemetry SDK reads it, not from the Elastic section.
		RootConfigurationKey = OTEL_SERVICE_NAME,
		Parse = StringParser
	});

	/// <summary>
	/// The names of the request headers to capture on HTTP server spans, normalised; <see langword="null"/> when no source set them.
	/// </summary>
	internal static readonly ConfigSetting<string[]?> HttpServerCaptureRequestHeaders = Declare(new ConfigSetting<string[]?>(CompositeElasticOpenTelemetryOptions.HttpServerCaptureRequestHeadersKey, null)
	{
		EnvironmentVariable = ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS,
		InElasticSection = true,
		ParseWithDiagnostics = static (text, source, diagnostics) =>
			HeaderNameListParser(text, CompositeElasticOpenTelemetryOptions.HttpServerCaptureRequestHeadersKey, source, diagnostics),
		ReadConfiguration = ConfigurationParser.ReadHeaderNameList,
		FromOptionsWithDiagnostics = static (options, diagnostics) => options.HttpServer?.CaptureRequestHeaders is { } names
			? HeaderNameNormalizer.Normalize(names, CompositeElasticOpenTelemetryOptions.HttpServerCaptureRequestHeadersKey, ConfigSource.Options, diagnostics)
			: null,
		Comparer = HeaderNameListComparer.Instance,
		Format = FormatHeaderNames
	});

	/// <summary>
	/// The names of the response headers to capture on HTTP server spans, normalised; <see langword="null"/> when no source set them.
	/// </summary>
	internal static readonly ConfigSetting<string[]?> HttpServerCaptureResponseHeaders = Declare(new ConfigSetting<string[]?>(CompositeElasticOpenTelemetryOptions.HttpServerCaptureResponseHeadersKey, null)
	{
		EnvironmentVariable = ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_RESPONSE_HEADERS,
		InElasticSection = true,
		ParseWithDiagnostics = static (text, source, diagnostics) =>
			HeaderNameListParser(text, CompositeElasticOpenTelemetryOptions.HttpServerCaptureResponseHeadersKey, source, diagnostics),
		ReadConfiguration = ConfigurationParser.ReadHeaderNameList,
		FromOptionsWithDiagnostics = static (options, diagnostics) => options.HttpServer?.CaptureResponseHeaders is { } names
			? HeaderNameNormalizer.Normalize(names, CompositeElasticOpenTelemetryOptions.HttpServerCaptureResponseHeadersKey, ConfigSource.Options, diagnostics)
			: null,
		Comparer = HeaderNameListComparer.Instance,
		Format = FormatHeaderNames
	});

	/// <summary>
	/// Every declared setting, in declaration order.
	/// </summary>
	internal static IReadOnlyList<ConfigSetting> All => Declared;

	/// <summary>
	/// Creates one cell per declared setting, indexed by <see cref="ConfigSetting.Ordinal"/>.
	/// </summary>
	internal static ConfigCell[] CreateCells()
	{
		var cells = new ConfigCell[Declared.Count];

		for (var i = 0; i < cells.Length; i++)
			cells[i] = Declared[i].CreateCell();

		return cells;
	}

	// ConfigCell.ToString would format the array as "System.String[]".
	private static string FormatHeaderNames(string[]? names) => names is null ? "<null>" : $"[{HttpServerCaptureSettings.FormatNames(names)}]";

	private sealed class HeaderNameListComparer : IEqualityComparer<string[]?>
	{
		internal static readonly HeaderNameListComparer Instance = new();

		public bool Equals(string[]? x, string[]? y) => HeaderNameNormalizer.ListEquals(x, y);

		public int GetHashCode(string[]? obj) => HeaderNameNormalizer.ListHashCode(obj);
	}

	private static ConfigSetting<T> Declare<T>(ConfigSetting<T> setting)
	{
		setting.Ordinal = Declared.Count;
		Declared.Add(setting);
		return setting;
	}

	/// <summary>
	/// Replaces the value of every header within a comma-separated <c>key=value</c> header list with
	/// <c>&lt;redacted&gt;</c> so that credentials are never written to diagnostic logs. Header names are
	/// kept (trimmed, as they are when sent) so the logs still show which headers are configured. A segment
	/// without <c>=</c> is redacted entirely, as it may be the tail of a value that itself contains a comma.
	/// </summary>
	private static string RedactHeaderValues(string value)
	{
		if (string.IsNullOrEmpty(value))
			return value;

		var headers = value.Split(',', StringSplitOptions.RemoveEmptyEntries);

		for (var i = 0; i < headers.Length; i++)
		{
			var parts = headers[i].Split(['='], 2);
			headers[i] = parts.Length == 2 ? $"{parts[0].Trim()}=<redacted>" : "<redacted>";
		}

		return string.Join(',', headers);
	}
}
