// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;

namespace Elastic.OpenTelemetry.Core;

/// <summary>
/// One signal's contribution to the defaults pipeline owned by <see cref="SignalBuilder"/>.
/// </summary>
/// <remarks>
/// The non-generic base lets the <see cref="IOpenTelemetryBuilder"/> path treat signals uniformly, even though each
/// signal has an unrelated upstream provider builder type.
/// </remarks>
internal abstract class SignalDefaults
{
	private int _withElasticDefaultsCallCount;

	internal abstract Signals Signal { get; }

	/// <summary>
	/// Counts requests for the defaults across all provider builder instances of this signal, to warn about
	/// potential misconfiguration.
	/// </summary>
	internal int IncrementWithElasticDefaultsCallCount() => Interlocked.Increment(ref _withElasticDefaultsCallCount);

	/// <summary>
	/// Runs the pipeline for this signal on the provider builder exposed by an <see cref="IOpenTelemetryBuilder"/>.
	/// </summary>
	internal abstract void ApplyTo(BuilderContext<IOpenTelemetryBuilder> context, bool deferAddOtlpExporter);

	/// <summary>
	/// Adds the OTLP exporter when <see cref="ApplyTo"/> deferred it.
	/// </summary>
	internal abstract void AddDeferredOtlpExporterTo(BuilderContext<IOpenTelemetryBuilder> context, string builderName);
}

/// <summary>
/// <inheritdoc cref="SignalDefaults"/>
/// </summary>
/// <remarks>
/// The upstream tracer, meter and logger provider builders share no interface, so each signal adapts the few builder
/// operations the pipeline needs and supplies the one step that differs per signal, <see cref="ConfigureSignal"/>.
/// </remarks>
/// <typeparam name="TBuilder">The upstream provider builder type for the signal.</typeparam>
internal abstract class SignalDefaults<TBuilder> : SignalDefaults where TBuilder : class
{
	internal abstract void WithSignal(IOpenTelemetryBuilder builder, Action<TBuilder> configure);

	/// <summary>
	/// Must invoke <paramref name="configure"/> synchronously with the <see cref="IServiceCollection"/> the builder registers into.
	/// </summary>
	internal abstract void ConfigureServices(TBuilder builder, Action<IServiceCollection> configure);

	internal abstract void ConfigureResource(TBuilder builder, BuilderState builderState, IServiceCollection? services);

	internal abstract void AddOtlpExporter(TBuilder builder);

	/// <summary>
	/// The signal-specific step, run after the resource defaults and OTLP exporter options and before the user callback.
	/// </summary>
	internal abstract void ConfigureSignal(BuilderContext<TBuilder> context);

	/// <inheritdoc />
	internal sealed override void ApplyTo(BuilderContext<IOpenTelemetryBuilder> context, bool deferAddOtlpExporter)
	{
		var components = context.BuilderState.Components;
		var services = context.Services;

		var builderOptions = new BuilderOptions<TBuilder>
		{
			DeferAddOtlpExporter = deferAddOtlpExporter,
			SkipLogCallerInfo = context.BuilderOptions.SkipLogCallerInfo
		};

		WithSignal(context.Builder, builder =>
			SignalBuilder.WithElasticDefaults(builder, this, components.Options, components, services, builderOptions));
	}

	/// <inheritdoc />
	internal sealed override void AddDeferredOtlpExporterTo(BuilderContext<IOpenTelemetryBuilder> context, string builderName) =>
		SignalBuilder.AddDeferredOtlpExporter(this, context, builderName);
}
