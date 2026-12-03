// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Collections;
using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Configuration.Instrumentations;
using Microsoft.Extensions.Logging.Abstractions;

using static Elastic.OpenTelemetry.Configuration.EnvironmentVariables;

namespace Elastic.OpenTelemetry.Tests.Configuration;

public class CompositeElasticOpenTelemetryOptionsEqualityTests
{
	/// <summary>
	/// <c>Equals</c> compares the instrumentation sets by content, so <c>GetHashCode</c> must hash them by
	/// content too. Each instance parses its own set from the environment, so the sets are equal but are
	/// never the same reference.
	/// </summary>
	[Theory]
	[InlineData("OTEL_DOTNET_AUTO_TRACES_ELASTICSEARCH_INSTRUMENTATION_ENABLED")]
	[InlineData("OTEL_DOTNET_AUTO_METRICS_PROCESS_INSTRUMENTATION_ENABLED")]
	[InlineData("OTEL_DOTNET_AUTO_LOGS_ILOGGER_INSTRUMENTATION_ENABLED")]
	public void EqualInstances_HaveEqualHashCodes_WhenInstrumentationsAreConfigured(string environmentVariable)
	{
		var a = new CompositeElasticOpenTelemetryOptions(new Hashtable { { environmentVariable, "false" } });
		var b = new CompositeElasticOpenTelemetryOptions(new Hashtable { { environmentVariable, "false" } });

		Assert.Equal(a, b);
		Assert.Equal(a.GetHashCode(), b.GetHashCode());
	}

	[Fact]
	public void EqualInstances_HaveEqualHashCodes_WhenInstrumentationsAreSetViaProperties()
	{
		var a = new CompositeElasticOpenTelemetryOptions(new Hashtable())
		{
			Tracing = new([TraceInstrumentation.HttpClient, TraceInstrumentation.SqlClient]),
			Metrics = new([MetricInstrumentation.Process]),
			Logging = new([])
		};

		// Same content, different insertion order and different set instances.
		var b = new CompositeElasticOpenTelemetryOptions(new Hashtable())
		{
			Tracing = new([TraceInstrumentation.SqlClient, TraceInstrumentation.HttpClient]),
			Metrics = new([MetricInstrumentation.Process]),
			Logging = new([])
		};

		Assert.Equal(a, b);
		Assert.Equal(a.GetHashCode(), b.GetHashCode());
	}

	[Theory]
	[InlineData(ELASTIC_OTEL_LOG_TARGETS, "stdout")]
	[InlineData(OTEL_DOTNET_AUTO_LOG_DIRECTORY, "/var/log/edot")]
	[InlineData(OTEL_LOG_LEVEL, "error")]
	[InlineData(OTEL_DOTNET_AUTO_TRACES_INSTRUMENTATION_ENABLED, "false")]
	[InlineData("OTEL_DOTNET_AUTO_TRACES_ELASTICSEARCH_INSTRUMENTATION_ENABLED", "false")]
	[InlineData("OTEL_DOTNET_AUTO_METRICS_PROCESS_INSTRUMENTATION_ENABLED", "false")]
	[InlineData("OTEL_DOTNET_AUTO_LOGS_ILOGGER_INSTRUMENTATION_ENABLED", "false")]
	[InlineData(ELASTIC_OTEL_SKIP_OTLP_EXPORTER, "true")]
	[InlineData(ELASTIC_OTEL_SKIP_ASSEMBLY_SCANNING, "true")]
	[InlineData(ELASTIC_OTEL_OPAMP_ENDPOINT, "http://localhost:4320")]
	[InlineData(ELASTIC_OTEL_OPAMP_HEADERS, "Authorization=ApiKey abc")]
	[InlineData(OTEL_RESOURCE_ATTRIBUTES, "service.name=svc")]
	[InlineData(OTEL_SERVICE_NAME, "svc")]
	public void InstancesAreNotEqual_WhenOneSettingDiffers(string environmentVariable, string value)
	{
		var configured = new CompositeElasticOpenTelemetryOptions(new Hashtable { { environmentVariable, value } });
		var same = new CompositeElasticOpenTelemetryOptions(new Hashtable { { environmentVariable, value } });
		var defaults = new CompositeElasticOpenTelemetryOptions(new Hashtable());

		Assert.NotEqual(defaults, configured);
		Assert.NotEqual(configured, defaults);
		Assert.Equal(configured, same);
		Assert.Equal(configured.GetHashCode(), same.GetHashCode());
	}

