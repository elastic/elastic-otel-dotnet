// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Collections;
using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Core;
using Elastic.OpenTelemetry.Instrumentation;

namespace Elastic.OpenTelemetry.Tests.Instrumentation;

public class InstrumentationPlannerTests
{
	private const string Http = InstrumentationPlanner.ContribHttpAssembly;
	private const string Runtime = InstrumentationPlanner.ContribRuntimeAssembly;
	private const string AspNetCore = InstrumentationPlanner.ContribAspNetCoreAssembly;
	private const string ScanSkipped = "LogAssemblyScanningSkipped";
	private const string AspNetCoreTraces = "AddAspNetCoreTraceInstrumentation";
	private const string AspNetCoreCapture = "ConfigureAspNetCoreHeaderCapture";
	private const string HttpAotWarning = $"WarnContribNotRegisteredOnNativeAot(System.Net.Http, {Http})";
	private const string RuntimeAotWarning = $"WarnContribNotRegisteredOnNativeAot(System.Runtime, {Runtime})";

	private static readonly string TraceCatalogue = Scan(ContribTraceInstrumentation.GetReflectionInstrumentationAssemblies());
	private static readonly string MetricsCatalogue = Scan(ContribMetricsInstrumentation.GetMetricsInstrumentationAssembliesInfo());
	private static readonly string ResourceCatalogue = Scan(ContribResourceDetectors.GetContribResourceDetectors());

	private static readonly string[] AspNetCoreMeters =
	[
		"AddMeter(Microsoft.AspNetCore.Hosting)", "AddMeter(Microsoft.AspNetCore.Routing)",
		"AddMeter(Microsoft.AspNetCore.Diagnostics)", "AddMeter(Microsoft.AspNetCore.RateLimiting)",
		"AddMeter(Microsoft.AspNetCore.HeaderParsing)", "AddMeter(Microsoft.AspNetCore.Server.Kestrel)",
		"AddMeter(Microsoft.AspNetCore.Http.Connections)"
	];

	// Framework family, dynamic code support, scanning disabled, assemblies on disk, ordered plan.
	public static TheoryData<string, bool, bool, string[], string[]> TraceCases => new()
	{
		{ "Net", true, false, [], ["AddActivitySource(System.Net.Http)", "AddActivitySource(Elastic.Transport)", TraceCatalogue, AspNetCoreTraces, AspNetCoreCapture] },
		{ "Net", true, false, [Http], ["LogContribHttpFound", "AddActivitySource(Elastic.Transport)", TraceCatalogue, AspNetCoreTraces, AspNetCoreCapture] },
		{ "Net", false, false, [Http], ["LogContribHttpFound", HttpAotWarning, "AddActivitySource(Elastic.Transport)", AspNetCoreCapture] },
		{ "Net", true, true, [], ["AddActivitySource(System.Net.Http)", "AddActivitySource(Elastic.Transport)", ScanSkipped, AspNetCoreCapture] },
		{ "NetStandard", true, false, [Http], ["AddActivitySource(Elastic.Transport)", TraceCatalogue, AspNetCoreTraces] },
		{ "NetFramework", true, false, [Http], ["AddActivitySource(Elastic.Transport)", TraceCatalogue, AspNetCoreTraces, "AddAspNetTraceInstrumentation", "ConfigureAspNetHeaderCapture"] },
		{ "NetFramework", true, true, [], ["AddActivitySource(Elastic.Transport)", ScanSkipped, "ConfigureAspNetHeaderCapture"] }
	};

	public static TheoryData<string, bool, bool, string[], string[]> MetricsCases => new()
	{
		{ "Net", true, false, [], ["AddMeter(System.Net.Http)", "AddMeter(System.Runtime)", "AddMeter(System.Net.NameResolution)", MetricsCatalogue] },
		{ "Net", true, false, [Http, Runtime, AspNetCore], ["LogContribHttpFound", "LogContribRuntimeFound", .. AspNetCoreMeters, "AddMeter(System.Net.NameResolution)", MetricsCatalogue] },
		{ "Net", false, false, [Http, Runtime, AspNetCore], ["LogContribHttpFound", HttpAotWarning, "LogContribRuntimeFound", RuntimeAotWarning, .. AspNetCoreMeters, "AddMeter(System.Net.NameResolution)"] },
		{ "Net", true, true, [Http, Runtime, AspNetCore], ["LogContribHttpFound", "LogContribRuntimeFound", .. AspNetCoreMeters, "AddMeter(System.Net.NameResolution)", ScanSkipped] },
		{ "NetStandard", true, false, [Http, Runtime], ["AddMeter(System.Net.NameResolution)", MetricsCatalogue] },
		{ "NetFramework", true, true, [AspNetCore], [.. AspNetCoreMeters, "AddMeter(System.Net.NameResolution)", ScanSkipped] }
	};

