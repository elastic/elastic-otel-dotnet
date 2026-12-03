// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Core.Diagnostics;
using Elastic.OpenTelemetry.Diagnostics;
using Elastic.OpenTelemetry.Exporters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Elastic.OpenTelemetry.Core;

/// <summary>
/// Owns the pipeline which applies EDOT defaults to the OpenTelemetry SDK builders.
/// </summary>
/// <remarks>
/// <para>
///   The order in which defaults are applied to a signal provider builder is defined only in
///   <see cref="ApplySignalDefaults"/>: resource defaults, OTLP exporter options, signal-specific defaults
///   (<see cref="SignalDefaults{TBuilder}.ConfigureSignal"/>), the user callback, then the OTLP exporter.
/// </para>
/// <para>
///   An <see cref="IOpenTelemetryBuilder"/> (and so <c>AddElasticOpenTelemetry</c>) registers the OTLP exporter options
///   once for all signals and runs the pipeline per enabled signal. When it has its own user callback, the exporter step
///   is deferred until that callback has run (see <see cref="ApplyOpenTelemetryBuilderDefaults"/>).
/// </para>
/// <para>
///   Repeated application is detected per builder instance by <see cref="ConfigureOnce"/>, and per
///   <see cref="IServiceCollection"/> by <see cref="SignalRegistrations"/>, because the hosting APIs return a new builder
///   instance on every call.
/// </para>
/// </remarks>
internal static class SignalBuilder
{
#pragma warning disable IDE0028 // Simplify collection initialization
	private static readonly ConditionalWeakTable<object, BuilderState> BuilderStateTable = new();
#pragma warning restore IDE0028 // Simplify collection initialization

	// Serializes configuration of one builder instance only (the check-then-add on BuilderStateTable). It is deliberately
	// not global: configuration runs bootstrap and user callbacks while it is held, and a global lock would let unrelated
	// builders, or runtime callbacks such as DiagnosticListener discovery, form lock-order cycles through it.
	// Lock hierarchy: this per-builder lock may take ElasticOpenTelemetry.Lock, which must remain a leaf.
#pragma warning disable IDE0028 // Simplify collection initialization
	private static readonly ConditionalWeakTable<object, Lock> BuilderLocks = new();
#pragma warning restore IDE0028 // Simplify collection initialization

	private static Lock GetBuilderLock(object builder) => BuilderLocks.GetValue(builder, static _ => new Lock());

	/// <summary>
	/// Used to track the number of times any variation of `WithElasticDefaults` is invoked by consuming
	/// code across all <see cref="IOpenTelemetryBuilder"/> instances. This allows us to warn about potential
	/// misconfigurations.
	/// </summary>
	private static int OpenTelemetryBuilderWithElasticDefaultsCallCount;

	/// <summary>
	/// Returns the most relevant <see cref="ILogger"/> for builder extension methods to use.
	/// </summary>
	internal static ILogger GetLogger(
		ElasticOpenTelemetryComponents? components,
		CompositeElasticOpenTelemetryOptions? options,
		IServiceCollection? services)
	{
		if (components?.Logger is not null)
			return components.Logger;

		// Prefer the logger of any components that bootstrap will adopt. Creating a pre-activation
		// logger here would leave it orphaned once bootstrap resolves to those components.
		if (ElasticOpenTelemetry.TryGetExistingComponents(options, services, out var existingComponents))
			return existingComponents.Logger;

		return CompositeLogger.GetOrCreate(options);
	}

	/// <summary>
	/// Returns the most relevant <see cref="ILogger"/> for builder extension methods to use.
	/// </summary>
	internal static ILogger GetLogger<T>(
		T builder,
		ElasticOpenTelemetryComponents? components,
		CompositeElasticOpenTelemetryOptions? options,
		IServiceCollection? services,
		BuilderState? builderState) where T : class
	{
		if (builderState is not null)
			return builderState.Components.Logger;

		if (BuilderStateTable.TryGetValue(builder, out builderState))
			return builderState.Components.Logger;

		return GetLogger(components, options, services);
	}

