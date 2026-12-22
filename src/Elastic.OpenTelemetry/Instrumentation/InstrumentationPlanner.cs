// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Core;

namespace Elastic.OpenTelemetry.Instrumentation;

/// <summary>
/// Decides, from the supplied facts, which instrumentation EDOT registers for each signal and which diagnostics it logs.
/// The result is an ordered list of steps for <see cref="InstrumentationPlanApplier"/>.
/// </summary>
internal static class InstrumentationPlanner
{
	internal const string ContribHttpAssembly = "OpenTelemetry.Instrumentation.Http.dll";
	internal const string ContribRuntimeAssembly = "OpenTelemetry.Instrumentation.Runtime.dll";
	internal const string ContribAspNetCoreAssembly = "OpenTelemetry.Instrumentation.AspNetCore.dll";

	internal static InstrumentationStep[] PlanTraces(InstrumentationFacts facts)
	{
		var plan = new List<InstrumentationStep>();

		// .NET emits HTTP spans natively. A contrib HTTP dependency signals that the application prefers it,
		// so the native source is not added, to avoid duplicate spans.
		if (facts.TargetFramework == TargetFrameworkFamily.Net)
		{
			if (facts.AssemblyExists(ContribHttpAssembly))
			{
				plan.Add(new(InstrumentationStepKind.LogContribHttpFound));

				if (!facts.IsDynamicCodeSupported)
					plan.Add(new(InstrumentationStepKind.WarnContribNotRegisteredOnNativeAot, "System.Net.Http", ContribHttpAssembly));
			}
			else
			{
				plan.Add(new(InstrumentationStepKind.AddActivitySource, "System.Net.Http"));
			}
		}

		plan.Add(new(InstrumentationStepKind.AddActivitySource, "Elastic.Transport"));

		if (InstrumentationFacts.RuntimeSupportsDynamicCode)
			AddAssemblyScanningStep(plan, facts, ContribTraceInstrumentation.GetReflectionInstrumentationAssemblies());

		// ASP.NET Core is registered outside the catalogue so EDOT can record exceptions on request spans by default.
		// Failed requests are then highlighted in the UI, with the exception details available from the span event.
		if (facts.IsDynamicCodeSupported && !facts.SkipAssemblyScanning)
		{
			plan.Add(new(InstrumentationStepKind.AddAspNetCoreTraceInstrumentation));

			if (facts.TargetFramework == TargetFrameworkFamily.NetFramework)
				plan.Add(new(InstrumentationStepKind.AddAspNetTraceInstrumentation));
		}

		// Header and request body capture also apply to manually registered ASP.NET and ASP.NET Core instrumentation, so they
		// do not depend on scanning, nor on dynamic code: on Native AOT the application registers the instrumentation itself.
		switch (facts.TargetFramework)
		{
			case TargetFrameworkFamily.NetFramework:
				plan.Add(new(InstrumentationStepKind.ConfigureAspNetHttpCapture));
				break;
			case TargetFrameworkFamily.Net:
				plan.Add(new(InstrumentationStepKind.ConfigureAspNetCoreHttpCapture));
				break;
		}

		return [.. plan];
	}

	internal static InstrumentationStep[] PlanMetrics(InstrumentationFacts facts)
	{
		var plan = new List<InstrumentationStep>();

		// .NET emits HTTP and runtime metrics natively. A contrib dependency signals that the application prefers it,
		// so the matching native meter is not added, to avoid duplicate metrics.
		if (facts.TargetFramework == TargetFrameworkFamily.Net)
		{
			if (facts.AssemblyExists(ContribHttpAssembly))
			{
				plan.Add(new(InstrumentationStepKind.LogContribHttpFound));

				if (!facts.IsDynamicCodeSupported)
					plan.Add(new(InstrumentationStepKind.WarnContribNotRegisteredOnNativeAot, "System.Net.Http", ContribHttpAssembly));
			}
			else
			{
				plan.Add(new(InstrumentationStepKind.AddMeter, "System.Net.Http"));
			}

			if (facts.AssemblyExists(ContribRuntimeAssembly))
			{
				plan.Add(new(InstrumentationStepKind.LogContribRuntimeFound));

				if (!facts.IsDynamicCodeSupported)
					plan.Add(new(InstrumentationStepKind.WarnContribNotRegisteredOnNativeAot, "System.Runtime", ContribRuntimeAssembly));
			}
			else
			{
				plan.Add(new(InstrumentationStepKind.AddMeter, "System.Runtime"));
			}
		}

		if (facts.AssemblyExists(ContribAspNetCoreAssembly))
		{
			plan.Add(new(InstrumentationStepKind.AddMeter, "Microsoft.AspNetCore.Hosting"));
			plan.Add(new(InstrumentationStepKind.AddMeter, "Microsoft.AspNetCore.Routing"));
			plan.Add(new(InstrumentationStepKind.AddMeter, "Microsoft.AspNetCore.Diagnostics"));
			plan.Add(new(InstrumentationStepKind.AddMeter, "Microsoft.AspNetCore.RateLimiting"));
			plan.Add(new(InstrumentationStepKind.AddMeter, "Microsoft.AspNetCore.HeaderParsing"));
			plan.Add(new(InstrumentationStepKind.AddMeter, "Microsoft.AspNetCore.Server.Kestrel"));
			plan.Add(new(InstrumentationStepKind.AddMeter, "Microsoft.AspNetCore.Http.Connections"));
		}

		plan.Add(new(InstrumentationStepKind.AddMeter, "System.Net.NameResolution"));

		if (InstrumentationFacts.RuntimeSupportsDynamicCode)
			AddAssemblyScanningStep(plan, facts, ContribMetricsInstrumentation.GetMetricsInstrumentationAssembliesInfo());

		return [.. plan];
	}

	internal static InstrumentationStep[] PlanResources(InstrumentationFacts facts)
	{
		var plan = new List<InstrumentationStep>
		{
			new(InstrumentationStepKind.AddHostDetector),
			new(InstrumentationStepKind.AddProcessRuntimeDetector)
		};

		if (InstrumentationFacts.RuntimeSupportsDynamicCode)
			AddAssemblyScanningStep(plan, facts, ContribResourceDetectors.GetContribResourceDetectors());

		return [.. plan];
	}

	// Native AOT applications register contrib instrumentation themselves, so assembly scanning does not run there. Callers
	// also check InstrumentationFacts.RuntimeSupportsDynamicCode, which the Native AOT compiler folds: it then drops the
	// catalogue, whose type names would otherwise keep the contrib registration methods in the application.
	private static void AddAssemblyScanningStep(List<InstrumentationStep> plan, InstrumentationFacts facts, InstrumentationAssemblyInfo[] catalogue)
	{
		if (!facts.IsDynamicCodeSupported)
			return;

		plan.Add(facts.SkipAssemblyScanning
			? new(InstrumentationStepKind.LogAssemblyScanningSkipped)
			: new(InstrumentationStepKind.AddContribInstrumentationViaReflection, Catalogue: catalogue));
	}
}