	public static TheoryData<string, bool, bool> EnvironmentCases
	{
		get
		{
			var cases = new TheoryData<string, bool, bool>();
			foreach (var (framework, dynamicCode, skipScanning) in ValidEnvironments())
				cases.Add(framework, dynamicCode, skipScanning);
			return cases;
		}
	}

	public static TheoryData<string, bool, bool, bool> TraceFactCases
	{
		get
		{
			var cases = new TheoryData<string, bool, bool, bool>();
			foreach (var (framework, dynamicCode, skipScanning) in ValidEnvironments())
				foreach (var contribHttp in new[] { false, true })
					cases.Add(framework, dynamicCode, skipScanning, contribHttp);
			return cases;
		}
	}

	public static TheoryData<string, bool, bool, bool, bool, bool> MetricFactCases
	{
		get
		{
			var cases = new TheoryData<string, bool, bool, bool, bool, bool>();
			foreach (var (framework, dynamicCode, skipScanning) in ValidEnvironments())
				foreach (var contribHttp in new[] { false, true })
					foreach (var contribRuntime in new[] { false, true })
						foreach (var contribAspNetCore in new[] { false, true })
							cases.Add(framework, dynamicCode, skipScanning, contribHttp, contribRuntime, contribAspNetCore);
			return cases;
		}
	}

	public static TheoryData<bool, bool, string[]> ResourceCases => new()
	{
		{ true, false, ["AddHostDetector", "AddProcessRuntimeDetector", ResourceCatalogue] },
		{ true, true, ["AddHostDetector", "AddProcessRuntimeDetector", ScanSkipped] },
		{ false, false, ["AddHostDetector", "AddProcessRuntimeDetector"] },
		{ false, true, ["AddHostDetector", "AddProcessRuntimeDetector"] }
	};

	[Theory]
	[MemberData(nameof(TraceCases))]
	public void Traces_PreserveRegistrationAndDiagnosticOrder(string framework, bool dynamicCode, bool skipScanning, string[] present, string[] expected) =>
		Assert.Equal(expected, InstrumentationPlanner.PlanTraces(Facts(framework, dynamicCode, skipScanning, present)).Select(Describe));

	[Theory]
	[MemberData(nameof(MetricsCases))]
	public void Metrics_PreserveRegistrationAndDiagnosticOrder(string framework, bool dynamicCode, bool skipScanning, string[] present, string[] expected) =>
		Assert.Equal(expected, InstrumentationPlanner.PlanMetrics(Facts(framework, dynamicCode, skipScanning, present)).Select(Describe));

	[Theory]
	[MemberData(nameof(ResourceCases))]
	public void Resources_AlwaysRetainBuiltInDetectors(bool dynamicCode, bool skipScanning, string[] expected) =>
		Assert.Equal(expected, InstrumentationPlanner.PlanResources(Facts("Net", dynamicCode, skipScanning)).Select(Describe));

