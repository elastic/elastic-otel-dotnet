// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Collections;
using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Core;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Exporter;

namespace Elastic.OpenTelemetry.Tests.Extensions;

/// <summary>
/// Tests the order of the EDOT defaults pipeline at its own interface: <see cref="SignalBuilder"/> is driven with
/// a <see cref="SignalDefaults{TBuilder}"/> which records what it is asked to do, so nothing here depends on how
/// an upstream provider builder behaves.
/// </summary>
[Collection("CompositeLoggerSingleton")]
public class SignalBuilderPipelineTests
{
	private const string ResourceDefaults = "resource-defaults";
	private const string OtlpExporterOptions = "otlp-exporter-options";
	private const string SignalSpecificDefaults = "signal-defaults";
	private const string UserCallback = "user-callback";
	private const string OtlpExporter = "otlp-exporter";

	[Fact]
	public void Pipeline_AppliesTheSteps_InOrder()
	{
		var signal = new RecordingSignal();

		Run(signal, new ElasticOpenTelemetryOptions { SkipOtlpExporter = false });

		Assert.Equal(new[] { ResourceDefaults, OtlpExporterOptions, SignalSpecificDefaults, UserCallback, OtlpExporter }, signal.Steps);
	}

	[Fact]
	public void Pipeline_SkipsTheOtlpExporter_WhenTheOptionIsSet()
	{
		var signal = new RecordingSignal();

		Run(signal, new ElasticOpenTelemetryOptions { SkipOtlpExporter = true });

		Assert.Equal(new[] { ResourceDefaults, OtlpExporterOptions, SignalSpecificDefaults, UserCallback }, signal.Steps);
	}

	[Fact]
	public void Pipeline_LeavesTheOtlpExporterToTheCaller_WhenDeferred()
	{
		var signal = new RecordingSignal();

		Run(signal, new ElasticOpenTelemetryOptions { SkipOtlpExporter = false }, deferAddOtlpExporter: true);

		Assert.Equal(new[] { ResourceDefaults, OtlpExporterOptions, SignalSpecificDefaults, UserCallback }, signal.Steps);
	}

	[Fact]
	public void Pipeline_OnASecondBuilderForTheSameServiceCollection_OnlyInvokesTheUserCallback()
	{
		var signal = new RecordingSignal();
		var options = new ElasticOpenTelemetryOptions { SkipOtlpExporter = false };

		Run(signal, options);
		signal.Steps.Clear();

		// A new builder instance, as handed out by the hosting APIs, registering into the same service collection.
		Run(signal, options);

		Assert.Equal(new[] { UserCallback }, signal.Steps);
	}

	[Fact]
	public void Pipeline_OnAnotherServiceCollection_AppliesEverythingAgain()
	{
		var options = new ElasticOpenTelemetryOptions { SkipOtlpExporter = false };
		var first = new RecordingSignal();
		var second = new RecordingSignal();

		Run(first, options);
		Run(second, options);

		Assert.Equal(first.Steps, second.Steps);
		Assert.Contains(OtlpExporter, second.Steps);
	}

	/// <summary>
	/// The "already applied" marker only records defaults which were applied. A step which throws must not leave the
	/// marker set, otherwise every later call silently skips the defaults.
	/// </summary>
	[Theory]
	[InlineData(ResourceDefaults)]
	[InlineData(SignalSpecificDefaults)]
	public void Pipeline_WhenADefaultsStepThrows_AppliesTheDefaultsOnTheNextCall(string failingStep)
	{
		var signal = new RecordingSignal { ThrowOnceAtStep = failingStep };
		var options = new ElasticOpenTelemetryOptions { SkipOtlpExporter = false };

		Assert.Throws<InvalidOperationException>(() => Run(signal, options));
		signal.Steps.Clear();

		Run(signal, options);

		Assert.Contains(ResourceDefaults, signal.Steps);
		Assert.Contains(SignalSpecificDefaults, signal.Steps);
		Assert.Equal(new[] { UserCallback, OtlpExporter }, signal.Steps.SkipWhile(s => s != SignalSpecificDefaults).Skip(1));
	}

