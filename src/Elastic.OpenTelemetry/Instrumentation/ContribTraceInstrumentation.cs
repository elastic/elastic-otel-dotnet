// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Core;

namespace Elastic.OpenTelemetry.Instrumentation;

internal static class ContribTraceInstrumentation
{
	// Note: This is defined as a static method and allocates the array each time.
	// This is intentional, as we expect this to be invoked once (or worst case, few times).
	// After initialisation, the array is no longer required and can be reclaimed by the GC.
	// This is likley to be overall more efficient for the common scenario as we don't keep
	// an object alive for the lifetime of the application.
	public static InstrumentationAssemblyInfo[] GetReflectionInstrumentationAssemblies() =>
	[
		// NOTE: We don't add ASP.NET or ASP.NET Core here as we special-case them and handle them manually

		new()
		{
			Name = "AWS",
			TypeName = "OpenTelemetry.Trace.TracerProviderBuilderExtensions, OpenTelemetry.Instrumentation.AWS",
			InstrumentationMethod = "AddAWSInstrumentation"
		},

		new()
		{
			Name = "ElasticsearchClient (NEST)",
			TypeName = "OpenTelemetry.Trace.TracerProviderBuilderExtensions, OpenTelemetry.Instrumentation.ElasticsearchClient",
			InstrumentationMethod = "AddElasticsearchClientInstrumentation"
		},

		new()
		{
			Name = "EntityFrameworkCore",
			TypeName = "OpenTelemetry.Trace.TracerProviderBuilderExtensions, OpenTelemetry.Instrumentation.EntityFrameworkCore",
			InstrumentationMethod = "AddEntityFrameworkCoreInstrumentation"
		},

		new()
		{
			Name = "GrpcNetClient",
			TypeName = "OpenTelemetry.Trace.TracerProviderBuilderExtensions, OpenTelemetry.Instrumentation.GrpcNetClient",
			InstrumentationMethod = "AddGrpcClientInstrumentation"
		},

		new()
		{
			Name = "GrpcCore",
			TypeName = "OpenTelemetry.Trace.TracerProviderBuilderExtensions, OpenTelemetry.Instrumentation.GrpcCore",
			InstrumentationMethod = "AddGrpcCoreInstrumentation"
		},

		new()
		{
			Name = "Hangfire",
			TypeName = "OpenTelemetry.Trace.TracerProviderBuilderExtensions, OpenTelemetry.Instrumentation.Hangfire",
			InstrumentationMethod = "AddHangfireInstrumentation"
		},

		// On .NET 9, we add the `System.Net.Http` source for native instrumentation, rather than referencing
		// the contrib instrumentation. However, if the consuming application has their own reference to
		// `OpenTelemetry.Instrumentation.Http`, then we use that since it signals the consumer prefers the
		// contrib instrumentation. Therefore, even on .NET 9+ targets, we attempt to dynamically load the contrib
		// instrumentation, when available, because we no longer take this dependency for .NET 9 targets.
		new()
		{
			Name = "HTTP",
			TypeName = "OpenTelemetry.Trace.HttpClientInstrumentationTracerProviderBuilderExtensions, OpenTelemetry.Instrumentation.Http",
			InstrumentationMethod = "AddHttpClientInstrumentation"
		},

		new()
		{
			Name = "Kafka (Producer)",
			TypeName = "OpenTelemetry.Trace.TracerProviderBuilderExtensions, OpenTelemetry.Instrumentation.ConfluentKafka",
			InstrumentationMethod = "AddKafkaProducerInstrumentation"
		},

		new()
		{
			Name = "Kafka (Consumer)",
			TypeName = "OpenTelemetry.Trace.TracerProviderBuilderExtensions, OpenTelemetry.Instrumentation.ConfluentKafka",
			InstrumentationMethod = "AddKafkaConsumerInstrumentation"
		},

		new()
		{
			Name = "Owin",
			TypeName = "OpenTelemetry.Trace.TracerProviderBuilderExtensions, OpenTelemetry.Instrumentation.Owin",
			InstrumentationMethod = "AddOwinInstrumentation"
		},

		new()
		{
			Name = "Quartz",
			TypeName = "OpenTelemetry.Trace.TracerProviderBuilderExtensions, OpenTelemetry.Instrumentation.Quartz",
			InstrumentationMethod = "AddQuartzInstrumentation"
		},

		new()
		{
			Name = "ServiceFabricRemoting",
			TypeName = "OpenTelemetry.Trace.TracerProviderBuilderExtensions, OpenTelemetry.Instrumentation.ServiceFabricRemoting",
			InstrumentationMethod = "AddServiceFabricRemotingInstrumentation"
		},

		new()
		{
			Name = "SqlClient",
			TypeName = "OpenTelemetry.Trace.TracerProviderBuilderExtensions, OpenTelemetry.Instrumentation.SqlClient",
			InstrumentationMethod = "AddSqlClientInstrumentation"
		},

		new()
		{
			Name = "StackExchangeRedis",
			TypeName = "OpenTelemetry.Trace.TracerProviderBuilderExtensions, OpenTelemetry.Instrumentation.StackExchangeRedis",
			InstrumentationMethod = "AddRedisInstrumentation"
		},

		new()
		{
			Name = "WCF",
			TypeName = "OpenTelemetry.Trace.TracerProviderBuilderExtensions, OpenTelemetry.Instrumentation.Wcf",
			InstrumentationMethod = "AddWcfInstrumentation"
		},
	];
}