	/// <summary>
	/// Applies the EDOT defaults for one signal to its provider builder.
	/// </summary>
	internal static TBuilder WithElasticDefaults<TBuilder>(
		TBuilder builder,
		SignalDefaults<TBuilder> signal,
		CompositeElasticOpenTelemetryOptions? options,
		ElasticOpenTelemetryComponents? components,
		IServiceCollection? services,
		in BuilderOptions<TBuilder> builderOptions) where TBuilder : class
	{
		var callCount = signal.IncrementWithElasticDefaultsCallCount();
		var builderTypeName = typeof(TBuilder).Name;

		// We don't capture the stack trace here as we'll have that logged deeper in the call stack if needed.
		if (BootstrapLogger.IsEnabled)
		{
			BootstrapLogger.Log($"{nameof(SignalBuilder)}.{nameof(WithElasticDefaults)}<{builderTypeName}> invoked on builder with object hash '{RuntimeHelpers.GetHashCode(builder)}'." +
				$" Invokation count: {callCount}.");

			if (options is null)
			{
				BootstrapLogger.Log($"Invoked with `null` {nameof(CompositeElasticOpenTelemetryOptions)} instance.");
			}
			else
			{
				BootstrapLogger.Log($"Invoked with `{nameof(CompositeElasticOpenTelemetryOptions)}` instance '{options.InstanceId}'.");
			}

			if (components is null)
			{
				BootstrapLogger.Log($"Invoked with `null` {nameof(ElasticOpenTelemetryComponents)} instance.");
			}
			else
			{
				BootstrapLogger.Log($"Invoked with `{nameof(ElasticOpenTelemetryComponents)}` instance '{components.InstanceId}'.");
			}

			BootstrapLogger.Log($"Param `services` is {(services is null ? "`null`" : "not `null`")}");
			BootstrapLogger.LogBuilderOptions(builderOptions, nameof(SignalBuilder), $"{nameof(WithElasticDefaults)}<{builderTypeName}>");
		}

		var logger = GetLogger(builder, components, options, services, null);
		logger.LogCallerInfo(builderOptions);

		if (callCount > 1)
		{
			logger.LogMultipleWithElasticDefaultsCallsWarning(callCount, builderTypeName);
		}
		else
		{
			logger.LogWithElasticDefaultsCallCount(callCount, builderTypeName);
		}

		return ConfigureOnce(builder, options, components, services, builderOptions, context => ApplySignalDefaults(signal, context));
	}

	/// <summary>
	/// The single definition of the order in which EDOT defaults are applied to a signal provider builder.
	/// </summary>
	private static void ApplySignalDefaults<TBuilder>(SignalDefaults<TBuilder> signal, BuilderContext<TBuilder> context)
		where TBuilder : class
	{
		var builder = context.Builder;
		var builderState = context.BuilderState;
		var builderInstanceId = builderState.InstanceIdentifier;
		var components = builderState.Components;
		var logger = components.Logger;
		var signalName = signal.Signal.ToString();

		// FullName may return null so we fallback to Name when required.
		var builderName = builder.GetType().FullName ?? builder.GetType().Name;

		// The provider is built from one `IServiceCollection`, the builder's own when standalone or the application's when
		// hosted, so ask the builder for it. This relies on the upstream `ConfigureServices` invoking the callback
		// synchronously; if it ever defers, `registeredServices` stays null and the defaults would be applied on every call.
		IServiceCollection? registeredServices = null;
		signal.ConfigureServices(builder, s => registeredServices = s);

		if (registeredServices is null)
			logger.LogWarning("The {ProviderBuilderType} (instance:{BuilderInstanceId}) did not expose its `IServiceCollection` " +
				"synchronously. Repeated registrations of the {Signal} defaults cannot be detected.", builderName, builderInstanceId, signalName);

		var registrations = registeredServices is null ? null : SignalRegistrations.GetOrAdd(registeredServices);

		// A hosted builder is a new instance on every call, so `ConfigureOnce` cannot detect a repeat.
		var applyDefaults = registrations is null || registrations.TryClaimDefaults(signal.Signal);

		if (applyDefaults)
		{
			logger.LogConfiguringBuilder(builderName, builderInstanceId);

			try
			{
				signal.ConfigureResource(builder, builderState, context.Services);

				if (registeredServices is not null)
					ConfigureOtlpExporterOptions(registeredServices, logger, signalName.ToLowerInvariant());

				signal.ConfigureSignal(context);
			}
			catch
			{
				// Withdraw the claim so a retry isn't silently skipped. Completed steps are not undone.
				registrations?.ReleaseDefaults(signal.Signal);
				throw;
			}
		}
		else
		{
			logger.LogDebug("EDOT defaults for {Signal} have already been applied to the `IServiceCollection` used by " +
				"the {ProviderBuilderType} (instance:{BuilderInstanceId}). They will not be applied again.",
				signalName, builderName, builderInstanceId);
		}

		// Runs even when an earlier call applied the defaults, so the consumer's configuration is never dropped.
		var userProvidedConfigureBuilder = context.BuilderOptions.UserProvidedConfigureBuilder;
		if (userProvidedConfigureBuilder is not null)
		{
			userProvidedConfigureBuilder(builder);
			logger.LogInvokedConfigureAction(builderName, builderInstanceId);
		}

		if (context.BuilderOptions.DeferAddOtlpExporter)
		{
			logger.LogDeferredOtlpExporter(builderName, builderInstanceId);
		}
		else if (ShouldAddOtlpExporter(signal.Signal, components, registrations, builderName, builderInstanceId))
		{
			AddOtlpExporter(signal, registrations, () => signal.AddOtlpExporter(builder));
			logger.LogAddedOtlpExporter(signalName, builderName, builderInstanceId);
		}

		if (applyDefaults)
			logger.LogConfiguredSignalProvider(signalName, builderName, builderInstanceId);
	}

