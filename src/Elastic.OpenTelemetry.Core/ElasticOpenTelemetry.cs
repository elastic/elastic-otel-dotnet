// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Core.Configuration;
using Elastic.OpenTelemetry.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elastic.OpenTelemetry.Core;

internal static class ElasticOpenTelemetry
{
	/// <summary>Maximum time to wait for the OpAmp client to start.</summary>
	internal const int OpAmpStartTimeoutMs = 2000;

	/// <summary>Maximum time the OpAmp start worker's StopAsync cleanup is allowed to run.</summary>
	internal const int OpAmpStartCleanupBudgetMs = 500;

	/// <summary>Headroom for OS thread scheduling between OpAmp start cancellation and worker thread exit.</summary>
	internal const int OpAmpStartSchedulingMarginMs = 500;

	/// <summary>
	/// Maximum time the bootstrap thread blocks waiting for the OpAmp start worker to finish.
	/// This is the worst-case duration of the OpAmp start phase of bootstrap.
	/// </summary>
	internal const int OpAmpStartJoinTimeoutMs = OpAmpStartTimeoutMs + OpAmpStartCleanupBudgetMs + OpAmpStartSchedulingMarginMs;

	/// <summary>Maximum time to wait for the first central config response after OpAmp starts.</summary>
	internal const int WaitForFirstConfigTimeoutMs = 3000;

	/// <summary>Extra margin to ensure the safety timer fires after the bootstrap path completes.</summary>
	internal const int SafetyTimerMarginMs = 1000;

	/// <summary>
	/// Safety timer for CompositeLogger deferred mode.
	/// Computed as OpAmpStartJoinTimeout + WaitForFirstConfigTimeout + margin so the timer
	/// fires only after the normal bootstrap path has had time to activate the logger.
	/// The timer is also bootstrap-aware: if it fires while bootstrap is creating components and is
	/// still running, activation is deferred until bootstrap completes (see
	/// <c>CompositeLogger.EnterBootstrap</c>), so this value only bounds the fallback case.
	/// </summary>
	internal const int SafetyTimerMs = OpAmpStartJoinTimeoutMs + WaitForFirstConfigTimeoutMs + SafetyTimerMarginMs;

	private static int BootstrapCounter;

	public static SdkActivationMethod ActivationMethod;

	internal static readonly HashSet<ElasticOpenTelemetryComponents> SharedComponents = [];

	internal static readonly Lock Lock = new();

	internal static ElasticOpenTelemetryComponents Bootstrap(SdkActivationMethod activationMethod) =>
		Bootstrap(activationMethod, CompositeElasticOpenTelemetryOptions.DefaultOptions, null);

	/// <summary>
	/// Attempts to find the components that <see cref="Bootstrap(SdkActivationMethod, CompositeElasticOpenTelemetryOptions, IServiceCollection?)"/>
	/// would reuse for the given options and services, without creating any.
	/// </summary>
	/// <remarks>
	/// Used by callers that need a logger before bootstrapping, so they log via the components that will be adopted
	/// rather than creating a pre-activation <see cref="CompositeLogger"/> that bootstrap would then discard.
	/// </remarks>
	internal static bool TryGetExistingComponents(
		CompositeElasticOpenTelemetryOptions? options,
		IServiceCollection? services,
		[NotNullWhen(true)] out ElasticOpenTelemetryComponents? components)
	{
		using (Lock.EnterScope())
		{
			if (TryGetExistingComponentsFromServiceCollection(services, out components))
				return true;

			// Bootstrap falls back to the default options when none are provided, so match on those.
			return TryGetSharedComponents(options ?? CompositeElasticOpenTelemetryOptions.DefaultOptions, out components);
		}
	}

	/// <summary>
	/// This checks for any existing components on the IServiceCollection and reuse them if found.
	/// It also attempts to used a shared components instance if available and suitable.
	/// If neither are available, it will create a new instance.
	/// </summary>
	internal static ElasticOpenTelemetryComponents Bootstrap(CompositeElasticOpenTelemetryOptions options, IServiceCollection? services) =>
		Bootstrap(SdkActivationMethod.NuGet, options, services);

