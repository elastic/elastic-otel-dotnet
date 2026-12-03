// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Collections;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Elastic.OpenTelemetry.Configuration.Instrumentations;
using Elastic.OpenTelemetry.Configuration.Parsers;
using Elastic.OpenTelemetry.Core;
using Elastic.OpenTelemetry.Diagnostics;
using Elastic.OpenTelemetry.Instrumentation.Http;
using Elastic.OpenTelemetry.SemanticConventions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using static System.Environment;
using static System.Runtime.InteropServices.RuntimeInformation;
using static Elastic.OpenTelemetry.Configuration.EnvironmentVariables;
using static Elastic.OpenTelemetry.Configuration.Parsers.SharedParsers;

namespace Elastic.OpenTelemetry.Configuration;

/// <summary>
/// Defines advanced options which can be used to finely-tune the behaviour of the Elastic
/// distribution of OpenTelemetry.
/// </summary>
/// <remarks>
/// Options are bound from the following sources:
/// <list type="bullet">
/// <item><description>Environment variables</description></item>
/// <item><description>An <see cref="IConfiguration"/> instance</description></item>
/// <item><description>Central configuration (OpAMP) — when present, takes precedence over all other sources</description></item>
/// </list>
/// Central configuration always wins when applied. Otherwise, options initialised via property initialisers take precedence over bound values,
/// and environment variables take precedence over <see cref="IConfiguration"/> values.
/// </remarks>
internal sealed class CompositeElasticOpenTelemetryOptions
{
	// These are the options that users can set via IConfiguration
	private static readonly string[] ElasticOpenTelemetryConfigKeys =
	[
		nameof(LogDirectory),
		nameof(LogLevel),
		nameof(LogTargets),
		nameof(SkipOtlpExporter),
		nameof(SkipInstrumentationAssemblyScanning),
		nameof(OpAmpEndpoint),
		nameof(OpAmpHeaders),
		HttpServerCaptureRequestHeadersKey,
		HttpServerCaptureResponseHeadersKey
	];

	internal const string HttpServerCaptureRequestHeadersKey = "HttpServer:CaptureRequestHeaders";
	internal const string HttpServerCaptureResponseHeadersKey = "HttpServer:CaptureResponseHeaders";

	internal static CompositeElasticOpenTelemetryOptions DefaultOptions = new();

	internal Guid InstanceId { get; } = Guid.NewGuid();

	private readonly ConfigCell<string?> _logDirectory = new(nameof(LogDirectory), null);
	private readonly ConfigCell<LogTargets?> _logTargets = new(nameof(LogTargets), null);
	private readonly ConfigCell<LogLevel?> _logLevel = new(nameof(LogLevel), LogLevel.Warning);
	private readonly ConfigCell<bool?> _skipOtlpExporter = new(nameof(SkipOtlpExporter), false);
	private readonly ConfigCell<bool?> _skipInstrumentationAssemblyScanning = new(nameof(SkipInstrumentationAssemblyScanning), false);
	private readonly ConfigCell<bool?> _runningInContainer = new(nameof(_runningInContainer), false);
	private readonly ConfigCell<string?> _opAmpEndpoint = new(nameof(OpAmpEndpoint), null);
	private readonly ConfigCell<string?> _opAmpHeaders = new(nameof(OpAmpHeaders), null, RedactHeaderValues);
	private readonly ConfigCell<Signals?> _signals = new(nameof(Signals), Signals.All);
	private readonly ConfigCell<TraceInstrumentations> _tracing = new(nameof(Tracing), TraceInstrumentations.All);
	private readonly ConfigCell<MetricInstrumentations> _metrics = new(nameof(Metrics), MetricInstrumentations.All);
	private readonly ConfigCell<LogInstrumentations> _logging = new(nameof(Logging), LogInstrumentations.All);
	private readonly ConfigCell<string?> _resourceAttributes = new(nameof(ResourceAttributes), null);
	private readonly ConfigCell<string?> _serviceName = new(nameof(ServiceName), null);
	private readonly ConfigCell<string[]?> _httpServerCaptureRequestHeaders = new(HttpServerCaptureRequestHeadersKey, null);
	private readonly ConfigCell<string[]?> _httpServerCaptureResponseHeaders = new(HttpServerCaptureResponseHeadersKey, null);

