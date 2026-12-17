// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

#if NET
using System.Diagnostics.CodeAnalysis;
#endif
using Elastic.OpenTelemetry.Configuration;

namespace Elastic.OpenTelemetry.Instrumentation;

/// <summary>
/// The environment and options that decide which instrumentation EDOT registers.
/// </summary>
/// <param name="TargetFramework">The framework family of the compiled EDOT assembly.</param>
/// <param name="IsDynamicCodeSupported"><see langword="false"/> when the application runs as Native AOT.</param>
/// <param name="SkipAssemblyScanning">Whether assembly scanning is disabled in configuration.</param>
/// <param name="AssemblyExists">Whether an assembly file is present alongside the application.</param>
internal readonly record struct InstrumentationFacts(
	TargetFrameworkFamily TargetFramework,
	bool IsDynamicCodeSupported,
	bool SkipAssemblyScanning,
	Func<string, bool> AssemblyExists)
{
#if NET
	private const TargetFrameworkFamily CompiledTargetFramework = TargetFrameworkFamily.Net;
#elif NETFRAMEWORK
	private const TargetFrameworkFamily CompiledTargetFramework = TargetFrameworkFamily.NetFramework;
#else
	private const TargetFrameworkFamily CompiledTargetFramework = TargetFrameworkFamily.NetStandard;
#endif

	/// <summary>
	/// Whether the current runtime supports dynamic code. Unlike <see cref="IsDynamicCodeSupported"/>, the analyzers and
	/// the AOT compiler recognise this as a guard for code that requires dynamic code. It does not guard code that
	/// requires unreferenced code, because trimmed applications that are not Native AOT still support dynamic code.
	/// </summary>
#if NET
	[FeatureGuard(typeof(RequiresDynamicCodeAttribute))]
#endif
	internal static bool RuntimeSupportsDynamicCode =>
#if NET
		System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported;
#else
		true;
#endif

	/// <summary>
	/// Reads the facts for the current application.
	/// </summary>
	internal static InstrumentationFacts Current(CompositeElasticOpenTelemetryOptions options) =>
		new(CompiledTargetFramework, RuntimeSupportsDynamicCode, options.SkipInstrumentationAssemblyScanning, AssemblyExistsAlongsideApplication);

	private static bool AssemblyExistsAlongsideApplication(string assemblyName)
	{
		var assemblyLocation = Path.GetDirectoryName(AppContext.BaseDirectory);
		return !string.IsNullOrEmpty(assemblyLocation) && File.Exists(Path.Combine(assemblyLocation, assemblyName));
	}
}