	/// <summary>
	/// Applies the EDOT defaults for every enabled signal via the <see cref="IOpenTelemetryBuilder"/>.
	/// </summary>
	internal static IOpenTelemetryBuilder WithElasticDefaults(
		IOpenTelemetryBuilder builder,
		CompositeElasticOpenTelemetryOptions options,
		in BuilderOptions<IOpenTelemetryBuilder> builderOptions,
		SignalDefaults[] signals)
	{
		var callCount = Interlocked.Increment(ref OpenTelemetryBuilderWithElasticDefaultsCallCount);

		// We don't capture the stack trace here as we'll have that logged deeper in the call stack if needed.
		if (BootstrapLogger.IsEnabled)
		{
			BootstrapLogger.Log($"{nameof(SignalBuilder)}.{nameof(WithElasticDefaults)}<{nameof(IOpenTelemetryBuilder)}> invoked " +
				$"on builder with object hash '{RuntimeHelpers.GetHashCode(builder)}'. Invokation count: {callCount}." +
				$"{Environment.NewLine}    Invoked with `{nameof(CompositeElasticOpenTelemetryOptions)}` instance '{options.InstanceId}'.");
			BootstrapLogger.LogBuilderOptions(builderOptions, nameof(SignalBuilder), $"{nameof(WithElasticDefaults)}<{nameof(IOpenTelemetryBuilder)}>");
		}

		// FullName may return null so we fallback to Name when required.
		var providerBuilderName = builder.GetType().FullName ?? builder.GetType().Name;

		var logger = GetLogger(builder, null, options, builder.Services, null);
		logger.LogCallerInfo(builderOptions);

		// The signals share one `IServiceCollection`, so the options are registered once for all of them, ahead of the
		// per-signal pipelines.
		ConfigureOtlpExporterOptions(builder.Services, logger, "all signals");

		if (callCount > 1)
		{
			logger.LogMultipleWithElasticDefaultsCallsWarning(callCount, providerBuilderName);
		}

		// If for some reason `WithElasticDefaults` is invoked with the `Signals` option set to
		// none, we skip bootstrapping entirely. We log this as a warning since it's best to
		// simply not call `WithElasticDefaults` in this scenario and it may indicate a misconfiguration.
		if (options.Signals == Signals.None)
		{
			logger.LogSkippingBootstrapWarning();
			return builder;
		}

		return ConfigureOnce(builder, options, null, builder.Services, builderOptions, context => ApplyOpenTelemetryBuilderDefaults(context, signals));
	}