	// Parser diagnostics are collected during construction, before any logger is active, and emitted once by
	// EmitDeferredParsingDiagnostics after bootstrap has resolved the components logger.
	private readonly List<ConfigParsingDiagnostic> _deferredParsingDiagnostics = [];
	private int _deferredParsingDiagnosticsEmitted;

	private readonly IDictionary _environmentVariables;
	private readonly IConfiguration? _configuration;

	private bool? _isOpAmpEnabled;
	private bool _identityResolved;
	private string? _resolvedServiceName;

	/// <summary>
	/// Creates a new instance of <see cref="CompositeElasticOpenTelemetryOptions"/> with properties
	/// bound from environment variables.
	/// </summary>
	internal CompositeElasticOpenTelemetryOptions() : this((IDictionary?)null)
	{
		if (BootstrapLogger.IsEnabled)
			BootstrapLogger.LogWithStackTrace($"{nameof(CompositeElasticOpenTelemetryOptions)}: Instance '{InstanceId}' created via parameterless ctor.");
	}

	/// <summary>
	/// Creates a new instance of <see cref="CompositeElasticOpenTelemetryOptions"/> with properties
	/// bound from environment variables.
	/// </summary>
	/// <remarks>
	/// This is intended for use only during unit testing.
	/// </remarks>
	internal CompositeElasticOpenTelemetryOptions(IDictionary? environmentVariables)
	{
		if (BootstrapLogger.IsEnabled)
		{
			BootstrapLogger.LogWithStackTrace($"{nameof(CompositeElasticOpenTelemetryOptions)}: Instance '{InstanceId}' created via ctor `(IDictionary? environmentVariables)`.");

			if (environmentVariables is null)
			{
				BootstrapLogger.Log($"CompositeElasticOpenTelemetryOptions(IDictionary): Param `environmentVariables` was `null`.");
			}
		}

		LogDirectoryDefault = GetDefaultLogDirectory();
		_environmentVariables = environmentVariables ?? GetEnvironmentVariables();

		if (BootstrapLogger.IsEnabled)
			BootstrapLogger.Log($"CompositeElasticOpenTelemetryOptions(IDictionary): Read {_environmentVariables.Count} environment variables");

		SetFromEnvironment(DOTNET_RUNNING_IN_CONTAINER, _runningInContainer, BoolParser);
		SetFromEnvironment(OTEL_DOTNET_AUTO_LOG_DIRECTORY, _logDirectory, StringParser);
		SetFromEnvironment(OTEL_LOG_LEVEL, _logLevel, LogLevelParser);
		SetFromEnvironment(ELASTIC_OTEL_LOG_TARGETS, _logTargets, LogTargetsParser);
		SetFromEnvironment(ELASTIC_OTEL_SKIP_OTLP_EXPORTER, _skipOtlpExporter, BoolParser);
		SetFromEnvironment(ELASTIC_OTEL_SKIP_ASSEMBLY_SCANNING, _skipInstrumentationAssemblyScanning, BoolParser);
		SetFromEnvironment(ELASTIC_OTEL_OPAMP_ENDPOINT, _opAmpEndpoint, StringParser);
		SetFromEnvironment(ELASTIC_OTEL_OPAMP_HEADERS, _opAmpHeaders, StringParser);
		SetFromEnvironment(OTEL_RESOURCE_ATTRIBUTES, _resourceAttributes, StringParser);
		SetFromEnvironment(OTEL_SERVICE_NAME, _serviceName, StringParser);
		SetFromEnvironment(ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS, _httpServerCaptureRequestHeaders,
			s => HeaderNameListParser(s, HttpServerCaptureRequestHeadersKey, ConfigSource.Environment, _deferredParsingDiagnostics));
		SetFromEnvironment(ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_RESPONSE_HEADERS, _httpServerCaptureResponseHeaders,
			s => HeaderNameListParser(s, HttpServerCaptureResponseHeadersKey, ConfigSource.Environment, _deferredParsingDiagnostics));

		var parser = new EnvironmentParser(_environmentVariables);
		parser.ParseInstrumentationVariables(_signals, _tracing, _metrics, _logging);

		if (BootstrapLogger.IsEnabled)
			BootstrapLogger.Log($"{nameof(CompositeElasticOpenTelemetryOptions)}: Configuration binding from environment variables completed.");
	}

