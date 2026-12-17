// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Core;

namespace Elastic.OpenTelemetry.Instrumentation;

internal static class ContribMetricsInstrumentation
{
	// Note: This is defined as a static method and allocates the array each time.
	// This is intentional, as we expect this to be invoked once (or worst case, few times).
	// After initialisation, the array is no longer required and can be reclaimed by the GC.
	// This is likley to be overall more efficient for the common scenario as we don't keep
	// an object alive for the lifetime of the application.
	public static InstrumentationAssemblyInfo[] GetMetricsInstrumentationAssembliesInfo() =>
	[
		new()
		{
			Name = "AspNet",
			TypeName = "OpenTelemetry.Metrics.MeterProviderBuilderExtensions, OpenTelemetry.Instrumentation.AspNet",
			InstrumentationMethod = "AddAspNetInstrumentation"
		},

		new()
		{
			Name = "AspNetCore",
			TypeName = "OpenTelemetry.Metrics.AspNetCoreInstrumentationMeterProviderBuilderExtensions, OpenTelemetry.Instrumentation.AspNetCore",
			InstrumentationMethod = "AddAspNetCoreInstrumentation"
		},

		new()
		{
			Name = "AWS",
			TypeName = "OpenTelemetry.Metrics.MeterProviderBuilderExtensions, OpenTelemetry.Instrumentation.AWS",
			InstrumentationMethod = "AddAWSInstrumentation"
		},

		new()
		{
			Name = "Cassandra",
			TypeName = "OpenTelemetry.Metrics.MeterProviderBuilderExtensions, OpenTelemetry.Instrumentation.Cassandra",
			InstrumentationMethod = "AddCassandraInstrumentation"
		},

		new()
		{
			Name = "Kafka (Producer)",
			TypeName = "OpenTelemetry.Metrics.MeterProviderBuilderExtensions, OpenTelemetry.Instrumentation.ConfluentKafka",
			InstrumentationMethod = "AddKafkaProducerInstrumentation"
		},

		new()
		{
			Name = "Kafka (Consumer)",
			TypeName = "OpenTelemetry.Metrics.MeterProviderBuilderExtensions, OpenTelemetry.Instrumentation.ConfluentKafka",
			InstrumentationMethod = "AddKafkaConsumerInstrumentation"
		},

		new()
		{
			Name = "EventCounters",
			TypeName = "OpenTelemetry.Metrics.MeterProviderBuilderExtensions, OpenTelemetry.Instrumentation.EventCounters",
			InstrumentationMethod = "AddEventCountersInstrumentation"
		},

		new()
		{
			Name = "HTTP",
			TypeName = "OpenTelemetry.Metrics.HttpClientInstrumentationMeterProviderBuilderExtensions, OpenTelemetry.Instrumentation.Http",
			InstrumentationMethod = "AddHttpClientInstrumentation"
		},

		new()
		{
			Name = "Runtime",
			TypeName = "OpenTelemetry.Metrics.MeterProviderBuilderExtensions, OpenTelemetry.Instrumentation.Runtime",
			InstrumentationMethod = "AddRuntimeInstrumentation"
		},

		new()
		{
			Name = "Process",
			TypeName = "OpenTelemetry.Metrics.MeterProviderBuilderExtensions, OpenTelemetry.Instrumentation.Process",
			InstrumentationMethod = "AddProcessInstrumentation"
		}
	];
}