	[Theory]
	[MemberData(nameof(TraceFactCases))]
	public void Traces_RespectFrameworkRuntimeAndScanningPolicy(string framework, bool dynamicCode, bool skipScanning, bool contribHttp)
	{
		var facts = Facts(framework, dynamicCode, skipScanning, contribHttp ? [Http] : []);
		var plan = InstrumentationPlanner.PlanTraces(facts);
		var modernNet = facts.TargetFramework == TargetFrameworkFamily.Net;
		var netFramework = facts.TargetFramework == TargetFrameworkFamily.NetFramework;

		Assert.Equal(modernNet && !contribHttp ? new[] { "System.Net.Http", "Elastic.Transport" } : ["Elastic.Transport"],
			plan.Where(s => s.Kind == InstrumentationStepKind.AddActivitySource).Select(s => s.Name));
		AssertStepPresence(plan, InstrumentationStepKind.LogContribHttpFound, modernNet && contribHttp);
		Assert.Equal(modernNet && contribHttp && !dynamicCode ? new[] { HttpAotWarning } : [],
			plan.Where(s => s.Kind == InstrumentationStepKind.WarnContribNotRegisteredOnNativeAot).Select(Describe));
		AssertStepPresence(plan, InstrumentationStepKind.AddAspNetCoreTraceInstrumentation, dynamicCode && !skipScanning);
		AssertStepPresence(plan, InstrumentationStepKind.AddAspNetTraceInstrumentation, netFramework && !skipScanning);
		AssertStepPresence(plan, InstrumentationStepKind.ConfigureAspNetHeaderCapture, netFramework);
		AssertStepPresence(plan, InstrumentationStepKind.ConfigureAspNetCoreHeaderCapture, modernNet);
		AssertScanningPolicy(plan, dynamicCode, skipScanning);
	}

	[Theory]
	[MemberData(nameof(MetricFactCases))]
	public void Metrics_RespectFrameworkRuntimeAndScanningPolicy(
		string framework, bool dynamicCode, bool skipScanning, bool contribHttp, bool contribRuntime, bool contribAspNetCore)
	{
		var present = new List<string>();
		if (contribHttp)
			present.Add(Http);
		if (contribRuntime)
			present.Add(Runtime);
		if (contribAspNetCore)
			present.Add(AspNetCore);

		var facts = Facts(framework, dynamicCode, skipScanning, [.. present]);
		var plan = InstrumentationPlanner.PlanMetrics(facts);
		var modernNet = facts.TargetFramework == TargetFrameworkFamily.Net;
		var meters = plan.Where(s => s.Kind == InstrumentationStepKind.AddMeter).Select(s => s.Name).ToArray();

		var expectedWarnings = new List<string>();
		if (modernNet && !dynamicCode && contribHttp)
			expectedWarnings.Add(HttpAotWarning);
		if (modernNet && !dynamicCode && contribRuntime)
			expectedWarnings.Add(RuntimeAotWarning);

		Assert.Equal(modernNet && !contribHttp, meters.Contains("System.Net.Http"));
		Assert.Equal(modernNet && !contribRuntime, meters.Contains("System.Runtime"));
		Assert.Single(meters, name => name == "System.Net.NameResolution");
		Assert.Equal(meters.Length, meters.Distinct().Count());
		Assert.Equal(contribAspNetCore ? AspNetCoreMeters : [],
			plan.Where(s => s.Kind == InstrumentationStepKind.AddMeter && s.Name!.StartsWith("Microsoft.AspNetCore.", StringComparison.Ordinal)).Select(Describe));
		AssertStepPresence(plan, InstrumentationStepKind.LogContribHttpFound, modernNet && contribHttp);
		AssertStepPresence(plan, InstrumentationStepKind.LogContribRuntimeFound, modernNet && contribRuntime);
		Assert.Equal(expectedWarnings, plan.Where(s => s.Kind == InstrumentationStepKind.WarnContribNotRegisteredOnNativeAot).Select(Describe));
		AssertScanningPolicy(plan, dynamicCode, skipScanning);
	}

	[Theory]
	[MemberData(nameof(EnvironmentCases))]
	public void Resources_RespectRuntimeAndScanningPolicy(string framework, bool dynamicCode, bool skipScanning)
	{
		var facts = Facts(framework, dynamicCode, skipScanning) with
		{
			AssemblyExists = _ => throw new InvalidOperationException("Resource planning must not probe assemblies.")
		};
		var plan = InstrumentationPlanner.PlanResources(facts);

		Assert.Equal(InstrumentationStepKind.AddHostDetector, plan[0].Kind);
		Assert.Equal(InstrumentationStepKind.AddProcessRuntimeDetector, plan[1].Kind);
		AssertScanningPolicy(plan, dynamicCode, skipScanning);
	}