	internal CompositeElasticOpenTelemetryOptions(IConfiguration? configuration, IDictionary? environmentVariables = null)
		: this(environmentVariables)
	{
		if (BootstrapLogger.IsEnabled)
			BootstrapLogger.LogWithStackTrace($"{nameof(CompositeElasticOpenTelemetryOptions)}: Instance '{InstanceId}' created via ctor `(IConfiguration? configuration, IDictionary? environmentVariables)`.");

		if (configuration is null)
		{
			BootstrapLogger.Log($"CompositeElasticOpenTelemetryOptions: Param `configuration` was `null`.");
			return;
		}

		AssignFromIConfiguration(configuration);

		// We store this so we can log any application configuration values later, if needed.
		_configuration = configuration;
	}

	internal CompositeElasticOpenTelemetryOptions(IConfiguration configuration, ElasticOpenTelemetryOptions options)
		: this(configuration, options, null) { }

	internal CompositeElasticOpenTelemetryOptions(IConfiguration configuration, ElasticOpenTelemetryOptions options, IDictionary? environmentVariables)
		: this(environmentVariables)
	{
		if (BootstrapLogger.IsEnabled)
		{
			BootstrapLogger.LogWithStackTrace($"{nameof(CompositeElasticOpenTelemetryOptions)}: Instance '{InstanceId}'." +
				$"{NewLine}    Invoked with `{nameof(ElasticOpenTelemetryOptions)}` instance '{options.InstanceId}'.");
		}

		AssignFromIConfiguration(configuration);
		AssignFromElasticOpenTelemetryOptions(options);

		// We store this so we can log any application configuration values later, if needed.
		_configuration = configuration;
	}

	internal CompositeElasticOpenTelemetryOptions(ElasticOpenTelemetryOptions options)
		: this((IDictionary?)null)
	{
		if (BootstrapLogger.IsEnabled)
		{
			BootstrapLogger.LogWithStackTrace($"{nameof(CompositeElasticOpenTelemetryOptions)}: Instance '{InstanceId}' created via ctor `(ElasticOpenTelemetryOptions options)`." +
				$"{NewLine}    Invoked with `{nameof(ElasticOpenTelemetryOptions)}` instance '{options.InstanceId}' with hash '{RuntimeHelpers.GetHashCode(options)}'.");
		}

		// Having configured the base settings from env vars, we now override anything that was
		// explicitly configured in the user provided options.
		AssignFromElasticOpenTelemetryOptions(options);
	}

	/// <summary>
	/// Calculates whether global logging is enabled based on
	/// <see cref="LogTargets"/>, <see cref="LogDirectory"/> and <see cref="LogLevel"/>
	/// </summary>
	internal bool GlobalLogEnabled => IsGlobalLogEnabled(_logLevel.Value);

	private bool IsGlobalLogEnabled(LogLevel? level)
	{
		var targets = _logTargets.Value;

		// Determine if logging is initially active based on:
		// - Log level being Debug or more verbose (lower value)
		// - Log directory being explicitly configured
		// - Log targets having a value
		var isActive = level is <= LogLevel.Debug || !string.IsNullOrWhiteSpace(_logDirectory.Value) || targets.HasValue;

		// If none of the above conditions are met, return false immediately
		if (!isActive)
			return isActive;

		// If log level is explicitly set to None, disable logging
		if (level is LogLevel.None)
			isActive = false;

		// If log targets is explicitly set to None, disable logging
		else if (targets is LogTargets.None)
			isActive = false;

		// Return the final determination of whether global logging should be enabled
		return isActive;
	}

	/// <summary>
	/// The default log directory if file logging was enabled but non was specified
	/// <para>Defaults to: </para>
	/// <para> - %USERPROFILE%\AppData\Roaming\elastic\elastic-otel-dotnet (on Windows)</para>
	/// <para> - /var/log/elastic/elastic-otel-dotnet (on Linux)</para>
	/// <para> - ~/Library/Application Support/elastic/elastic-otel-dotnet (on OSX)</para>
	/// </summary>
	internal string LogDirectoryDefault { get; }

	/// <inheritdoc cref="ElasticOpenTelemetryOptions.LogDirectory"/>
	internal string LogDirectory
	{
		get => _logDirectory.Value ?? LogDirectoryDefault;
		init => _logDirectory.AssignFromProperty(value);
	}

