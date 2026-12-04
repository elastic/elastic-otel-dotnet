// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Metrics;

namespace Elastic.OpenTelemetry.Tests.Exporters;

/// <summary>
/// EDOT defaults metrics to delta temporality, but an explicit <c>OTEL_EXPORTER_OTLP_METRICS_TEMPORALITY_PREFERENCE</c>
/// must win over that default. The SDK applies the configured value after the <c>Configure</c> callbacks (including
/// the EDOT default), so these tests pin that behaviour against SDK upgrades.
/// </summary>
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