	[Theory]
	[InlineData("traces", "Net", new[] { Http })]
	[InlineData("traces", "NetFramework", new string[0])]
	[InlineData("traces", "NetStandard", new string[0])]
	[InlineData("metrics", "Net", new[] { Http, Runtime, AspNetCore })]
	[InlineData("metrics", "NetFramework", new[] { AspNetCore })]
	[InlineData("metrics", "NetStandard", new[] { AspNetCore })]
	[InlineData("resources", "Net", new string[0])]
	public void Planning_OnlyProbesAssembliesRelevantToItsFramework(string signal, string framework, string[] expected)
	{
		var probes = new List<string>();
		var facts = Facts(framework, true, false) with
		{
			AssemblyExists = assembly =>
			{
				probes.Add(assembly);
				return false;
			}
		};

		_ = signal switch
		{
			"traces" => InstrumentationPlanner.PlanTraces(facts),
			"metrics" => InstrumentationPlanner.PlanMetrics(facts),
			_ => InstrumentationPlanner.PlanResources(facts)
		};

		Assert.Equal(expected, probes);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void CurrentFacts_ReadTheRuntimeAndConfiguredScanningOption(bool skipScanning)
	{
		var options = new CompositeElasticOpenTelemetryOptions(new Hashtable()) { SkipInstrumentationAssemblyScanning = skipScanning };
		var facts = InstrumentationFacts.Current(options);

		Assert.Equal(TargetFrameworkFamily.Net, facts.TargetFramework);
		Assert.Equal(System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported, facts.IsDynamicCodeSupported);
		Assert.Equal(skipScanning, facts.SkipAssemblyScanning);
		Assert.True(facts.AssemblyExists(Path.GetFileName(typeof(InstrumentationPlanner).Assembly.Location)));
		Assert.False(facts.AssemblyExists($"{Guid.NewGuid():N}.dll"));
	}

	internal static InstrumentationFacts Facts(string framework, bool dynamicCode, bool skipScanning, params string[] present) =>
		new(Enum.Parse<TargetFrameworkFamily>(framework), dynamicCode, skipScanning, new HashSet<string>(present).Contains);

	private static IEnumerable<(string Framework, bool DynamicCode, bool SkipScanning)> ValidEnvironments()
	{
		foreach (var framework in Enum.GetNames<TargetFrameworkFamily>())
			foreach (var dynamicCode in new[] { false, true })
				foreach (var skipScanning in new[] { false, true })
				{
					if (!dynamicCode && framework != nameof(TargetFrameworkFamily.Net))
						continue;

					yield return (framework, dynamicCode, skipScanning);
				}
	}

	// The trimmer resolves a catalogue type name, and keeps the registration method, only when the name is assembly qualified.
	[Fact]
	public void Catalogues_QualifyEachTypeNameWithItsAssembly()
	{
		InstrumentationAssemblyInfo[] catalogue =
		[
			.. ContribTraceInstrumentation.GetReflectionInstrumentationAssemblies(),
			.. ContribMetricsInstrumentation.GetMetricsInstrumentationAssembliesInfo(),
			.. ContribResourceDetectors.GetContribResourceDetectors()
		];

		Assert.All(catalogue, info =>
		{
			Assert.StartsWith("OpenTelemetry.", info.FullyQualifiedType);
			Assert.StartsWith("OpenTelemetry.", info.AssemblyName);
			Assert.Equal($"{info.FullyQualifiedType}, {info.AssemblyName}", info.TypeName);
		});
	}

	private static void AssertScanningPolicy(InstrumentationStep[] plan, bool dynamicCode, bool skipScanning)
	{
		AssertStepPresence(plan, InstrumentationStepKind.AddContribInstrumentationViaReflection, dynamicCode && !skipScanning);
		AssertStepPresence(plan, InstrumentationStepKind.LogAssemblyScanningSkipped, dynamicCode && skipScanning);
	}

	private static void AssertStepPresence(InstrumentationStep[] plan, InstrumentationStepKind kind, bool expected) =>
		Assert.Equal(expected ? 1 : 0, plan.Count(s => s.Kind == kind));

	private static string Scan(InstrumentationAssemblyInfo[] catalogue) =>
		Describe(new(InstrumentationStepKind.AddContribInstrumentationViaReflection, Catalogue: catalogue));

	private static string Describe(InstrumentationStep step)
	{
		var arguments = new[] { step.Name, step.ContribAssembly }.OfType<string>().ToArray();
		return step.Kind
			+ (arguments.Length == 0 ? "" : $"({string.Join(", ", arguments)})")
			+ (step.Catalogue is null ? "" : $"[{string.Join(", ", step.Catalogue.Select(i => i.Name))}]");
	}
}
