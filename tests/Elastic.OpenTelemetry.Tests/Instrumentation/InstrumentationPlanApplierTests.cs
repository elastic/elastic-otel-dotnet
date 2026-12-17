// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Diagnostics.Metrics;
using Elastic.OpenTelemetry.Core;
using Elastic.OpenTelemetry.Instrumentation;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Instrumentation.AspNetCore;
using OpenTelemetry.Metrics;
using static Elastic.OpenTelemetry.Tests.Instrumentation.InstrumentationEventIds;
using static Elastic.OpenTelemetry.Tests.Instrumentation.InstrumentationPlannerTests;

namespace Elastic.OpenTelemetry.Tests.Instrumentation;

public class InstrumentationPlanApplierTests
{
	private const string HttpTraceAotWarning = "The OpenTelemetry.Instrumentation.Http.dll was found alongside the executing assembly. " +
		"When using Native AOT publishing on .NET, the trace instrumentation is not registered automatically. Either register it manually, " +
		"or remove the dependency so that the native `System.Net.Http` instrumentation is observed instead.";
	private const string HttpMetricAotWarning = "The OpenTelemetry.Instrumentation.Http.dll was found alongside the executing assembly. " +
		"When using Native AOT publishing on .NET, the metric instrumentation is not registered automatically. Either register it manually, " +
		"or remove the dependency so that the native `System.Net.Http` instrumentation is observed instead.";
	private const string RuntimeMetricAotWarning = "The OpenTelemetry.Instrumentation.Runtime.dll was found alongside the executing assembly. " +
		"When using Native AOT publishing on .NET, the metric instrumentation is not registered automatically. Either register it manually, " +
		"or remove the dependency so that the native `System.Runtime` instrumentation is observed instead.";

	[Theory]
	[InlineData(false, false)]
	[InlineData(false, true)]
	[InlineData(true, false)]
	[InlineData(true, true)]
	public void Traces_ObserveNativeHttpOnlyWhenContribIsAbsent(bool contribHttp, bool skipScanning)
	{
		var logger = new CapturingLogger();
		using var components = CreateComponents(logger);
		var builder = Sdk.CreateTracerProviderBuilder();
		var plan = InstrumentationPlanner.PlanTraces(Facts("Net", false, skipScanning,
			contribHttp ? [InstrumentationPlanner.ContribHttpAssembly] : []));

		InstrumentationPlanApplier.Apply(builder, plan, new(components, "test"));

		var exported = new SynchronizedActivityCollection();
		using var provider = builder.AddInMemoryExporter(exported).Build();
		using var http = new ActivitySource("System.Net.Http");
		using var transport = new ActivitySource("Elastic.Transport");
		using (http.StartActivity("planner-http"))
		{ }
		using (transport.StartActivity("planner-transport"))
		{ }

		Assert.Equal(contribHttp ? new[] { "planner-transport" } : ["planner-http", "planner-transport"],
			exported.Snapshot().Where(a => a.OperationName is "planner-http" or "planner-transport").Select(a => a.OperationName));
		Assert.Equal(contribHttp
				? new[] { ContribHttpFound, ContribNotRegisteredOnNativeAot, ActivitySourceAdded }
				: [ActivitySourceAdded, ActivitySourceAdded],
			RegistrationEventIds(logger));
		Assert.Equal(contribHttp ? new[] { HttpTraceAotWarning } : [], AotWarnings(logger));
	}

	[Theory]
	[InlineData(false, false, false)]
	[InlineData(false, false, true)]
	[InlineData(true, false, false)]
	[InlineData(true, false, true)]
	[InlineData(false, true, false)]
	[InlineData(false, true, true)]
	[InlineData(true, true, false)]
	[InlineData(true, true, true)]
	public void Metrics_ObserveNativeMetersOnlyWhenContribIsAbsent(bool contribHttp, bool contribRuntime, bool skipScanning)
	{
		var present = new List<string>();
		var expectedWarnings = new List<string>();
		var expectedEvents = new List<int>();

		if (contribHttp)
		{
			present.Add(InstrumentationPlanner.ContribHttpAssembly);
			expectedWarnings.Add(HttpMetricAotWarning);
			expectedEvents.AddRange([ContribHttpFound, ContribNotRegisteredOnNativeAot]);
		}
		else
		{
			expectedEvents.Add(MeterAdded);
		}

		if (contribRuntime)
		{
			present.Add(InstrumentationPlanner.ContribRuntimeAssembly);
			expectedWarnings.Add(RuntimeMetricAotWarning);
			expectedEvents.AddRange([ContribRuntimeFound, ContribNotRegisteredOnNativeAot]);
		}
		else
		{
			expectedEvents.Add(MeterAdded);
		}

		expectedEvents.Add(MeterAdded);

		var logger = new CapturingLogger();
		using var components = CreateComponents(logger);
		var builder = Sdk.CreateMeterProviderBuilder();
		InstrumentationPlanApplier.Apply(builder, InstrumentationPlanner.PlanMetrics(Facts("Net", false, skipScanning, [.. present])), new(components, "test"));

		var exported = new List<Metric>();
		using var provider = builder.AddInMemoryExporter(exported).Build();
		using var http = new Meter("System.Net.Http");
		using var runtime = new Meter("System.Runtime");
		using var dns = new Meter("System.Net.NameResolution");
		http.CreateCounter<int>("planner.http").Add(1);
		runtime.CreateCounter<int>("planner.runtime").Add(1);
		dns.CreateCounter<int>("planner.dns").Add(1);
		provider.ForceFlush();

		Assert.Equal(!contribHttp, exported.Any(m => m.Name == "planner.http"));
		Assert.Equal(!contribRuntime, exported.Any(m => m.Name == "planner.runtime"));
		Assert.Contains(exported, m => m.Name == "planner.dns");
		Assert.Equal(expectedWarnings, AotWarnings(logger));
		Assert.Equal(expectedEvents, RegistrationEventIds(logger));
	}

