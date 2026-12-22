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
	internal const string HttpServerCaptureRequestHeadersKey = "HttpServer:CaptureRequestHeaders";
	internal const string HttpServerCaptureResponseHeadersKey = "HttpServer:CaptureResponseHeaders";
	internal const string CaptureBodyEnabledKey = "CaptureBody:Enabled";
	internal const string CaptureBodyScopesKey = "CaptureBody:Scopes";
	internal const string CaptureBodyMaxSizeKey = "CaptureBody:MaxSize";
	internal const string CaptureBodyHttpMediaTypesKey = "CaptureBody:HttpMediaTypes";

	internal static CompositeElasticOpenTelemetryOptions DefaultOptions = new();

	internal Guid InstanceId { get; } = Guid.NewGuid();

	private readonly ConfigCell[] _cells = ConfigSettings.CreateCells();

	private ConfigCell<T> Cell<T>(ConfigSetting<T> setting) => (ConfigCell<T>)_cells[setting.Ordinal];

	// Cache the logging cells to avoid indexed lookups on every log call.
	private readonly ConfigCell<string?> _logDirectory;
	private readonly ConfigCell<LogTargets?> _logTargets;
	private readonly ConfigCell<LogLevel?> _logLevel;

	// Parser diagnostics are collected during construction, before any logger is active, and emitted once by
	// EmitDeferredParsingDiagnostics after bootstrap has resolved the components logger.
	private readonly List<ConfigParsingDiagnostic> _deferredParsingDiagnostics = [];
	private int _deferredParsingDiagnosticsEmitted;

	// Not a setting: an input to the derived default of LogTargets (see ResolveLogTargets).
	private readonly bool _runningInContainer;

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

		_logDirectory = Cell(ConfigSettings.LogDirectory);
		_logTargets = Cell(ConfigSettings.LogTargets);
		_logLevel = Cell(ConfigSettings.LogLevel);

		LogDirectoryDefault = GetDefaultLogDirectory();
		environmentVariables ??= GetEnvironmentVariables();

		if (BootstrapLogger.IsEnabled)
			BootstrapLogger.Log($"CompositeElasticOpenTelemetryOptions(IDictionary): Read {environmentVariables.Count} environment variables");

		var parser = new EnvironmentParser(environmentVariables);

		_runningInContainer = BoolParser(parser.Read(DOTNET_RUNNING_IN_CONTAINER)) ?? false;

		parser.Bind(_cells, _deferredParsingDiagnostics);

		// Signals, Tracing, Metrics and Logging are not bound from one variable each. They are derived from
		// the OTEL_DOTNET_AUTO_[{SIGNAL}_[{NAME}_]]INSTRUMENTATION_ENABLED family of variables.
		parser.ParseInstrumentationVariables(
			Cell(ConfigSettings.Signals), Cell(ConfigSettings.Tracing), Cell(ConfigSettings.Metrics), Cell(ConfigSettings.Logging));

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
			? _runningInContainer ? LogTargets.StdOut : LogTargets.File
			: LogTargets.None);

	/// <inheritdoc cref="ElasticOpenTelemetryOptions.SkipOtlpExporter"/>
	internal bool SkipOtlpExporter
	{
		get => Cell(ConfigSettings.SkipOtlpExporter).Value ?? false;
		init => Cell(ConfigSettings.SkipOtlpExporter).AssignFromProperty(value);
	}

	/// <inheritdoc cref="ElasticOpenTelemetryOptions.SkipInstrumentationAssemblyScanning"/>
	internal bool SkipInstrumentationAssemblyScanning
	{
		get => Cell(ConfigSettings.SkipInstrumentationAssemblyScanning).Value ?? false;
		init => Cell(ConfigSettings.SkipInstrumentationAssemblyScanning).AssignFromProperty(value);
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
		get => Cell(ConfigSettings.Signals).Value ?? Signals.All;
		init => Cell(ConfigSettings.Signals).AssignFromProperty(value);
	}

	/// <summary>
	/// Enabled trace instrumentations.
	/// </summary>
	internal TraceInstrumentations Tracing
	{
		get => Cell(ConfigSettings.Tracing).Value ?? TraceInstrumentations.All;
		init => Cell(ConfigSettings.Tracing).AssignFromProperty(value);
	}

	/// <summary>
	/// Enabled trace instrumentations.
	/// </summary>
	internal MetricInstrumentations Metrics
	{
		get => Cell(ConfigSettings.Metrics).Value ?? MetricInstrumentations.All;
		init => Cell(ConfigSettings.Metrics).AssignFromProperty(value);
	}

	/// <summary>
	/// Enabled trace instrumentations.
	/// </summary>
	internal LogInstrumentations Logging
	{
		get => Cell(ConfigSettings.Logging).Value ?? LogInstrumentations.All;
		init => Cell(ConfigSettings.Logging).AssignFromProperty(value);
	}

	/// <inheritdoc cref="OpAmpClientOptions.Endpoint"/>
	internal string? OpAmpEndpoint
	{
		get => Cell(ConfigSettings.OpAmpEndpoint).Value ?? null;
		init => Cell(ConfigSettings.OpAmpEndpoint).AssignFromProperty(value);
	}

	/// <inheritdoc cref="OpAmpClientOptions.Headers"/>
	internal string? OpAmpHeaders
	{
		get => Cell(ConfigSettings.OpAmpHeaders).Value ?? null;
		init => Cell(ConfigSettings.OpAmpHeaders).AssignFromProperty(value);
	}

	/// <summary>
	/// The effective normalised request header names to capture; <c>null</c> when no source set the value.
	/// </summary>
	internal string[]? HttpServerCaptureRequestHeaders => Cell(ConfigSettings.HttpServerCaptureRequestHeaders).Value;

	/// <summary>
	/// The effective normalised response header names to capture; <c>null</c> when no source set the value.
	/// </summary>
	internal string[]? HttpServerCaptureResponseHeaders => Cell(ConfigSettings.HttpServerCaptureResponseHeaders).Value;

	/// <summary>
	/// The effective <c>capture_body</c> <c>enabled</c> value.
	/// </summary>
	internal bool CaptureBodyEnabled => Cell(ConfigSettings.CaptureBodyEnabled).Value ?? false;

	/// <summary>
	/// The effective <c>capture_body</c> scope patterns.
	/// </summary>
	internal string[] CaptureBodyScopes => Cell(ConfigSettings.CaptureBodyScopes).Value ?? RequestBodyCaptureSettings.DefaultScopes;

	/// <summary>
	/// The effective <c>capture_body</c> maximum size in bytes.
	/// </summary>
	internal int CaptureBodyMaxSize => Cell(ConfigSettings.CaptureBodyMaxSize).Value ?? RequestBodyCaptureSettings.DefaultMaxSize;

	/// <summary>
	/// The effective normalised <c>capture_body</c> media type patterns.
	/// </summary>
	internal string[] CaptureBodyHttpMediaTypes => Cell(ConfigSettings.CaptureBodyHttpMediaTypes).Value ?? RequestBodyCaptureSettings.DefaultHttpMediaTypes;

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

	internal string? ServiceVersion { get; private set; }

	/// <summary>
	/// The configured service name or, once <see cref="ResolveOpAmpServiceIdentity"/> has run,
	/// the name resolved from <see cref="ResourceAttributes"/>.
	/// </summary>
	internal string? ServiceName => Cell(ConfigSettings.ServiceName).Value ?? _resolvedServiceName;

	internal string? ResourceAttributes
	{
		get => Cell(ConfigSettings.ResourceAttributes).Value ?? null;
		init => Cell(ConfigSettings.ResourceAttributes).AssignFromProperty(value);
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
				// Stored separately from the ServiceName setting so that resolution does not affect equality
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
			if (logger.IsEnabled(LogLevel.Debug))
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
			if (logger.IsEnabled(LogLevel.Debug))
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
	private LogTargets LocalLogTargets => ResolveLogTargets(_logLevel.LocalValue);

	public override bool Equals(object? obj)
	{
		if (obj is not CompositeElasticOpenTelemetryOptions other)
			return false;

		// Every declared setting is compared on its locally configured value...
		for (var i = 0; i < _cells.Length; i++)
		{
			if (!_cells[i].Setting.DerivedDefault && !_cells[i].LocalValueEquals(other._cells[i]))
				return false;
		}

		// ...except those whose unconfigured value is derived, which are compared as resolved.
		return LogDirectory == other.LogDirectory &&
			   LocalLogTargets == other.LocalLogTargets &&
			   // Not a setting, and compared by reference.
			   ReferenceEquals(AdditionalLogger, other.AdditionalLogger);
	}

	// Mirrors Equals term for term. One implementation serves every target framework, as System.HashCode
	// is not available on .NET Framework or .NET Standard 2.0.
	public override int GetHashCode()
	{
		var hash = 17;

		foreach (var cell in _cells)
		{
			if (!cell.Setting.DerivedDefault)
				hash = Combine(hash, cell.GetLocalValueHashCode());
		}

		hash = Combine(hash, LogDirectory.GetHashCode());
		hash = Combine(hash, LocalLogTargets.GetHashCode());
		return Combine(hash, AdditionalLogger?.GetHashCode() ?? 0);

		static int Combine(int hash, int value) => unchecked((hash * 31) + value);
	}

	private void AssignFromIConfiguration(IConfiguration configuration)
	{
		var parser = new ConfigurationParser(configuration);

		parser.Bind(_cells, _deferredParsingDiagnostics);

		// The log level alone has a second IConfiguration source: the application's Logging:LogLevel section.
		parser.ApplyLoggingSectionFallback(_logLevel);

		if (BootstrapLogger.IsEnabled)
			BootstrapLogger.Log($"{nameof(CompositeElasticOpenTelemetryOptions)}: Configuration binding from IConfiguration completed.");
	}

	private void AssignFromElasticOpenTelemetryOptions(ElasticOpenTelemetryOptions options)
	{
		// This should not happen, but just in case
		if (options is null)
			return;

		foreach (var cell in _cells)
			cell.CopyFrom(options, _deferredParsingDiagnostics);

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

	internal void LogConfigSources(ILogger logger)
	{
		if (!logger.IsEnabled(LogLevel.Information))
			return;

		foreach (var cell in _cells)
		{
			// To reduce noise, we log as info only if not default, otherwise, log as debug
			if (cell.SnapshotSource() == ConfigSource.Default)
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

					// These are the settings that users can set via the Elastic:OpenTelemetry section
					foreach (var setting in ConfigSettings.All)
					{
						if (!setting.InElasticSection)
							continue;

						if (provider.TryGet(setting.ConfigurationKey!, out var value) && value is not null)
						{
							if (setting.Redact is not null)
								value = setting.Redact(value);
							logger.LogInformation("IConfiguration [{providerName}] '{Key}' = '{Value}'", providerName, setting.Name, value);
						}
					}
				}
			}
		}
	}
}