	/// <inheritdoc cref="ElasticOpenTelemetryOptions.LogLevel"/>
	internal LogLevel LogLevel
	{
		get => _logLevel.Value ?? LogLevel.Warning;
		init => _logLevel.AssignFromProperty(value);
	}

	/// <inheritdoc cref="ElasticOpenTelemetryOptions.LogTargets"/>
	internal LogTargets LogTargets
	{
		get => ResolveLogTargets(_logLevel.Value);
		init => _logTargets.AssignFromProperty(value);
	}

	private LogTargets ResolveLogTargets(LogLevel? level) =>
		_logTargets.Value ?? (IsGlobalLogEnabled(level)
			? _runningInContainer.Value.HasValue && _runningInContainer.Value.Value ? LogTargets.StdOut : LogTargets.File
			: LogTargets.None);

	/// <inheritdoc cref="ElasticOpenTelemetryOptions.SkipOtlpExporter"/>
	internal bool SkipOtlpExporter
	{
		get => _skipOtlpExporter.Value ?? false;
		init => _skipOtlpExporter.AssignFromProperty(value);
	}

	/// <inheritdoc cref="ElasticOpenTelemetryOptions.SkipInstrumentationAssemblyScanning"/>
	internal bool SkipInstrumentationAssemblyScanning
	{
		get => _skipInstrumentationAssemblyScanning.Value ?? false;
		init => _skipInstrumentationAssemblyScanning.AssignFromProperty(value);
	}

	internal ILogger? AdditionalLogger { get; set; }

	/// <summary>
	/// Control which signals will be automatically enabled by the Elastic Distribution of OpenTelemetry .NET.
	/// <para>
	/// This configuration respects the open telemetry environment configuration out of the box:
	///	<list type="bullet">
	/// <item><see cref="OTEL_DOTNET_AUTO_TRACES_INSTRUMENTATION_ENABLED"/></item>
	/// <item><see cref="OTEL_DOTNET_AUTO_LOGS_INSTRUMENTATION_ENABLED"/></item>
	/// <item><see cref="OTEL_DOTNET_AUTO_METRICS_INSTRUMENTATION_ENABLED"/></item>
	/// </list>
	/// </para>
	/// <para>Setting this propery in code or configuration will take precedence over environment variables.</para>
	/// </summary>
	internal Signals Signals
	{
		get => _signals.Value ?? Signals.All;
		init => _signals.AssignFromProperty(value);
	}

	/// <summary>
	/// Enabled trace instrumentations.
	/// </summary>
	internal TraceInstrumentations Tracing
	{
		get => _tracing.Value ?? TraceInstrumentations.All;
		init => _tracing.AssignFromProperty(value);
	}

	/// <summary>
	/// Enabled trace instrumentations.
	/// </summary>
	internal MetricInstrumentations Metrics
	{
		get => _metrics.Value ?? MetricInstrumentations.All;
		init => _metrics.AssignFromProperty(value);
	}

	/// <summary>
	/// Enabled trace instrumentations.
	/// </summary>
	internal LogInstrumentations Logging
	{
		get => _logging.Value ?? LogInstrumentations.All;
		init => _logging.AssignFromProperty(value);
	}

	/// <inheritdoc cref="OpAmpClientOptions.Endpoint"/>
	internal string? OpAmpEndpoint
	{
		get => _opAmpEndpoint.Value ?? null;
		init => _opAmpEndpoint.AssignFromProperty(value);
	}

	/// <inheritdoc cref="OpAmpClientOptions.Headers"/>
	internal string? OpAmpHeaders
	{
		get => _opAmpHeaders.Value ?? null;
		init => _opAmpHeaders.AssignFromProperty(value);
	}

	internal string? ServiceVersion { get; private set; }

	/// <summary>
	/// The effective normalised request header names to capture; <c>null</c> when no source set the value.
	/// </summary>
	internal string[]? HttpServerCaptureRequestHeaders => _httpServerCaptureRequestHeaders.Value;

	/// <summary>
	/// The effective normalised response header names to capture; <c>null</c> when no source set the value.
	/// </summary>
	internal string[]? HttpServerCaptureResponseHeaders => _httpServerCaptureResponseHeaders.Value;

