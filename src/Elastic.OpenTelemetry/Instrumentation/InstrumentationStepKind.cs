// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

namespace Elastic.OpenTelemetry.Instrumentation;

/// <summary>
/// The actions an <see cref="InstrumentationStep"/> can request.
/// </summary>
internal enum InstrumentationStepKind
{
	/// <summary>
	/// Subscribes to an activity source to collect traces.
	/// </summary>
	AddActivitySource,

	/// <summary>
	/// Subscribes to a meter to collect metrics.
	/// </summary>
	AddMeter,

	/// <summary>
	/// Adds host information to the telemetry resource.
	/// </summary>
	AddHostDetector,

	/// <summary>
	/// Adds process runtime information to the telemetry resource.
	/// </summary>
	AddProcessRuntimeDetector,

	/// <summary>
	/// Logs that OpenTelemetry HTTP instrumentation is present, so built-in HTTP telemetry is not registered separately.
	/// </summary>
	LogContribHttpFound,

	/// <summary>
	/// Logs that OpenTelemetry runtime instrumentation is present, so the built-in runtime meter is not added.
	/// </summary>
	LogContribRuntimeFound,

	/// <summary>
	/// Warns that an available instrumentation library cannot be registered automatically with Native AOT.
	/// </summary>
	WarnContribNotRegisteredOnNativeAot,

	/// <summary>
	/// Registers available OpenTelemetry instrumentation and resource detectors using reflection.
	/// </summary>
	AddContribInstrumentationViaReflection,

	/// <summary>
	/// Logs that automatic instrumentation assembly scanning was skipped.
	/// </summary>
	LogAssemblyScanningSkipped,

	/// <summary>
	/// Adds ASP.NET Core tracing with Elastic exception enrichment.
	/// </summary>
	AddAspNetCoreTraceInstrumentation,

	/// <summary>
	/// Adds ASP.NET tracing on .NET Framework.
	/// </summary>
	AddAspNetTraceInstrumentation,

	/// <summary>
	/// Configures request and response header capture, and request body capture, for ASP.NET on .NET Framework.
	/// </summary>
	ConfigureAspNetHttpCapture,

	/// <summary>
	/// Configures request and response header capture, and request body capture, for ASP.NET Core on modern .NET.
	/// </summary>
	ConfigureAspNetCoreHttpCapture
}
