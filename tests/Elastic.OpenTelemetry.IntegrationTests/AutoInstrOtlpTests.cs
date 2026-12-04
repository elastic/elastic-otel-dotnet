// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.IntegrationTests.Helpers;
using OtlpTestServer.Proto;
using OtlpServer = OtlpTestServer.OtlpTestServer;

namespace Elastic.OpenTelemetry.IntegrationTests;

/// <summary>
/// Verifies what a zero-code (profiler) install actually puts on the wire. The published web application has no Elastic
/// or OpenTelemetry references; the profiler injects EDOT, and a local OTLP/HTTP receiver decodes what the exporters send.
/// </summary>
[Collection("Redistributable")]
public class AutoInstrOtlpTests(RedistributableFixture fixture)
{
	private const string TemporalityVariable = "OTEL_EXPORTER_OTLP_METRICS_TEMPORALITY_PREFERENCE";

	/// <summary>
	/// A histogram follows the temporality preference exactly, unlike up/down counters which stay cumulative under
	/// delta, so it is the unambiguous metric to assert on.
	/// </summary>
	private const string RequestDurationMetric = "http.server.request.duration";

	private void AssertFixtureReady() =>
		Assert.True(fixture.IsReady, $"Redistributable fixture failed to initialize.\n{fixture.InitializationError}");

	/// <summary>
	/// The EDOT default is delta, an explicit environment variable overrides it, and with declarative configuration
	/// the file decides: it overrides the environment variable and the EDOT default alike.
	/// </summary>
	[Theory(Timeout = 90_000)]
	[InlineData("net10.0", null, null, AggregationTemporality.Delta)]
	[InlineData("net10.0", "cumulative", null, AggregationTemporality.Cumulative)]
	[InlineData("net10.0", "delta", null, AggregationTemporality.Delta)]
	[InlineData("net10.0", null, "cumulative", AggregationTemporality.Cumulative)]
	[InlineData("net10.0", null, "delta", AggregationTemporality.Delta)]
	[InlineData("net10.0", "delta", "cumulative", AggregationTemporality.Cumulative)]
	[InlineData("net11.0", null, null, AggregationTemporality.Delta)]
	[InlineData("net11.0", null, "cumulative", AggregationTemporality.Cumulative)]
	public async Task AutoInstr_MetricsTemporality_FollowsConfigurationPrecedence(
		string targetFramework, string? environmentPreference, string? declarativePreference, AggregationTemporality expected)
	{
		AssertFixtureReady();

		await using var server = new OtlpServer();
		await server.StartAsync();

		var configDirectory = Directory.CreateTempSubdirectory("edot-declarative-");

		try
		{
			var envVars = ProfilerEnvironment.ForCoreCLR(fixture.InstallationDirectory);
			envVars["OTEL_SERVICE_NAME"] = "autoinstr-temporality";
			envVars["OTEL_METRIC_EXPORT_INTERVAL"] = "1000";
			envVars["OTEL_EXPORTER_OTLP_ENDPOINT"] = server.Endpoint;

			if (environmentPreference is not null)
				envVars[TemporalityVariable] = environmentPreference;

			if (declarativePreference is not null)
				DeclarativeConfiguration.EnableForMetrics(envVars, configDirectory.FullName, server.Endpoint, declarativePreference);

			await using var runner = new TestAppRunner(fixture.WebApps[targetFramework], envVars, removedVariables: [TemporalityVariable]);
			await runner.RunToCompletionAsync();
			runner.AssertExitCodeZero();

			var histogram = server.MetricRequests
				.SelectMany(r => r.Message.ResourceMetrics)
				.SelectMany(rm => rm.ScopeMetrics)
				.SelectMany(sm => sm.Metrics)
				.Where(m => m.Name == RequestDurationMetric && m.DataCase == Metric.DataOneofCase.Histogram)
				.Select(m => m.Histogram)
				.FirstOrDefault();

			Assert.True(histogram is not null, $"No '{RequestDurationMetric}' histogram was exported.{Environment.NewLine}{runner.GetDiagnosticSummary()}");
			Assert.Equal(expected, histogram.AggregationTemporality);
		}
		finally
		{
			configDirectory.Delete(recursive: true);
		}
	}

	/// <summary>
	/// Baseline for the zero-code install: traces and metrics reach the receiver, every export identifies itself as
	/// EDOT through the user agent, and the resource carries the Elastic distro attributes alongside the service name.
	/// </summary>
	[Theory(Timeout = 90_000)]
	[InlineData("net10.0")]
	[InlineData("net11.0")]
	public async Task AutoInstr_ExportsTracesAndMetrics_IdentifiedAsEdot(string targetFramework)
	{
		AssertFixtureReady();

		await using var server = new OtlpServer();
		await server.StartAsync();

		var envVars = ProfilerEnvironment.ForCoreCLR(fixture.InstallationDirectory);
		envVars["OTEL_SERVICE_NAME"] = "autoinstr-baseline";
		envVars["OTEL_EXPORTER_OTLP_ENDPOINT"] = server.Endpoint;

		await using var runner = new TestAppRunner(fixture.WebApps[targetFramework], envVars);
		await runner.RunToCompletionAsync();
		runner.AssertExitCodeZero();

		Assert.NotEmpty(server.TraceRequests);
		Assert.NotEmpty(server.MetricRequests);

		var userAgents = server.TraceRequests.Select(r => r.Headers["User-Agent"])
			.Concat(server.MetricRequests.Select(r => r.Headers["User-Agent"]));
		Assert.All(userAgents, userAgent => Assert.Contains("elastic-otlp-dotnet/", userAgent, StringComparison.Ordinal));

		var resources = server.TraceRequests.SelectMany(r => r.Message.ResourceSpans.Select(rs => rs.Resource))
			.Concat(server.MetricRequests.SelectMany(r => r.Message.ResourceMetrics.Select(rm => rm.Resource)));
		Assert.All(resources, resource =>
		{
			Assert.Equal("elastic", Attribute(resource.Attributes, "telemetry.distro.name"));
			Assert.Equal("autoinstr-baseline", Attribute(resource.Attributes, "service.name"));
		});

		var serverSpans = server.TraceRequests
			.SelectMany(r => r.Message.ResourceSpans)
			.SelectMany(rs => rs.ScopeSpans)
			.SelectMany(ss => ss.Spans)
			.Where(s => s.Kind == Span.Types.SpanKind.Server);
		Assert.Contains(serverSpans, span => Attribute(span.Attributes, "url.path") == "/ok");
	}

	private static string? Attribute(IEnumerable<KeyValue> attributes, string key) =>
		attributes.FirstOrDefault(a => a.Key == key)?.Value.StringValue;
}