	/// <summary>
	/// Diagnostics recorded while parsing this instance's sources.
	/// </summary>
	internal IReadOnlyList<ConfigParsingDiagnostic> DeferredParsingDiagnostics => _deferredParsingDiagnostics;

	/// <summary>
	/// Emits the diagnostics recorded while parsing this instance's sources. Only the first call logs; later calls,
	/// including from a bootstrap that reuses existing components, do nothing.
	/// </summary>
	internal void EmitDeferredParsingDiagnostics(ILogger logger)
	{
		if (Interlocked.Exchange(ref _deferredParsingDiagnosticsEmitted, 1) != 0)
			return;

		foreach (var diagnostic in _deferredParsingDiagnostics)
			diagnostic.Emit(logger);
	}

	/// <summary>
	/// The configured service name or, once <see cref="ResolveOpAmpServiceIdentity"/> has run,
	/// the name resolved from <see cref="ResourceAttributes"/>.
	/// </summary>
	internal string? ServiceName => _serviceName.Value ?? _resolvedServiceName;

	internal string? ResourceAttributes
	{
		get => _resourceAttributes.Value ?? null;
		init => _resourceAttributes.AssignFromProperty(value);
	}

	/// <summary>
	/// Resolves the OpAMP service identity from resource attributes.
	/// Must be called before <see cref="IsOpAmpEnabled"/> to ensure
	/// <see cref="ServiceName"/> and <see cref="ServiceVersion"/> are populated.
	/// </summary>
	internal void ResolveOpAmpServiceIdentity(ILogger? logger = null)
	{
		logger ??= NullLogger.Instance;

		if (!string.IsNullOrEmpty(ResourceAttributes))
		{
			if (string.IsNullOrEmpty(ServiceName))
			{
				logger.LogDebug("OpAMP setting service name from resource attributes");
				// Stored separately from _serviceName so that resolution does not affect equality
				// (it is derived entirely from ResourceAttributes, which is already compared).
				_resolvedServiceName = LookupResourceAttribute(ResourceAttributes!, ResourceSemanticConventions.AttributeServiceName);
			}

			if (string.IsNullOrEmpty(ServiceVersion))
				ServiceVersion = LookupResourceAttribute(ResourceAttributes!, ResourceSemanticConventions.AttributeServiceVersion);
		}

		_identityResolved = true;
	}

	internal bool IdentityResolved => _identityResolved;

	internal bool IsOpAmpEnabled(ILogger? logger = null)
	{
		logger ??= NullLogger.Instance;

		// Only true is cached. A false result is re-evaluated on each call because
		// ServiceName may not yet be resolved (e.g. CompositeLogger checks before
		// ResolveOpAmpServiceIdentity has been called).
		if (_isOpAmpEnabled is true)
		{
			logger.LogDebug("OpAMP enabled cached value: {IsOpAmpEnabled}", true);
			return true;
		}

		if (string.IsNullOrEmpty(OpAmpEndpoint) || string.IsNullOrEmpty(ServiceName))
		{
			logger.LogDebug("OpAMP required configuration not present (endpoint or service name missing)");
			return false;
		}

		logger.LogDebug("OpAMP is enabled via configuration");
		_isOpAmpEnabled = true;
		return true;
	}

	internal void SetLogLevelFromCentralConfig(string logLevel, ILogger logger)
	{
		var parsedLogLevel = LogLevelParser(logLevel);

		if (parsedLogLevel is not null)
		{
			logger.LogDebug("{ClassName}.{MethodName}: Setting log level from central config to {ParsedLogLevel} (Previous level {PreviousLogLevel})",
				nameof(CompositeElasticOpenTelemetryOptions), nameof(SetLogLevelFromCentralConfig), parsedLogLevel.Value, _logLevel.Value);
			_logLevel.AssignFromCentralConfig(parsedLogLevel.Value);
			return;
		}

		logger.LogWarning("{ClassName}.{MethodName}:Unable to parse log level '{ReceivedLogLevel}' from central config. Keeping existing log level of {ExistingLogLevel}",
			nameof(CompositeElasticOpenTelemetryOptions), nameof(SetLogLevelFromCentralConfig), logLevel, _logLevel.Value);
	}

