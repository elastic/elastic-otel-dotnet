// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Exporters;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Metrics;

namespace Elastic.OpenTelemetry.Tests.Exporters;

/// <summary>
/// EDOT defaults metrics to delta temporality, but an explicit <c>OTEL_EXPORTER_OTLP_METRICS_TEMPORALITY_PREFERENCE</c>
/// must win over that default. The SDK applies the configured value after the <c>Configure</c> callbacks (including
/// the EDOT default), so these tests pin that behaviour against SDK upgrades.
/// </summary>
[Collection("CompositeLoggerSingleton")] // mutates process environment variables
public class MetricTemporalityPreferenceTests
{
	private const string Setting = "OTEL_EXPORTER_OTLP_METRICS_TEMPORALITY_PREFERENCE";

	[Fact]
	public void WithElasticDefaults_DefaultsToDelta_WhenNothingIsConfigured()
	{
		var options = ResolveReaderOptions(null);

		Assert.Equal(MetricReaderTemporalityPreference.Delta, options.TemporalityPreference);
	}

	[Theory]
	[InlineData("cumulative", MetricReaderTemporalityPreference.Cumulative)]
	[InlineData("Cumulative", MetricReaderTemporalityPreference.Cumulative)]
	[InlineData("delta", MetricReaderTemporalityPreference.Delta)]
	[InlineData("lowmemory", MetricReaderTemporalityPreference.LowMemory)]
	public void WithElasticDefaults_HonoursTheConfiguredPreference(string value, MetricReaderTemporalityPreference expected)
	{
		var options = ResolveReaderOptions(value);

		Assert.Equal(expected, options.TemporalityPreference);
	}

	/// <summary>
	/// The NuGet path reads the preference from the injected <c>IConfiguration</c>, not the process environment, and
	/// declarative configuration is a profiler feature only. Process variables the configuration does not carry must
	/// not stop the EDOT default from applying.
	/// </summary>
	[Theory]
	[InlineData(Setting, "cumulative")]
	[InlineData(Setting, "delta")]
	[InlineData("OTEL_EXPERIMENTAL_FILE_BASED_CONFIGURATION_ENABLED", "true")]
	public void WithElasticDefaults_DefaultsToDelta_WhenOnlyTheProcessEnvironmentIsSet(string variable, string value)
	{
		var previous = Environment.GetEnvironmentVariable(variable);
		Environment.SetEnvironmentVariable(variable, value);

		try
		{
			var options = ResolveReaderOptions(null);

			Assert.Equal(MetricReaderTemporalityPreference.Delta, options.TemporalityPreference);
		}
		finally
		{
			Environment.SetEnvironmentVariable(variable, previous);
		}
	}

	/// <summary>
	/// The auto-instrumentation profiler calls the plugin from inside <c>AddOtlpExporter((exporter, reader) => ...)</c>,
	/// after the SDK has already populated the reader options from the environment. The plugin forwards to
	/// <see cref="MetricReaderDefaults.ProfilerMetricReaderOptions"/>, so this reproduces that call shape.
	/// </summary>
	[Theory]
	[InlineData(null, MetricReaderTemporalityPreference.Delta)]
	[InlineData("", MetricReaderTemporalityPreference.Delta)]
	[InlineData("bogus", MetricReaderTemporalityPreference.Delta)]
	[InlineData("delta", MetricReaderTemporalityPreference.Delta)]
	[InlineData("cumulative", MetricReaderTemporalityPreference.Cumulative)]
	[InlineData("CUMULATIVE", MetricReaderTemporalityPreference.Cumulative)]
	[InlineData("lowmemory", MetricReaderTemporalityPreference.LowMemory)]
	// The SDK parses with Enum.TryParse, which also accepts surrounding whitespace, numbers and combined flags.
	[InlineData(" cumulative ", MetricReaderTemporalityPreference.Cumulative)]
	[InlineData("cumulative ", MetricReaderTemporalityPreference.Cumulative)]
	[InlineData("1", MetricReaderTemporalityPreference.Cumulative)]
	[InlineData("3", MetricReaderTemporalityPreference.LowMemory)]
	[InlineData("Cumulative, Delta", MetricReaderTemporalityPreference.LowMemory)]
	// Values the SDK rejects leave the EDOT default in place.
	[InlineData(" ", MetricReaderTemporalityPreference.Delta)]
	[InlineData("low_memory", MetricReaderTemporalityPreference.Delta)]
	[InlineData("cumulative;", MetricReaderTemporalityPreference.Delta)]
	public void AutoInstrumentationCallShape_HonoursTheEnvironmentVariable(string? value, MetricReaderTemporalityPreference expected)
	{
		var previous = Environment.GetEnvironmentVariable(Setting);
		Environment.SetEnvironmentVariable(Setting, value);

		try
		{
			MetricReaderTemporalityPreference? actual = null;

			using var provider = Sdk.CreateMeterProviderBuilder()
				.AddOtlpExporter((_, reader) =>
				{
					MetricReaderDefaults.ProfilerMetricReaderOptions(reader);
					actual = reader.TemporalityPreference;
				})
				.Build();

			Assert.Equal(expected, actual);
		}
		finally
		{
			Environment.SetEnvironmentVariable(Setting, previous);
		}
	}