	/// <summary>
	/// Runs the signal pipeline for each enabled signal. When the consumer provided a callback, the exporter step of each
	/// pipeline is deferred until that callback has run, so the OTLP exporters are added last.
	/// </summary>
	private static void ApplyOpenTelemetryBuilderDefaults(BuilderContext<IOpenTelemetryBuilder> context, SignalDefaults[] signals)
	{
		var builder = context.Builder;
		var builderState = context.BuilderState;
		var components = builderState.Components;
		var logger = components.Logger;
		var enabledSignals = components.Options.Signals;
		var userProvidedConfigureBuilder = context.BuilderOptions.UserProvidedConfigureBuilder;

		foreach (var signal in signals)
		{
			if (enabledSignals.HasFlagFast(signal.Signal))
			{
				signal.ApplyTo(context, deferAddOtlpExporter: userProvidedConfigureBuilder is not null);
			}
			else
			{
				logger.LogSignalDisabled(signal.Signal.ToString().ToLower(), nameof(IOpenTelemetryBuilder), builderState.InstanceIdentifier);
			}
		}

		if (userProvidedConfigureBuilder is null)
			return;

		// FullName may return null so we fallback to Name when required.
		var builderName = builder.GetType().FullName ?? builder.GetType().Name;

		// Run the user-provided builder configuration after the EDOT defaults have been applied.
		userProvidedConfigureBuilder(builder);
		logger.LogInvokedConfigureAction(builderName, builderState.InstanceIdentifier);

		// Add the OTLP exporters (if enabled) after the user-provided configuration.
		foreach (var signal in signals)
		{
			// NOTE: We don't log signal disabled here since that will already have been logged above.
			if (enabledSignals.HasFlagFast(signal.Signal))
				signal.AddDeferredOtlpExporterTo(context, builderName);
		}
	}

	/// <summary>
	/// Completes the exporter step for a caller which deferred it.
	/// </summary>
	internal static void AddDeferredOtlpExporter<TBuilder>(
		SignalDefaults<TBuilder> signal,
		BuilderContext<IOpenTelemetryBuilder> context,
		string builderName) where TBuilder : class
	{
		var builderState = context.BuilderState;
		var components = builderState.Components;
		var registrations = SignalRegistrations.GetOrAdd(context.Builder.Services);

		if (!ShouldAddOtlpExporter(signal.Signal, components, registrations, builderName, builderState.InstanceIdentifier))
			return;

		AddOtlpExporter(signal, registrations, () => signal.WithSignal(context.Builder, signal.AddOtlpExporter));
		components.Logger.LogAddedOtlpExporter(signal.Signal.ToString(), builderName, builderState.InstanceIdentifier);
	}

	/// <summary>
	/// Adds the exporter after <see cref="ShouldAddOtlpExporter"/> claimed it, withdrawing the claim if that fails.
	/// </summary>
	private static void AddOtlpExporter(SignalDefaults signal, SignalRegistrations? registrations, Action add)
	{
		try
		{
			add();
		}
		catch
		{
			registrations?.ReleaseOtlpExporter(signal.Signal);
			throw;
		}
	}

	/// <summary>
	/// Decides whether to add the OTLP exporter for a signal. When <see langword="true"/>, the caller must add it
	/// via <see cref="AddOtlpExporter"/>.
	/// </summary>
	private static bool ShouldAddOtlpExporter(
		Signals signal,
		ElasticOpenTelemetryComponents components,
		SignalRegistrations? registrations,
		string builderName,
		string builderInstanceId)
	{
		var logger = components.Logger;
		var signalName = signal.ToString();

		if (components.Options.SkipOtlpExporter)
		{
			logger.LogSkippedOtlpExporter(signalName, builderName, builderInstanceId);
			return false;
		}

		if (registrations is not null && !registrations.TryClaimOtlpExporter(signal))
		{
			logger.LogDebug("The OTLP exporter for {Signal} has already been added to the `IServiceCollection` used by " +
				"the {ProviderBuilderType} (instance:{BuilderInstanceId}). It will not be added again.",
				signalName, builderName, builderInstanceId);
			return false;
		}

		return true;
	}

	/// <summary>
	/// Registers the EDOT defaults for <see cref="OtlpExporterOptions"/> once per service collection.
	/// </summary>
	private static void ConfigureOtlpExporterOptions(IServiceCollection services, ILogger logger, string signals)
	{
		var registrations = SignalRegistrations.GetOrAdd(services);

		if (!registrations.TryClaimOtlpExporterOptions())
			return;

		try
		{
			services.Configure<OtlpExporterOptions>(OtlpExporterDefaults.OtlpExporterOptions);
		}
		catch
		{
			registrations.ReleaseOtlpExporterOptions();
			throw;
		}

		logger.LogConfiguredOtlpExporterOptions(signals);
	}