	private static string? LookupResourceAttribute(string input, string key)
	{
		foreach (var segment in input.Split(','))
		{
			var pair = segment.Trim();
			if (pair.Length == 0)
				continue;

			var eqIndex = pair.IndexOf('=');
			if (eqIndex < 0)
				continue;

			if (pair[..eqIndex] == key)
				return pair[(eqIndex + 1)..];
		}

		return null;
	}

	// Equality and hashing deliberately use only locally configured values. State mutated during
	// bootstrap (central config log level, service name resolved from resource attributes) is
	// excluded so that an options instance built later from the same inputs still matches and
	// reuses the shared components, rather than creating a second OpAmp client and file logger.
	private LogLevel LocalLogLevel => _logLevel.LocalValue ?? LogLevel.Warning;

	private LogTargets LocalLogTargets => ResolveLogTargets(_logLevel.LocalValue);

	public override bool Equals(object? obj)
	{
		if (obj is not CompositeElasticOpenTelemetryOptions other)
			return false;

		return LogDirectory == other.LogDirectory &&
			   LocalLogLevel == other.LocalLogLevel &&
			   LocalLogTargets == other.LocalLogTargets &&
			   SkipOtlpExporter == other.SkipOtlpExporter &&
			   SkipInstrumentationAssemblyScanning == other.SkipInstrumentationAssemblyScanning &&
			   Signals == other.Signals &&
			   Tracing.SetEquals(other.Tracing) &&
			   Metrics.SetEquals(other.Metrics) &&
			   Logging.SetEquals(other.Logging) &&
			   OpAmpEndpoint == other.OpAmpEndpoint &&
			   OpAmpHeaders == other.OpAmpHeaders &&
			   _serviceName.Value == other._serviceName.Value &&
			   ResourceAttributes == other.ResourceAttributes &&
			   HeaderNameNormalizer.ListEquals(_httpServerCaptureRequestHeaders.LocalValue, other._httpServerCaptureRequestHeaders.LocalValue) &&
			   HeaderNameNormalizer.ListEquals(_httpServerCaptureResponseHeaders.LocalValue, other._httpServerCaptureResponseHeaders.LocalValue) &&
			   ReferenceEquals(AdditionalLogger, other.AdditionalLogger);
	}

	public override int GetHashCode()
	{
#if NET462 || NETSTANDARD2_0
		return LogDirectory.GetHashCode()
			^ LocalLogLevel.GetHashCode()
			^ LocalLogTargets.GetHashCode()
			^ SkipOtlpExporter.GetHashCode()
			^ SkipInstrumentationAssemblyScanning.GetHashCode()
			^ Signals.GetHashCode()
			^ Tracing.GetHashCode()
			^ Metrics.GetHashCode()
			^ Logging.GetHashCode()
			^ (OpAmpEndpoint?.GetHashCode() ?? 0)
			^ (OpAmpHeaders?.GetHashCode() ?? 0)
			^ (_serviceName.Value?.GetHashCode() ?? 0)
			^ (ResourceAttributes?.GetHashCode() ?? 0)
			^ (AdditionalLogger?.GetHashCode() ?? 0)
			^ HeaderNameNormalizer.ListHashCode(_httpServerCaptureRequestHeaders.LocalValue)
			^ (HeaderNameNormalizer.ListHashCode(_httpServerCaptureResponseHeaders.LocalValue) * 397);
#else
		var hash1 = HashCode.Combine(LogDirectory, LocalLogLevel, LocalLogTargets, SkipOtlpExporter);
		var hash2 = HashCode.Combine(Signals, Tracing, Metrics, Logging, AdditionalLogger);
		var hash3 = HashCode.Combine(SkipInstrumentationAssemblyScanning, OpAmpEndpoint, OpAmpHeaders, ResourceAttributes, _serviceName.Value);
		var hash4 = HashCode.Combine(
			HeaderNameNormalizer.ListHashCode(_httpServerCaptureRequestHeaders.LocalValue),
			HeaderNameNormalizer.ListHashCode(_httpServerCaptureResponseHeaders.LocalValue));
		return HashCode.Combine(hash1, hash2, hash3, hash4);
#endif
	}