	[Fact]
	public void InstancesAreNotEqual_WhenAdditionalLoggersDiffer()
	{
		var logger = new TestOutputlessLogger();

		var a = new CompositeElasticOpenTelemetryOptions(new ConfigurationBuilder().Build(), new ElasticOpenTelemetryOptions { AdditionalLogger = logger }, new Hashtable());
		var b = new CompositeElasticOpenTelemetryOptions(new ConfigurationBuilder().Build(), new ElasticOpenTelemetryOptions { AdditionalLogger = logger }, new Hashtable());
		var c = new CompositeElasticOpenTelemetryOptions(new ConfigurationBuilder().Build(), new ElasticOpenTelemetryOptions { AdditionalLogger = new TestOutputlessLogger() }, new Hashtable());

		Assert.Equal(a, b);
		Assert.Equal(a.GetHashCode(), b.GetHashCode());
		Assert.NotEqual(a, c);
	}

	/// <summary>
	/// <c>LogDirectory</c> is compared as resolved: leaving it unset and setting it to the platform default
	/// directory are the same configuration (as long as logging is otherwise enabled the same way).
	/// </summary>
	[Fact]
	public void LogDirectory_IsComparedAsResolved()
	{
		var unset = new CompositeElasticOpenTelemetryOptions(new Hashtable { { OTEL_LOG_LEVEL, "debug" } });
		var explicitDefault = new CompositeElasticOpenTelemetryOptions(new Hashtable
		{
			{ OTEL_LOG_LEVEL, "debug" },
			{ OTEL_DOTNET_AUTO_LOG_DIRECTORY, unset.LogDirectoryDefault }
		});

		Assert.Equal(unset, explicitDefault);
		Assert.Equal(unset.GetHashCode(), explicitDefault.GetHashCode());
	}

	/// <summary>
	/// <c>LogTargets</c> is compared as resolved: leaving it unset at debug level derives <c>File</c>, which
	/// equals configuring <c>File</c> explicitly.
	/// </summary>
	[Fact]
	public void LogTargets_IsComparedAsResolved()
	{
		var derived = new CompositeElasticOpenTelemetryOptions(new Hashtable { { OTEL_LOG_LEVEL, "debug" } });
		var explicitFile = new CompositeElasticOpenTelemetryOptions(new Hashtable { { OTEL_LOG_LEVEL, "debug" }, { ELASTIC_OTEL_LOG_TARGETS, "file" } });
		var explicitStdOut = new CompositeElasticOpenTelemetryOptions(new Hashtable { { OTEL_LOG_LEVEL, "debug" }, { ELASTIC_OTEL_LOG_TARGETS, "stdout" } });

		Assert.Equal(LogTargets.File, derived.LogTargets);
		Assert.Equal(derived, explicitFile);
		Assert.Equal(derived.GetHashCode(), explicitFile.GetHashCode());
		Assert.NotEqual(derived, explicitStdOut);
	}

	/// <summary>
	/// Running in a container only matters through the derived <c>LogTargets</c> default (StdOut instead of File).
	/// </summary>
	[Fact]
	public void RunningInContainer_AffectsEqualityOnlyThroughDerivedLogTargets()
	{
		var plain = new CompositeElasticOpenTelemetryOptions(new Hashtable());
		var container = new CompositeElasticOpenTelemetryOptions(new Hashtable { { DOTNET_RUNNING_IN_CONTAINER, "true" } });

		// Logging is disabled for both, so the derived targets are None for both.
		Assert.Equal(plain, container);
		Assert.Equal(plain.GetHashCode(), container.GetHashCode());

		var plainDebug = new CompositeElasticOpenTelemetryOptions(new Hashtable { { OTEL_LOG_LEVEL, "debug" } });
		var containerDebug = new CompositeElasticOpenTelemetryOptions(new Hashtable { { OTEL_LOG_LEVEL, "debug" }, { DOTNET_RUNNING_IN_CONTAINER, "true" } });

		Assert.Equal(LogTargets.File, plainDebug.LogTargets);
		Assert.Equal(LogTargets.StdOut, containerDebug.LogTargets);
		Assert.NotEqual(plainDebug, containerDebug);
	}

	/// <summary>
	/// An unparseable <c>Logging:LogLevel</c> value is assigned as null from IConfiguration; the effective
	/// level is still the default, so the instance equals one with no configuration at all.
	/// </summary>
	[Fact]
	public void UnparseableLoggingSectionLevel_ComparesAsTheDefaultLevel()
	{
		var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
		{
			{ "Logging:LogLevel:Default", "banana" }
		}).Build();

		var unparseable = new CompositeElasticOpenTelemetryOptions(config, new Hashtable());
		var defaults = new CompositeElasticOpenTelemetryOptions(new Hashtable());

		Assert.Equal(LogLevel.Warning, unparseable.LogLevel);
		Assert.Equal(defaults, unparseable);
		Assert.Equal(defaults.GetHashCode(), unparseable.GetHashCode());
	}

	private sealed class TestOutputlessLogger : ILogger
	{
		public IDisposable? BeginScope<TState>(TState state) where TState : notnull => NullLogger.Instance.BeginScope(state);

		public bool IsEnabled(LogLevel logLevel) => false;

		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
		{
		}
	}
}