	[Fact]
	public void Pipeline_WhenTheOtlpExporterThrows_AddsTheOtlpExporterOnTheNextCall()
	{
		var signal = new RecordingSignal { ThrowOnceAtStep = OtlpExporter };
		var options = new ElasticOpenTelemetryOptions { SkipOtlpExporter = false };

		Assert.Throws<InvalidOperationException>(() => Run(signal, options));
		signal.Steps.Clear();

		Run(signal, options);

		// The defaults were applied by the first call and stay applied. Only the exporter is retried.
		Assert.Equal(new[] { UserCallback, OtlpExporter }, signal.Steps);
	}

	[Fact]
	public void Pipeline_DoesNothing_WhenTheSignalIsDisabled()
	{
		var signal = new RecordingSignal();
		var options = new CompositeElasticOpenTelemetryOptions(new Hashtable
		{
			{ "OTEL_DOTNET_AUTO_TRACES_INSTRUMENTATION_ENABLED", "false" }
		});

		Run(signal, options);

		Assert.Empty(signal.Steps);
	}

	private static void Run(RecordingSignal signal, ElasticOpenTelemetryOptions options, bool deferAddOtlpExporter = false) =>
		Run(signal, new CompositeElasticOpenTelemetryOptions(options), deferAddOtlpExporter);

	private static void Run(RecordingSignal signal, CompositeElasticOpenTelemetryOptions options, bool deferAddOtlpExporter = false)
	{
		var builderOptions = new BuilderOptions<TracerProviderBuilder>
		{
			UserProvidedConfigureBuilder = _ => signal.Record(UserCallback),
			DeferAddOtlpExporter = deferAddOtlpExporter
		};

		// The recording signal never touches the builder, so it only serves as the identity of "a builder instance".
		SignalBuilder.WithElasticDefaults(Sdk.CreateTracerProviderBuilder(), signal, options, null, null, builderOptions);
	}

	/// <summary>
	/// A signal which records the steps of the pipeline rather than performing them.
	/// </summary>
	private sealed class RecordingSignal : SignalDefaults<TracerProviderBuilder>
	{
		private readonly ServiceCollection _services = [];
		private bool _otlpExporterOptionsRecorded;

		public List<string> Steps { get; } = [];

		/// <summary>The step which throws, the next time it is reached.</summary>
		public string? ThrowOnceAtStep { get; set; }

		internal override Signals Signal => Signals.Traces;

		public void Record(string step)
		{
			if (step == ThrowOnceAtStep)
			{
				ThrowOnceAtStep = null;
				throw new InvalidOperationException($"Simulated failure in the {step} step.");
			}

			// The pipeline registers the options itself, so we record them at the first step which can observe them.
			if (!_otlpExporterOptionsRecorded && _services.Any(d => d.ServiceType == typeof(IConfigureOptions<OtlpExporterOptions>)))
			{
				_otlpExporterOptionsRecorded = true;
				Steps.Add(OtlpExporterOptions);
			}

			Steps.Add(step);
		}

		internal override void WithSignal(IOpenTelemetryBuilder builder, Action<TracerProviderBuilder> configure) =>
			throw new NotSupportedException("Not used by the signal pipeline.");

		internal override void ConfigureServices(TracerProviderBuilder builder, Action<IServiceCollection> configure) => configure(_services);

		internal override void ConfigureResource(TracerProviderBuilder builder, BuilderState builderState, IServiceCollection? services) =>
			Record(ResourceDefaults);

		internal override void ConfigureSignal(BuilderContext<TracerProviderBuilder> context) => Record(SignalSpecificDefaults);

		internal override void AddOtlpExporter(TracerProviderBuilder builder) => Record(OtlpExporter);
	}
}