	private void AssignFromIConfiguration(IConfiguration configuration)
	{
		var parser = new ConfigurationParser(configuration);

		parser.ParseLogDirectory(_logDirectory);
		parser.ParseLogTargets(_logTargets);
		parser.ParseLogLevel(_logLevel);
		parser.ParseSkipOtlpExporter(_skipOtlpExporter);
		parser.ParseSkipInstrumentationAssemblyScanning(_skipInstrumentationAssemblyScanning);
		parser.ParseOpAmpEndpoint(_opAmpEndpoint);
		parser.ParseResourceAttributes(_resourceAttributes);
		parser.ParseServiceName(_serviceName);
		parser.ParseOpAmpHeaders(_opAmpHeaders);
		parser.ParseHeaderNameList(_httpServerCaptureRequestHeaders, _deferredParsingDiagnostics);
		parser.ParseHeaderNameList(_httpServerCaptureResponseHeaders, _deferredParsingDiagnostics);

		if (BootstrapLogger.IsEnabled)
			BootstrapLogger.Log($"{nameof(CompositeElasticOpenTelemetryOptions)}: Configuration binding from IConfiguration completed.");
	}

	private void AssignFromElasticOpenTelemetryOptions(ElasticOpenTelemetryOptions options)
	{
		// This should not happen, but just in case
		if (options is null)
			return;

		if (options.SkipOtlpExporter.HasValue)
			_skipOtlpExporter.AssignFromOptions(options.SkipOtlpExporter.Value);

		if (!string.IsNullOrEmpty(options.LogDirectory))
			_logDirectory.AssignFromOptions(options.LogDirectory);

		if (options.LogLevel.HasValue)
			_logLevel.AssignFromOptions(options.LogLevel.Value);

		if (options.LogTargets.HasValue)
			_logTargets.AssignFromOptions(options.LogTargets.Value);

		if (options.SkipInstrumentationAssemblyScanning.HasValue)
			_skipInstrumentationAssemblyScanning.AssignFromOptions(options.SkipInstrumentationAssemblyScanning.Value);

		if (options.OpAmpClientOptions.Endpoint is not null)
			_opAmpEndpoint.AssignFromOptions(options.OpAmpClientOptions.Endpoint);

		if (options.OpAmpClientOptions.Headers is not null)
			_opAmpHeaders.AssignFromOptions(options.OpAmpClientOptions.Headers);

		if (options.HttpServer?.CaptureRequestHeaders is { } requestHeaders)
			_httpServerCaptureRequestHeaders.AssignFromOptions(
				HeaderNameNormalizer.Normalize(requestHeaders, HttpServerCaptureRequestHeadersKey, ConfigSource.Options, _deferredParsingDiagnostics));

		if (options.HttpServer?.CaptureResponseHeaders is { } responseHeaders)
			_httpServerCaptureResponseHeaders.AssignFromOptions(
				HeaderNameNormalizer.Normalize(responseHeaders, HttpServerCaptureResponseHeadersKey, ConfigSource.Options, _deferredParsingDiagnostics));

		AdditionalLogger = options.AdditionalLogger ?? options.AdditionalLoggerFactory?.CreateElasticLogger();

		if (BootstrapLogger.IsEnabled)
			BootstrapLogger.Log($"{nameof(CompositeElasticOpenTelemetryOptions)}: Configuration binding from user-provided `ElasticOpenTelemetryOptions` completed.");
	}

	private static string GetDefaultLogDirectory()
	{
		const string applicationMoniker = "elastic-otel-dotnet";

		string? directory;

		if (IsOSPlatform(OSPlatform.Windows))
			directory = Path.Combine(GetFolderPath(SpecialFolder.ApplicationData), "elastic", applicationMoniker);
		else if (IsOSPlatform(OSPlatform.OSX))
			directory = Path.Combine(GetFolderPath(SpecialFolder.LocalApplicationData), "elastic", applicationMoniker);
		else
			directory = $"/var/log/elastic/{applicationMoniker}";

		BootstrapLogger.Log($"Default log directory resolved to: {directory}");

		return directory;
	}

	private void SetFromEnvironment<T>(string key, ConfigCell<T> field, Func<string?, T?> parser)
	{
		var safeValue = GetSafeEnvironmentVariable(key);

		var value = parser(safeValue);

		if (value is null)
			return;

		field.AssignFromEnvironmentVariable(value);
	}

