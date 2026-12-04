// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Core;
using Elastic.OpenTelemetry.Diagnostics;
using Elastic.OpenTelemetry.Instrumentation;
using Elastic.OpenTelemetry.Resources;
using Microsoft.Extensions.DependencyInjection;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace OpenTelemetry.Resources;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Provides extension methods on the <see cref="ResourceBuilder"/> used to register
/// the Elastic Distribution of OpenTelemetry (EDOT) .NET defaults.
/// </summary>
internal static class ResourceBuilderExtensions
{
	/// <summary>
	/// Used to track the number of times any variation of `WithElasticDefaults` is invoked by consuming
	/// code across all <see cref="ResourceBuilder"/> instances. This allows us to warn about potenital
	/// misconfigurations.
	/// </summary>
	private static int WithElasticDefaultsCallCount;

	internal static ResourceBuilder WithElasticDefaults(this ResourceBuilder builder, BuilderState builderState, IServiceCollection? services) =>
		WithElasticDefaults(builder, builderState.Components, services);

	internal static ResourceBuilder WithElasticDefaults(this ResourceBuilder builder, ElasticOpenTelemetryComponents components, IServiceCollection? services)
	{
		var callCount = Interlocked.Increment(ref WithElasticDefaultsCallCount);

		components.Logger.LogWithElasticDefaultsCallCount(callCount, nameof(ResourceBuilder));

		return builder.WithElasticDefaultsCore(components, services, ConfigureBuilder);
	}

	private static void ConfigureBuilder(ResourceBuilder builder, BuilderState builderState)
	{
		var plan = InstrumentationPlanner.PlanResources(InstrumentationFacts.Current(builderState.Components.Options));
		InstrumentationPlanApplier.Apply(builder, plan, builderState);
	}
}