	[Fact]
	public void Metrics_ObserveAllAspNetCoreMeters()
	{
		var names = new[]
		{
			"Microsoft.AspNetCore.Hosting", "Microsoft.AspNetCore.Routing", "Microsoft.AspNetCore.Diagnostics",
			"Microsoft.AspNetCore.RateLimiting", "Microsoft.AspNetCore.HeaderParsing",
			"Microsoft.AspNetCore.Server.Kestrel", "Microsoft.AspNetCore.Http.Connections"
		};
		using var components = CreateComponents(new CapturingLogger());
		var builder = Sdk.CreateMeterProviderBuilder();
		InstrumentationPlanApplier.Apply(builder, InstrumentationPlanner.PlanMetrics(
			Facts("Net", false, false, InstrumentationPlanner.ContribAspNetCoreAssembly)), new(components, "test"));
		var exported = new List<Metric>();
		using var provider = builder.AddInMemoryExporter(exported).Build();

		foreach (var name in names)
		{
			using var meter = new Meter(name);
			meter.CreateCounter<int>("planner.aspnetcore").Add(1);
			provider.ForceFlush();
		}

		Assert.Equal(names.Order(), exported.Where(m => m.Name == "planner.aspnetcore").Select(m => m.MeterName).Distinct().Order());
	}

	[Fact]
	public void Resources_ApplyBothBuiltInDetectors()
	{
		var logger = new CapturingLogger();
		using var components = CreateComponents(logger);
		var builder = ResourceBuilder.CreateEmpty();
		InstrumentationPlanApplier.Apply(builder, InstrumentationPlanner.PlanResources(Facts("Net", false, false)), new(components, "test"));

		var resource = builder.Build();
		Assert.Contains(resource.Attributes, a => a.Key == "host.name" && a.Value is string { Length: > 0 });
		Assert.Contains(resource.Attributes, a => a.Key == "process.runtime.name" && a.Value is string { Length: > 0 });
		Assert.Equal(new[] { ResourceDetectorAdded, ResourceDetectorAdded }, RegistrationEventIds(logger));
	}

	[Fact]
	public void Reflection_ReportsFailuresAndContinuesToRegisterTheNextInstrumentation()
	{
		var logger = new CapturingLogger();
		using var components = CreateComponents(logger);
		var builder = Sdk.CreateTracerProviderBuilder();
		var missingType = Entry(nameof(ReflectionRegistration.AddTrace)) with { TypeName = $"Missing.Instrumentation, {typeof(ReflectionRegistration).Assembly.GetName().Name}" };
		var plan = new[]
		{
			new InstrumentationStep(InstrumentationStepKind.AddContribInstrumentationViaReflection, Catalogue:
			[
				missingType,
				Entry("MissingMethod"),
				Entry(nameof(ReflectionRegistration.Throw)),
				Entry(nameof(ReflectionRegistration.AddTrace))
			])
		};

		InstrumentationPlanApplier.Apply(builder, plan, new(components, "test"));

		var exported = new List<Activity>();
		using var provider = builder.AddInMemoryExporter(exported).Build();
		using var source = new ActivitySource(ReflectionRegistration.SourceName);
		using (var activity = source.StartActivity("reflection"))
			Assert.NotNull(activity);

		Assert.Single(exported);
		Assert.Equal(new[] { TypeNotFound, MethodNotFound, ReflectionFailed, AddedViaReflection }, RegistrationEventIds(logger));
		Assert.NotNull(Assert.Single(logger.WithEventId(ReflectionFailed)).Exception);
	}