	private string GetSafeEnvironmentVariable(string key)
	{
		var value = _environmentVariables.Contains(key) ? _environmentVariables[key]?.ToString() : null;
		value ??= string.Empty;

		if (BootstrapLogger.IsEnabled)
			BootstrapLogger.Log($"{nameof(CompositeElasticOpenTelemetryOptions)}.{nameof(GetSafeEnvironmentVariable)}: Environment variable '{key}' = '{RedactIfSensitive(key, value)}'");

		return value;
	}

	internal void LogConfigSources(ILogger logger)
	{
		if (!logger.IsEnabled(LogLevel.Information))
			return;

		LogConfig(logger, _logTargets);
		LogConfig(logger, _logDirectory);
		LogConfig(logger, _logLevel);

		LogConfig(logger, _signals);
		LogConfig(logger, _tracing);
		LogConfig(logger, _metrics);
		LogConfig(logger, _logging);

		LogConfig(logger, _skipOtlpExporter);
		LogConfig(logger, _skipInstrumentationAssemblyScanning);

		LogConfig(logger, _opAmpEndpoint);
		LogConfig(logger, _opAmpHeaders);
		LogConfig(logger, _resourceAttributes);
		LogConfig(logger, _serviceName);

		LogHeaderListConfig(logger, _httpServerCaptureRequestHeaders);
		LogHeaderListConfig(logger, _httpServerCaptureResponseHeaders);

		static void LogHeaderListConfig(ILogger logger, ConfigCell<string[]?> cell)
		{
			// ConfigCell.ToString would format the array as "System.String[]", so format the list explicitly.
			var (value, source) = cell.Snapshot();

			var formatted = value is null
				? "<null>"
				: $"[{HttpServerCaptureSettings.FormatNames(value)}]";

			if (source == ConfigSource.Default)
			{
				if (logger.IsEnabled(LogLevel.Debug))
					logger.LogDebug("Configured value for {Configuration}", $"{cell.Key}: '{formatted}' from [{source}]");
			}
			else
			{
				if (logger.IsEnabled(LogLevel.Information))
					logger.LogInformation("Configured value for {Configuration}", $"{cell.Key}: '{formatted}' from [{source}]");
			}
		}

		static void LogConfig<T>(ILogger logger, ConfigCell<T> cell)
		{
			// Use a single snapshot so the Default check and the logged message are consistent
			var (_, source) = cell.Snapshot();

			// To reduce noise, we log as info only if not default, otherwise, log as debug
			if (source == ConfigSource.Default)
			{
				if (logger.IsEnabled(LogLevel.Debug))
					logger.LogDebug("Configured value for {Configuration}", cell);
			}
			else
			{
				if (logger.IsEnabled(LogLevel.Information))
					logger.LogInformation("Configured value for {Configuration}", cell);
			}
		}
	}

	internal void LogApplicationConfigurationValues(ILogger logger)
	{
		if (_configuration is null || !logger.IsEnabled(LogLevel.Information))
			return;

		if (_configuration is IConfigurationRoot configRoot)
		{
			if (configRoot != null)
			{
				foreach (var provider in configRoot.Providers)
				{
					var providerName = provider.ToString();

					var keys = provider.GetChildKeys([], null);

					foreach (var key in keys)
					{
						if (!key.StartsWith("OTEL_", StringComparison.Ordinal))
							continue;

						if (provider.TryGet(key, out var value) && value is not null)
						{
							value = RedactIfSensitive(key, value);
							logger.LogInformation("IConfiguration [{providerName}] '{Key}' = '{Value}'", providerName, key, value);
						}
					}

					foreach (var key in ElasticOpenTelemetryConfigKeys)
					{
						if (provider.TryGet($"Elastic:OpenTelemetry:{key}", out var value) && value is not null)
						{
							if (key == nameof(OpAmpHeaders))
								value = RedactHeaderValues(value);

							logger.LogInformation("IConfiguration [{providerName}] '{Key}' = '{Value}'", providerName, key, value);
						}
					}
				}
			}
		}
	}

	/// <summary>
	/// Replaces the value of every header within a comma-separated <c>key=value</c> header list with
	/// <c>&lt;redacted&gt;</c> so that credentials are never written to diagnostic logs. Header names are
	/// kept (trimmed, as they are when sent) so the logs still show which headers are configured. A segment
	/// without <c>=</c> is redacted entirely, as it may be the tail of a value that itself contains a comma.
	/// </summary>
	private static string? RedactHeaderValues(string? value)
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