	/// <summary>
	/// Bootstraps EDOT for the <paramref name="builder"/> and invokes <paramref name="configureBuilder"/>, unless
	/// this instance of the builder has already been configured.
	/// </summary>
	/// <remarks>
	/// This handles scenarios where we don't yet have a builder state and context.
	/// </remarks>
	internal static T ConfigureOnce<T>(
		T builder,
		CompositeElasticOpenTelemetryOptions? options,
		ElasticOpenTelemetryComponents? components,
		IServiceCollection? services,
		in BuilderOptions<T> builderOptions,
		Action<BuilderContext<T>> configureBuilder) where T : class
	{
		// FullName may return null so we fallback to Name when required.
		var providerBuilderName = builder.GetType().FullName ?? builder.GetType().Name;

		// The options this call was given, before any fallback to the defaults. A call which gave none cannot differ.
		var providedOptions = options;
		var userProvidedConfigureBuilder = builderOptions.UserProvidedConfigureBuilder;

		if (BuilderStateTable.TryGetValue(builder, out var existingBuilderState))
		{
			return HandleExistingBuilderState(builder, providerBuilderName, existingBuilderState, providedOptions, userProvidedConfigureBuilder);
		}

		var logger = GetLogger(components, options, services);
		var builderInstanceId = Guid.NewGuid().ToString(); // Used in logging to track duplicate calls to the same builder

		// When dealing with a signal specific builder, we need to check if that signal is enabled.
		// If not, we can log and return early.
		if (builder is not IOpenTelemetryBuilder && builder is not ResourceBuilder)
		{
			var configuredSignals = components?.Options.Signals ?? options?.Signals ?? Signals.All;

			var signal = Signals.None;
			switch (builder)
			{
				case TracerProviderBuilder:
					signal = Signals.Traces;
					break;
				case MeterProviderBuilder:
					signal = Signals.Metrics;
					break;
				case LoggerProviderBuilder:
					signal = Signals.Logs;
					break;
			}

			if (configuredSignals.HasFlagFast(signal) is false)
			{
				logger.LogSignalDisabled(signal.ToString().ToLower(), providerBuilderName, builderInstanceId);
				return builder;
			}
		}

		ElasticOpenTelemetryComponents? newlyConfiguredComponents = null;

		// This should not be a hot path, so locking here is reasonable.
		using (var scope = GetBuilderLock(builder).EnterScope())
		{
			// Double check after acquiring the lock.
			if (BuilderStateTable.TryGetValue(builder, out existingBuilderState))
			{
				return HandleExistingBuilderState(builder, providerBuilderName, existingBuilderState, providedOptions, userProvidedConfigureBuilder);
			}

			logger.LogNoExistingComponents(providerBuilderName, builderInstanceId);

			options ??= CompositeElasticOpenTelemetryOptions.DefaultOptions;

			// This will check for any existing components on the IServiceCollection and reuse them if found.
			// It would also attempt to used a shared components instance if available.
			// If neither are available, it will create a new instance.
			components = ElasticOpenTelemetry.Bootstrap(options, services);
			var builderState = new BuilderState(components, builderInstanceId);

			// Bootstrap reuses the components an earlier call registered, so the first call's options are in use.
			WarnIfOptionsDiffer(components, providedOptions, providerBuilderName, builderInstanceId);

			// We will have flushed the deferred logger at this point so we can now use the final logger.
			logger = components.Logger;

			LoadedAssemblyLogHelper.Subscribe(components.Logger);

			var builderContext = new BuilderContext<T>
			{
				Builder = builder,
				BuilderState = builderState,
				BuilderOptions = builderOptions,
				Services = services
			};

			configureBuilder(builderContext);

			components.Logger.LogStoringBuilderState(providerBuilderName, builderInstanceId);
			BuilderStateTable.Add(builder, builderState);

			newlyConfiguredComponents = components;
		}

		// The one header capture registration site for both installs: the NuGet builder extensions and the profiler plugin
		// (through AddElasticProcessorsCore) all configure their TracerProviderBuilder here. Registration subscribes to
		// DiagnosticListener.AllListeners, which invokes callbacks while holding a runtime-wide listener lock, so it must
		// happen after the builder lock is released. Otherwise a listener being created concurrently with another
		// provider's configuration can deadlock against the opposite lock order.
		if (builder is TracerProviderBuilder)
			newlyConfiguredComponents?.ConfigureHttpServerCapture(newlyConfiguredComponents.Logger);

		return builder;

		static T HandleExistingBuilderState(
			T builder,
			string providerBuilderName,
			BuilderState builderState,
			CompositeElasticOpenTelemetryOptions? providedOptions,
			Action<T>? userProvidedConfigureBuilder)
		{
			var logger = builderState.Components.Logger;
			logger.LogBuilderAlreadyConfigured(providerBuilderName, builderState.InstanceIdentifier);

			// This allows us to track the number of times a specific instance of a builder is configured.
			// We expect each builder to be configured at most once and log a warning if multiple invocations
			// are detected.
			builderState.IncrementWithElasticDefaults();

			if (builderState.WithElasticDefaultsCounter > 1)
				// NOTE: Log using the logger from the existing builder state.
				builderState.Components.Logger.LogWarning("The `WithElasticDefaults` method has been called {WithElasticDefaultsCount} " +
					"times on the same `{BuilderType}` (instance: {BuilderInstanceId}). This method is " +
					"expected to be invoked a maximum of one time.", builderState.WithElasticDefaultsCounter, providerBuilderName,
					builderState.InstanceIdentifier);

			// The first call applied the defaults and the exporter, and its options remain in use.
			WarnIfOptionsDiffer(builderState.Components, providedOptions, providerBuilderName, builderState.InstanceIdentifier);

			// This callback registers after the exporter which the first call added.
			if (userProvidedConfigureBuilder is not null)
			{
				userProvidedConfigureBuilder(builder);
				logger.LogInvokedConfigureAction(providerBuilderName, builderState.InstanceIdentifier);
			}

			return builder;
		}
	}

