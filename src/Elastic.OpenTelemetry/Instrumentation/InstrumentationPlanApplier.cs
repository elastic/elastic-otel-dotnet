// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Elastic.OpenTelemetry.Core;
using Elastic.OpenTelemetry.Diagnostics;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Elastic.OpenTelemetry.Instrumentation;

/// <summary>
/// Applies the ordered steps from <see cref="InstrumentationPlanner"/> to an OpenTelemetry builder.
/// </summary>
internal static class InstrumentationPlanApplier
{
	[UnconditionalSuppressMessage("ReflectionAnalysis", "IL2026", Justification = "Reflection registration is guarded by " +
		"InstrumentationFacts.RuntimeSupportsDynamicCode (RuntimeFeature.IsDynamicCodeSupported on .NET).")]
	internal static void Apply<T>(T builder, ReadOnlySpan<InstrumentationStep> plan, BuilderState builderState) where T : class
	{
		var logger = builderState.Components.Logger;
		var builderInstanceId = builderState.InstanceIdentifier;

		foreach (var step in plan)
		{
			switch (step.Kind)
			{
				case InstrumentationStepKind.AddActivitySource when builder is TracerProviderBuilder tracer:
					ElasticTracerProviderBuilderExtensions.AddActivitySourceWithLogging(tracer, logger, step.Name!, builderInstanceId);
					break;
				case InstrumentationStepKind.AddMeter when builder is MeterProviderBuilder meter:
					meter.AddMeter(step.Name!);
					logger.LogMeterAdded(step.Name!, builderInstanceId);
					break;
				case InstrumentationStepKind.AddHostDetector when builder is ResourceBuilder resource:
					resource.AddHostDetector();
					logger.LogResourceDetectorAdded("HostDetector", builderInstanceId);
					break;
				case InstrumentationStepKind.AddProcessRuntimeDetector when builder is ResourceBuilder resource:
					resource.AddProcessRuntimeDetector();
					logger.LogResourceDetectorAdded("ProcessRuntimeDetector", builderInstanceId);
					break;
				case InstrumentationStepKind.LogContribHttpFound when SignalName(builder) is { } signal:
					logger.LogHttpInstrumentationFound(signal, builder.GetType().FullName ?? builder.GetType().Name, builderInstanceId);
					break;
				case InstrumentationStepKind.LogContribRuntimeFound when builder is MeterProviderBuilder:
					logger.LogRuntimeInstrumentationFound();
					break;
				case InstrumentationStepKind.WarnContribNotRegisteredOnNativeAot when SignalName(builder) is { } signal:
					logger.LogContribInstrumentationNotRegisteredOnNativeAot(step.ContribAssembly!, signal, step.Name!);
					break;
				case InstrumentationStepKind.LogAssemblyScanningSkipped:
					logger.LogSkippingAssemblyScanning(builder.GetType().Name, builderInstanceId);
					break;
				case InstrumentationStepKind.AddContribInstrumentationViaReflection:
					// The planner's facts are not visible to the trimmer, so the runtime feature is checked again before code that is not trim-safe runs.
					if (InstrumentationFacts.RuntimeSupportsDynamicCode)
						AddContribInstrumentationViaReflection(builder, logger, step.Catalogue, builderInstanceId);
					break;
				case InstrumentationStepKind.AddAspNetCoreTraceInstrumentation when builder is TracerProviderBuilder tracer:
					AspNetInstrumentation.AddAspNetCore(tracer, builderState);
					break;
#if NET
				case InstrumentationStepKind.ConfigureAspNetCoreHeaderCapture when builder is TracerProviderBuilder tracer:
					AspNetInstrumentation.ConfigureAspNetCoreHeaderCapture(tracer, builderState);
					break;
#endif
#if NETFRAMEWORK
				case InstrumentationStepKind.AddAspNetTraceInstrumentation when builder is TracerProviderBuilder tracer:
					AspNetInstrumentation.AddAspNet(tracer, builderState);
					break;
				case InstrumentationStepKind.ConfigureAspNetHeaderCapture when builder is TracerProviderBuilder tracer:
					AspNetInstrumentation.ConfigureHeaderCapture(tracer, builderState);
					break;
#endif
				default:
					// The planner only emits steps that match the builder type, so reaching here is a programming error.
					Debug.Fail($"Step '{step.Kind}' does not apply to {builder.GetType().Name}.");
					break;
			}
		}
	}

	private static string? SignalName<T>(T builder) => builder switch
	{
		TracerProviderBuilder => "trace",
		MeterProviderBuilder => "metric",
		_ => null
	};

	[RequiresUnreferencedCode("Accesses assemblies and methods dynamically using reflection. This is by design and cannot be made trim compatible.")]
	private static void AddContribInstrumentationViaReflection<T>(T builder, ILogger logger, ReadOnlySpan<InstrumentationAssemblyInfo> assemblyInfos, string builderInstanceId)
		where T : class
	{
		var builderTypeName = builder.GetType().Name;

		foreach (var assemblyInfo in assemblyInfos)
		{
			try
			{
				var type = Type.GetType($"{assemblyInfo.FullyQualifiedType}, {assemblyInfo.AssemblyName}");

				if (type is null)
				{
					logger.LogUnableToFindType(assemblyInfo.FullyQualifiedType, assemblyInfo.AssemblyName);
					continue;
				}

				var methodInfo = type.GetMethod(assemblyInfo.InstrumentationMethod, BindingFlags.Static | BindingFlags.Public,
					Type.DefaultBinder, [typeof(T)], null);

				if (methodInfo is null)
				{
					logger.LogUnableToFindMethodWarning(assemblyInfo.FullyQualifiedType, assemblyInfo.InstrumentationMethod,
						assemblyInfo.AssemblyName);
					continue;
				}

				methodInfo.Invoke(null, [builder]);

				if (builderTypeName.StartsWith("ResourceBuilder"))
					logger.LogAddedResourceDetectorViaReflection(assemblyInfo.Name, builderTypeName, builderInstanceId);
				else
					logger.LogAddedInstrumentationViaReflection(assemblyInfo.Name, builderTypeName, builderInstanceId);
			}
			catch (Exception ex)
			{
				logger.LogError(new EventId(503, "DynamicInstrumentaionFailed"), ex, "Failed to dynamically enable " +
					"{InstrumentationName} on {Provider}.", assemblyInfo.Name, builderTypeName);
			}
		}
	}
}