	/// <summary>
	/// With declarative (file-based) configuration the profiler sets the reader's temporality from the file before
	/// invoking the plugin, and the file overrides environment variables. The plugin must leave it alone. Only the
	/// exact value <c>true</c> of the enabled flag switches the profiler to the file, and <c>OTEL_CONFIG_FILE</c>
	/// on its own does not.
	/// </summary>
	[Theory]
	[InlineData("true", null, MetricReaderTemporalityPreference.Cumulative)]
	[InlineData("true", "delta", MetricReaderTemporalityPreference.Cumulative)]
	[InlineData("true", "bogus", MetricReaderTemporalityPreference.Cumulative)]
	[InlineData("false", null, MetricReaderTemporalityPreference.Delta)]
	[InlineData("TRUE", null, MetricReaderTemporalityPreference.Delta)]
	[InlineData(null, null, MetricReaderTemporalityPreference.Delta)]
	public void AutoInstrumentationCallShape_LeavesTheFileValueAlone_WhenDeclarativeConfigurationIsEnabled(
		string? enabledFlag, string? environmentPreference, MetricReaderTemporalityPreference expected)
	{
		const string enabledVariable = "OTEL_EXPERIMENTAL_FILE_BASED_CONFIGURATION_ENABLED";
		const string fileVariable = "OTEL_CONFIG_FILE";

		var previous = new[] { Setting, enabledVariable, fileVariable }.ToDictionary(v => v, Environment.GetEnvironmentVariable);
		Environment.SetEnvironmentVariable(Setting, environmentPreference);
		Environment.SetEnvironmentVariable(enabledVariable, enabledFlag);
		Environment.SetEnvironmentVariable(fileVariable, "config.yaml");

		try
		{
			MetricReaderTemporalityPreference? actual = null;

			using var provider = Sdk.CreateMeterProviderBuilder()
				.AddOtlpExporter((_, reader) =>
				{
					// What the profiler does in file-based mode: the file's value (cumulative when omitted).
					reader.TemporalityPreference = MetricReaderTemporalityPreference.Cumulative;
					MetricReaderDefaults.ProfilerMetricReaderOptions(reader);
					actual = reader.TemporalityPreference;
				})
				.Build();

			Assert.Equal(expected, actual);
		}
		finally
		{
			foreach (var (variable, value) in previous)
				Environment.SetEnvironmentVariable(variable, value);
		}
	}

	private static MetricReaderOptions ResolveReaderOptions(string? preference)
	{
		var values = new Dictionary<string, string?>();
		if (preference is not null)
			values[Setting] = preference;

		var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();

		var services = new ServiceCollection();
		services.AddSingleton<IConfiguration>(configuration);
		services.AddOpenTelemetry().WithElasticMetrics(m => { });

		using var serviceProvider = services.BuildServiceProvider();
		_ = serviceProvider.GetRequiredService<MeterProvider>();

		return serviceProvider.GetRequiredService<IOptionsMonitor<MetricReaderOptions>>().CurrentValue;
	}
}