	/// <summary>
	/// Warns when a call supplied options which differ from those in use. The first call's options always win.
	/// </summary>
	private static void WarnIfOptionsDiffer(
		ElasticOpenTelemetryComponents components,
		CompositeElasticOpenTelemetryOptions? providedOptions,
		string providerBuilderName,
		string builderInstanceId)
	{
		if (providedOptions is null || ReferenceEquals(providedOptions, components.Options) || providedOptions.Equals(components.Options))
			return;

		components.Logger.LogOptionsDifferFromThoseInUse(providerBuilderName, builderInstanceId);
	}

	/// <summary>
	/// Identifies whether a specific instrumentation assembly is present alongside the executing application.
	/// </summary>
	internal static bool InstrumentationAssemblyExists(string assemblyName)
	{
		var assemblyLocation = Path.GetDirectoryName(AppContext.BaseDirectory);

		if (string.IsNullOrEmpty(assemblyLocation))
			return false;

		return File.Exists(Path.Combine(assemblyLocation, assemblyName));
	}

	[RequiresUnreferencedCode("Accesses assemblies and methods dynamically using reflection. This is by design and cannot be made trim compatible.")]
	internal static void AddInstrumentationViaReflection<T>(T builder, ElasticOpenTelemetryComponents components, ReadOnlySpan<InstrumentationAssemblyInfo> assemblyInfos, string builderInstanceId)
			where T : class
	{
		if (components.Options.SkipInstrumentationAssemblyScanning)
		{
			components.Logger.LogSkippingAssemblyScanning(builder.GetType().Name, builderInstanceId);
			return;
		}

		AddInstrumentationViaReflection(builder, components.Logger, assemblyInfos, builderInstanceId);
	}

	[RequiresUnreferencedCode("Accesses assemblies and methods dynamically using reflection. This is by design and cannot be made trim compatible.")]
	internal static void AddInstrumentationViaReflection<T>(T builder, ILogger logger, ReadOnlySpan<InstrumentationAssemblyInfo> assemblyInfos, string builderInstanceId)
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

				methodInfo.Invoke(null, [builder]); // Invoke the extension method to register the instrumentation with the builder.

				if (builderTypeName.StartsWith("ResourceBuilder"))
				{
					logger.LogAddedResourceDetectorViaReflection(assemblyInfo.Name, builderTypeName, builderInstanceId);
				}
				else
				{
					logger.LogAddedInstrumentationViaReflection(assemblyInfo.Name, builderTypeName, builderInstanceId);
				}
			}
			catch (Exception ex)
			{
				logger.LogError(new EventId(503, "DynamicInstrumentaionFailed"), ex, "Failed to dynamically enable " +
					"{InstrumentationName} on {Provider}.", assemblyInfo.Name, builderTypeName);
			}
		}
	}
}