	[Fact]
	public void Reflection_RegistersResourcesAndUsesTheResourceDiagnostic()
	{
		var logger = new CapturingLogger();
		using var components = CreateComponents(logger);
		var builder = ResourceBuilder.CreateEmpty();
		InstrumentationPlanApplier.Apply(builder,
			[new(InstrumentationStepKind.AddContribInstrumentationViaReflection, Catalogue: [Entry(nameof(ReflectionRegistration.AddResource))])],
			new(components, "test"));

		Assert.Contains(builder.Build().Attributes, a => a.Key == "planner.resource" && Equals(a.Value, "registered"));
		Assert.Single(logger.WithEventId(ResourceDetectorAddedViaReflection));
		Assert.Empty(logger.WithEventId(AddedViaReflection));
	}

	[Fact]
	public void Reflection_RegistersMetrics()
	{
		var logger = new CapturingLogger();
		using var components = CreateComponents(logger);
		var builder = Sdk.CreateMeterProviderBuilder();
		InstrumentationPlanApplier.Apply(builder,
			[new(InstrumentationStepKind.AddContribInstrumentationViaReflection, Catalogue: [Entry(nameof(ReflectionRegistration.AddMetrics))])],
			new(components, "test"));

		var exported = new List<Metric>();
		using var provider = builder.AddInMemoryExporter(exported).Build();
		using var meter = new Meter(ReflectionRegistration.SourceName);
		meter.CreateCounter<int>("planner.reflection").Add(1);
		provider.ForceFlush();

		Assert.Single(exported, metric => metric.Name == "planner.reflection");
		Assert.Single(logger.WithEventId(AddedViaReflection));
	}

	[Fact]
	public void AspNetCoreStep_RegistersAndChainsTheExceptionEnricher()
	{
		var logger = new CapturingLogger();
		using var components = CreateComponents(logger);
		var priorCalls = 0;
		var services = new ServiceCollection();
		services.Configure<AspNetCoreTraceInstrumentationOptions>(options => options.EnrichWithException = (_, _) => priorCalls++);
		services.AddOpenTelemetry().WithTracing(builder => InstrumentationPlanApplier.Apply(builder,
			[new(InstrumentationStepKind.AddAspNetCoreTraceInstrumentation)], new(components, "test")));

		using var provider = services.BuildServiceProvider();
		_ = provider.GetRequiredService<TracerProvider>();
		var options = provider.GetRequiredService<IOptions<AspNetCoreTraceInstrumentationOptions>>().Value;
		using var activity = new Activity("enrichment").Start();
		options.EnrichWithException!(activity, new InvalidOperationException("test") { Source = "planner" });

		Assert.Equal(1, priorCalls);
		Assert.Single(activity.Events, e => e.Name == "exception");
		Assert.Equal("planner", activity.GetTagItem("exception.source"));
		Assert.Contains(logger.WithEventId(AddedViaReflection), e => e.Message.Contains("OpenTelemetry.Instrumentation.AspNetCore"));
	}

	private static ElasticOpenTelemetryComponents CreateComponents(ILogger logger) =>
		HttpCaptureTestSupport.CreateComponents(new ElasticOpenTelemetryOptions { SkipOtlpExporter = true, AdditionalLogger = logger });

	private static int[] RegistrationEventIds(CapturingLogger logger) =>
		[.. logger.Entries.Select(e => e.EventId.Id).Where(id => id is (>= ContribHttpFound and <= ResourceDetectorAddedViaReflection)
			or (>= MeterAdded and <= ContribNotRegisteredOnNativeAot) or ReflectionFailed)];

	private static IEnumerable<string> AotWarnings(CapturingLogger logger) =>
		logger.WithEventId(ContribNotRegisteredOnNativeAot).Select(e => e.Message);

	private static InstrumentationAssemblyInfo Entry(string method) => new()
	{
		Name = method,
		TypeName = $"{typeof(ReflectionRegistration).FullName}, {typeof(ReflectionRegistration).Assembly.GetName().Name}",
		InstrumentationMethod = method
	};

	public static class ReflectionRegistration
	{
		internal const string SourceName = "EDOT.Planner.Reflection";

		public static TracerProviderBuilder AddTrace(TracerProviderBuilder builder) => builder.AddSource(SourceName);
		public static MeterProviderBuilder AddMetrics(MeterProviderBuilder builder) => builder.AddMeter(SourceName);
		public static TracerProviderBuilder Throw(TracerProviderBuilder builder) => throw new InvalidOperationException("registration failed");
		public static ResourceBuilder AddResource(ResourceBuilder builder) =>
			builder.AddAttributes([new KeyValuePair<string, object>("planner.resource", "registered")]);
	}
}
