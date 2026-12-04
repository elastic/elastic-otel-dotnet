// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

namespace Elastic.OpenTelemetry.Instrumentation;

/// <summary>
/// The actions an <see cref="InstrumentationStep"/> can request.
/// </summary>
internal enum InstrumentationStepKind
{
	AddActivitySource,
	AddMeter,
	AddHostDetector,
	AddProcessRuntimeDetector,
	/// <summary>The contrib instrumentation is present, so the native source is not added.</summary>
	LogContribHttpFound,
	/// <summary>The contrib instrumentation is present, so the native meter is not added.</summary>
	LogContribRuntimeFound,
	/// <summary>A present contrib assembly cannot be registered by assembly scanning on Native AOT.</summary>
	WarnContribNotRegisteredOnNativeAot,
	AddContribInstrumentationViaReflection,
	LogAssemblyScanningSkipped,
	/// <summary>Registered with EDOT's exception enricher rather than through assembly scanning.</summary>
	AddAspNetCoreTraceInstrumentation,
	/// <summary>.NET Framework only.</summary>
	AddAspNetTraceInstrumentation,
	/// <summary>.NET Framework only.</summary>
	ConfigureAspNetHeaderCapture
}
