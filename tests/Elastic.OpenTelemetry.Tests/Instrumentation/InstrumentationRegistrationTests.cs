// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Core;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using static Elastic.OpenTelemetry.Tests.Instrumentation.InstrumentationEventIds;

namespace Elastic.OpenTelemetry.Tests.Instrumentation;

/// <summary>
/// Verifies that the public entry points plan and apply instrumentation for the test application.
/// </summary>
[Collection("CompositeLoggerSingleton")]
public class InstrumentationRegistrationTests
{
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void Traces_RegisterPlannedInstrumentationAndRespectScanningPolicy(bool skipScanning)
	{
		var logger = new CapturingLogger();
		var builder = Sdk.CreateTracerProviderBuilder().WithElasticDefaults(new ElasticOpenTelemetryOptions
		{
			SkipOtlpExporter = true,
			SkipInstrumentationAssemblyScanning = skipScanning,
			AdditionalLogger = logger
		});
		using var components = ComponentsFor(logger);
		using var provider = builder.Build();

		Assert.Equal(new[] { "System.Net.Http", "Elastic.Transport" }, Names(logger, ActivitySourceAdded));
		Assert.Equal(skipScanning ? [] : new[] { "GrpcNetClient", "SqlClient", "OpenTelemetry.Instrumentation.AspNetCore" },
			Names(logger, AddedViaReflection));
		Assert.Equal(skipScanning, logger.WithEventId(ScanningSkipped).Any(e => e.Message.Contains("TracerProviderBuilder")));
		AssertNoFailures(logger);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void Metrics_RegisterPlannedInstrumentationAndRespectScanningPolicy(bool skipScanning)
	{
		var logger = new CapturingLogger();
		var builder = Sdk.CreateMeterProviderBuilder().WithElasticDefaults(new ElasticOpenTelemetryOptions
		{
			SkipOtlpExporter = true,
			SkipInstrumentationAssemblyScanning = skipScanning,
			AdditionalLogger = logger
		});
		using var components = ComponentsFor(logger);
		using var provider = builder.Build();

		Assert.Equal(new[]
		{
			"System.Net.Http", "System.Runtime", "Microsoft.AspNetCore.Hosting", "Microsoft.AspNetCore.Routing",
			"Microsoft.AspNetCore.Diagnostics", "Microsoft.AspNetCore.RateLimiting", "Microsoft.AspNetCore.HeaderParsing",
			"Microsoft.AspNetCore.Server.Kestrel", "Microsoft.AspNetCore.Http.Connections", "System.Net.NameResolution"
		}, Names(logger, MeterAdded));
		Assert.Equal(skipScanning ? [] : new[] { "AspNetCore", "Process" }, Names(logger, AddedViaReflection));
		Assert.Equal(skipScanning, logger.WithEventId(ScanningSkipped).Any(e => e.Message.Contains("MeterProviderBuilder")));
		AssertNoFailures(logger);
	}

	private static IEnumerable<string> Names(CapturingLogger logger, int eventId) =>
		logger.WithEventId(eventId).Select(e => e.Message.Split('\'')[1]);

	private static void AssertNoFailures(CapturingLogger logger) => Assert.Empty(logger.WithEventId(ReflectionFailed));

	private static ElasticOpenTelemetryComponents ComponentsFor(ILogger logger)
	{
		using (ElasticOpenTelemetry.Lock.EnterScope())
			return Assert.Single(ElasticOpenTelemetry.SharedComponents, c => ReferenceEquals(c.Options.AdditionalLogger, logger));
	}
}