	/// <summary>
	/// Shared bootstrap routine for the Elastic Distribution of OpenTelemetry .NET.
	/// Used to ensure auto instrumentation and manual instrumentation bootstrap the same way.
	/// </summary>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	internal static ElasticOpenTelemetryComponents Bootstrap(
		SdkActivationMethod activationMethod,
		CompositeElasticOpenTelemetryOptions options,
		IServiceCollection? services)
	{
		var invocationCount = Interlocked.Increment(ref BootstrapCounter);

		if (BootstrapLogger.IsEnabled)
		{
			BootstrapLogger.LogWithStackTrace($"{nameof(Bootstrap)}: Static ctor invoked with count {invocationCount}." +
				$"{Environment.NewLine}    Invoked with `{nameof(CompositeElasticOpenTelemetryOptions)}` instance '{options.InstanceId}'.");

			BootstrapLogger.Log($"{nameof(Bootstrap)}: Services is {(services is null ? "`null`" : "not `null`")}");
		}

		ActivationMethod = activationMethod;

		var components = BootstrapCore(activationMethod, options, services, invocationCount);

		// Parser warnings belong to the incoming options, which may differ from the reused components' options, so
		// emit them on every return path, using the resolved components' logger and outside the bootstrap lock.
		options.EmitDeferredParsingDiagnostics(components.Logger);

		return components;
	}

	private static ElasticOpenTelemetryComponents BootstrapCore(
		SdkActivationMethod activationMethod,
		CompositeElasticOpenTelemetryOptions options,
		IServiceCollection? services,
		int invocationCount)
	{
		ElasticOpenTelemetryComponents components;

		// We only expect this to be allocated a handful of times, generally once.
		var stackTrace = new StackTrace(true);

		// Strictly speaking, we probably don't require locking here as the registration of
		// OpenTelemetry is expected to run sequentially. That said, the overhead is low
		// since this is called infrequently.
		using (Lock.EnterScope())
		{
			// If an IServiceCollection is provided, we attempt to access any existing
			// components to reuse them before accessing any potential shared components.
			if (services is not null)
			{
				if (TryGetExistingComponentsFromServiceCollection(services, out var existingComponents))
				{
					if (BootstrapLogger.IsEnabled)
					{
						BootstrapLogger.Log($"{nameof(Bootstrap)}: Existing components instance '{existingComponents.InstanceId}' loaded from the `IServiceCollection`." +
							$"{Environment.NewLine}   With `{nameof(CompositeLogger)}` instance '{existingComponents.Logger.InstanceId}'.");
					}

					existingComponents.Logger.LogServiceCollectionComponentsReused();

					// Retire any pre-activation logger created for this bootstrap flow, since it won't be adopted
					CompositeLogger.RetirePreActivationInstance(existingComponents.Logger, options);

					existingComponents.Logger.LogBootstrapInvoked(invocationCount);
					return existingComponents;
				}

				BootstrapLogger.Log($"{nameof(Bootstrap)}: No existing components available from the `IServiceCollection`.");
			}

			// We don't have components assigned for this IServiceCollection, attempt to use
			// the existing SharedComponents, or create components.
			if (TryGetSharedComponents(options, out var sharedComponents))
			{
				if (BootstrapLogger.IsEnabled)
				{
					BootstrapLogger.Log($"{nameof(Bootstrap)}: Existing components loaded from the shared components.");
					BootstrapLogger.Log($"{nameof(Bootstrap)}: Existing ElasticOpenTelemetryComponents instance '{sharedComponents.InstanceId}'.");
					BootstrapLogger.Log($"{nameof(Bootstrap)}: Existing CompositeLogger instance '{sharedComponents.Logger.InstanceId}'.");
				}

				sharedComponents.Logger.LogSharedComponentsReused();

				// Retire any pre-activation logger created for this bootstrap flow, since it won't be adopted
				CompositeLogger.RetirePreActivationInstance(sharedComponents.Logger, options);

				components = sharedComponents;
			}
			else
			{
				components = CreateComponents(activationMethod, options, stackTrace);
				components.Logger.LogSharedComponentsNotReused();
				SharedComponents.Add(components);
			}

			components.Logger.LogBootstrapInvoked(invocationCount);

			// Register once per service collection; uses without one have no tracked release on host stop.
			components.RegisterUse(hosted: services is not null);

			services?.AddSingleton(components);

			return components;
		}

		static ElasticOpenTelemetryComponents CreateComponents(
			SdkActivationMethod activationMethod,
			CompositeElasticOpenTelemetryOptions options,
			StackTrace stackTrace)
		{
			if (BootstrapLogger.IsEnabled)
				BootstrapLogger.Log($"{nameof(ElasticOpenTelemetry)}: CreateComponents invoked.");

			var logger = CompositeLogger.GetOrCreate(options);
			CentralConfiguration? centralConfig = null;
			LoggingEventListener? eventListener = null;

			// Prevent the safety timer from activating the logger with local config while we may
			// still be waiting on central config. If bootstrap fails before Activate, ExitBootstrap
			// runs any safety timer activation that was deferred.
			logger.EnterBootstrap();

			try
			{
				// Resolve service identity from resource attributes before checking enablement.
				// IsOpAmpEnabled() is a pure query — it does not extract ServiceName/ServiceVersion.
				options.ResolveOpAmpServiceIdentity(logger);

				if (options.IsOpAmpEnabled(logger))
				{
					logger.LogInformation("{ClassName}.{MethodName}: OpAMP is enabled, attempting to fetch central configuration.", nameof(ElasticOpenTelemetry), nameof(CreateComponents));

					centralConfig = new CentralConfiguration(options, logger);

					if (centralConfig.WaitForFirstConfig(TimeSpan.FromMilliseconds(WaitForFirstConfigTimeoutMs)) && centralConfig.TryGetInitialConfig(out var config))
					{
						if (config.LogLevel is not null)
						{
							logger.LogDebug("{ClassName}.{MethodName}: Successfully retrieved initial central configuration.", nameof(ElasticOpenTelemetry), nameof(CreateComponents));
							options.SetLogLevelFromCentralConfig(config.LogLevel, logger);
						}
						else
						{
							logger.LogDebug("{ClassName}.{MethodName}: The OpAMP server responded without an applicable log level in the central configuration, proceeding with local configuration.",
								nameof(ElasticOpenTelemetry), nameof(CreateComponents));
						}
					}
					else
					{
						logger.LogWarning("{ClassName}.{MethodName}: Failed to retrieve central configuration within the timeout period, proceeding with local configuration.",
							nameof(ElasticOpenTelemetry), nameof(CreateComponents));
					}
				}
				else
				{
					logger.LogInformation("{ClassName}.{MethodName}: OpAMP is not enabled, skipping central configuration fetch.",
						nameof(ElasticOpenTelemetry), nameof(CreateComponents));
				}

				// Activate with final config — creates sub-loggers, drains deferred queue
				logger.Activate(options);

				eventListener = new LoggingEventListener(logger, options);
				var components = new ElasticOpenTelemetryComponents(logger, eventListener, options, centralConfig);

				// Ownership transferred to components — clear locals so catch won't dispose them.
				centralConfig = null;
				eventListener = null;

				if (BootstrapLogger.IsEnabled)
				{
					BootstrapLogger.Log($"{nameof(CreateComponents)}: Created new CompositeLogger instance '{logger.InstanceId}' via CreateComponents.");
					BootstrapLogger.Log($"{nameof(CreateComponents)}: Created new LoggingEventListener instance '{components.LoggingEventListener.InstanceId}' via CreateComponents.");
					BootstrapLogger.Log($"{nameof(CreateComponents)}: Created new ElasticOpenTelemetryComponents instance '{components.InstanceId}' via CreateComponents.");
				}

				logger.LogDistroPreamble(activationMethod, components);
				logger.LogComponentsCreated(Environment.NewLine, stackTrace);

				return components;
			}
			catch
			{
				centralConfig?.Dispose();
				eventListener?.Dispose();
				throw;
			}
			finally
			{
				logger.ExitBootstrap();
			}
		}
	}

	// Callers must hold Lock.
	private static bool TryGetExistingComponentsFromServiceCollection(IServiceCollection? services,
		[NotNullWhen(true)] out ElasticOpenTelemetryComponents? components)
	{
		components = null;

		if (services?.FirstOrDefault(s => s.ServiceType == typeof(ElasticOpenTelemetryComponents))
			?.ImplementationInstance as ElasticOpenTelemetryComponents is not { } existingComponents)
			return false;

		components = existingComponents;
		return true;
	}

	// Callers must hold Lock.
	private static bool TryGetSharedComponents(CompositeElasticOpenTelemetryOptions options,
		[NotNullWhen(true)] out ElasticOpenTelemetryComponents? sharedComponents)
	{
		sharedComponents = null;

		foreach (var cachedComponents in SharedComponents)
		{
			if (cachedComponents.Options.Equals(options))
			{
				sharedComponents = cachedComponents;
				return true;
			}
		}

		return false;
	}
}
