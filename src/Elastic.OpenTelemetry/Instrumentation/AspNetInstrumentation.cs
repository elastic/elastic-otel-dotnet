// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Elastic.OpenTelemetry.Core;
using Elastic.OpenTelemetry.Diagnostics;
#if NETFRAMEWORK || NET
using Elastic.OpenTelemetry.Instrumentation.Http;
using Microsoft.Extensions.DependencyInjection;
#endif
using Microsoft.Extensions.Logging;
using OpenTelemetry.Trace;

namespace Elastic.OpenTelemetry.Instrumentation;

/// <summary>
/// Registers the contrib ASP.NET and ASP.NET Core trace instrumentation with EDOT's additional configuration.
/// </summary>
internal static class AspNetInstrumentation
{
	private const string AspNetCoreAssemblyName = "OpenTelemetry.Instrumentation.AspNetCore";
	private const string AspNetCoreOptionsTypeName = "OpenTelemetry.Instrumentation.AspNetCore.AspNetCoreTraceInstrumentationOptions";

	// Registers the contrib ASP.NET Core instrumentation with EDOT's exception enricher, chained after any user enricher.
	internal static void AddAspNetCore(TracerProviderBuilder builder, BuilderState builderState)
	{
		var logger = builderState.Components.Logger;

		const string tracerProviderBuilderExtensionsTypeName = "OpenTelemetry.Trace.AspNetCoreInstrumentationTracerProviderBuilderExtensions";
		const string aspNetCoreTraceInstrumentationOptionsTypeName = AspNetCoreOptionsTypeName;
		const string extensionMethodName = "AddAspNetCoreInstrumentation";
		const string assemblyName = AspNetCoreAssemblyName;

		var builderTypeName = builder.GetType().Name;

		try
		{
			var tracerProviderBuilderExtensionsType = Type.GetType($"{tracerProviderBuilderExtensionsTypeName}, {assemblyName}");
			var optionsType = Type.GetType($"{aspNetCoreTraceInstrumentationOptionsTypeName}, {assemblyName}");

			if (tracerProviderBuilderExtensionsType is null)
			{
				logger.LogUnableToFindType(tracerProviderBuilderExtensionsTypeName, assemblyName);
				return;
			}

			if (optionsType is null)
			{
				logger.LogUnableToFindType(aspNetCoreTraceInstrumentationOptionsTypeName, assemblyName);
				return;
			}

			// Resolved from the type loaded by name, rather than from the options instance at configure time, so that
			// the trimmer can see which property is used and keeps its accessors when the app is trimmed.
			var enrichWithExceptionProperty = optionsType.GetProperty("EnrichWithException", BindingFlags.Public | BindingFlags.Instance);

			Action<object> configureOptions = options => ConfigureExceptionEnricher(options, enrichWithExceptionProperty, logger);

			var methodInfo = FindConfigureOverload(tracerProviderBuilderExtensionsType, extensionMethodName, optionsType);

			if (methodInfo is null)
			{
				logger.LogUnableToFindMethodWarning(tracerProviderBuilderExtensionsTypeName, extensionMethodName, assemblyName);
				return;
			}

			methodInfo.Invoke(null, [builder, configureOptions]);

			logger.LogAddedInstrumentationViaReflection(assemblyName, builderTypeName, builderState.InstanceIdentifier);
		}
		catch (Exception ex)
		{
			logger.LogError(new EventId(503, "DynamicInstrumentaionFailed"), ex, "Failed to dynamically enable " +
				"{InstrumentationName} on {Provider}.", assemblyName, builderTypeName);
		}
	}

	// Finds methodName(TracerProviderBuilder, Action<TOptions>) by its parameters rather than by constructing Action<TOptions>,
	// which Native AOT cannot do. The caller passes an Action<object>, which delegate contravariance accepts for Action<TOptions>.
	private static MethodInfo? FindConfigureOverload(
		[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] Type extensionsType, string methodName, Type optionsType)
	{
		foreach (var method in extensionsType.GetMethods(BindingFlags.Static | BindingFlags.Public))
		{
			if (method.Name != methodName)
				continue;

			var parameters = method.GetParameters();
			if (parameters.Length == 2
				&& parameters[0].ParameterType == typeof(TracerProviderBuilder)
				&& parameters[1].ParameterType is { IsGenericType: true } actionType
				&& actionType.GetGenericTypeDefinition() == typeof(Action<>)
				&& actionType.GetGenericArguments()[0] == optionsType)
				return method;
		}

		return null;
	}

	// Failure reporting from options callbacks is itself nonthrowing: a failing logger must not fail options resolution.
	private static void TryLogError(Action logError)
	{
		try
		{
			logError();
		}
		catch
		{
			// Intentionally ignored.
		}
	}

	// Runs when contrib resolves its options, so it must never throw: a missing accessor (for example removed
	// by trimming), an unexpected delegate type or any other failure leaves the options unchanged.
	internal static void ConfigureExceptionEnricher(object options, PropertyInfo? enrichWithExceptionProperty, ILogger logger)
	{
		try
		{
			if (enrichWithExceptionProperty is null || enrichWithExceptionProperty.GetMethod is null || enrichWithExceptionProperty.SetMethod is null)
			{
				logger.LogDebug("Skipped configuring the ASP.NET Core exception enricher because the 'EnrichWithException' property or one " +
					"of its accessors is not available, for example because it was removed by trimming.");
				return;
			}

			var current = enrichWithExceptionProperty.GetValue(options);
			if (current is not null and not Action<Activity, Exception>)
			{
				logger.LogDebug("Skipped configuring the ASP.NET Core exception enricher because 'EnrichWithException' has an unexpected type.");
				return;
			}

			enrichWithExceptionProperty.SetValue(options, CreateExceptionEnricher((Action<Activity, Exception>?)current));
		}
		catch (Exception ex)
		{
			// Never let EDOT break contrib's options resolution, and so application startup.
			TryLogError(() => logger.LogAspNetCoreExceptionEnricherConfigurationFailed(ex));
		}
	}

	// Chains after `prior`: the exception is recorded unless the prior delegate adds an exception event itself,
	// and `exception.source` is set only when that tag is absent.
	internal static Action<Activity, Exception> CreateExceptionEnricher(Action<Activity, Exception>? prior) =>
		(activity, exception) =>
		{
			var exceptionEventCount = prior is null ? 0 : CountExceptionEvents(activity);
			prior?.Invoke(activity, exception);

			if (prior is null || CountExceptionEvents(activity) == exceptionEventCount)
				activity.AddException(exception);

			if (exception.Source is not null && activity.GetTagItem("exception.source") is null)
				activity.SetTag("exception.source", exception.Source);
		};

	private static int CountExceptionEvents(Activity activity)
	{
		var count = 0;
		foreach (ref readonly var activityEvent in activity.EnumerateEvents())
		{
			if (activityEvent.Name == "exception")
				count++;
		}

		return count;
	}

#if NET
	// Registers one configurator for all named contrib ASP.NET Core options, so that server header and request body capture
	// also covers an instrumentation the application registers itself. It neither resolves the options nor registers or
	// activates the instrumentation: the configurator only runs when the options are resolved, normally by the instrumentation.
	internal static void ConfigureAspNetCoreHttpCapture(TracerProviderBuilder builder, BuilderState builderState)
	{
		var components = builderState.Components;

		if (!components.ShouldRegisterHttpServerCapture())
			return;

		var logger = components.Logger;

		try
		{
			var optionsType = Type.GetType($"{AspNetCoreOptionsTypeName}, {AspNetCoreAssemblyName}");

			if (optionsType is null)
			{
				logger.LogUnableToFindType(AspNetCoreOptionsTypeName, AspNetCoreAssemblyName);
				return;
			}

			// Resolved from the type loaded by name, rather than from the options instance at configure time, so that the
			// trimmer can see which properties are used and keeps their accessors when the app is trimmed.
			var requestEnricherProperty = optionsType.GetProperty(AspNetCoreHttpCapture.RequestEnricherPropertyName, BindingFlags.Public | BindingFlags.Instance);
			var responseEnricherProperty = optionsType.GetProperty(AspNetCoreHttpCapture.ResponseEnricherPropertyName, BindingFlags.Public | BindingFlags.Instance);

			// ConfigureAll<TOptions>(IServiceCollection, Action<TOptions>), its only overload. Found by name on the declaring type,
			// rather than through a delegate's Method, so that the trimmer can analyse MakeGenericMethod.
			var configureMethod = typeof(OptionsServiceCollectionExtensions)
				.GetMethod(nameof(OptionsServiceCollectionExtensions.ConfigureAll), BindingFlags.Public | BindingFlags.Static)!
				.MakeGenericMethod(optionsType);

			Action<object> configureOptions = options => AspNetCoreHttpCapture.InstallEnrichers(
				options, requestEnricherProperty, responseEnricherProperty, components.HttpServerCapture, logger);

			builder.ConfigureServices(services =>
			{
				try
				{
					configureMethod.Invoke(null, [services, configureOptions]);
				}
				catch (Exception ex)
				{
					TryLogError(() => logger.LogAspNetCoreHttpCaptureEnricherInstallationFailed(ex));
				}
			});
		}
		catch (Exception ex)
		{
			TryLogError(() => logger.LogAspNetCoreHttpCaptureEnricherInstallationFailed(ex));
		}
	}
#endif

#if NETFRAMEWORK
	private const string AspNetAssemblyName = "OpenTelemetry.Instrumentation.AspNet";
	private const string AspNetOptionsTypeName = "OpenTelemetry.Instrumentation.AspNet.AspNetTraceInstrumentationOptions";

	// Capture options are configured independently by ConfigureAspNetHttpCapture; no EDOT callback is passed
	// to contrib here so delegates cannot be wrapped twice.
	internal static void AddAspNet(TracerProviderBuilder builder, BuilderState builderState)
	{
		var logger = builderState.Components.Logger;

		const string tracerProviderBuilderExtensionsTypeName = "OpenTelemetry.Trace.AspNetInstrumentationTracerProviderBuilderExtensions";
		const string extensionMethodName = "AddAspNetInstrumentation";

		var builderTypeName = builder.GetType().Name;

		try
		{
			var tracerProviderBuilderExtensionsType = Type.GetType($"{tracerProviderBuilderExtensionsTypeName}, {AspNetAssemblyName}");

			if (tracerProviderBuilderExtensionsType is null)
			{
				logger.LogUnableToFindType(tracerProviderBuilderExtensionsTypeName, AspNetAssemblyName);
				return;
			}

			var methodInfo = tracerProviderBuilderExtensionsType.GetMethod(extensionMethodName, BindingFlags.Static | BindingFlags.Public,
				Type.DefaultBinder, [typeof(TracerProviderBuilder)], null);

			if (methodInfo is null)
			{
				logger.LogUnableToFindMethodWarning(tracerProviderBuilderExtensionsTypeName, extensionMethodName, AspNetAssemblyName);
				return;
			}

			methodInfo.Invoke(null, [builder]);

			logger.LogAddedInstrumentationViaReflection(AspNetAssemblyName, builderTypeName, builderState.InstanceIdentifier);
		}
		catch (Exception ex)
		{
			logger.LogError(new EventId(503, "DynamicInstrumentaionFailed"), ex, "Failed to dynamically enable " +
				"{InstrumentationName} on {Provider}.", AspNetAssemblyName, builderTypeName);
		}
	}

	// Registers one options configurator for the contrib ASP.NET options. It neither resolves the options nor registers or
	// activates the instrumentation: the configurator only runs when the options are resolved, normally by the instrumentation.
	internal static void ConfigureAspNetHttpCapture(TracerProviderBuilder builder, BuilderState builderState)
	{
		var components = builderState.Components;

		if (!components.ShouldRegisterHttpServerCapture())
			return;

		var logger = components.Logger;

		try
		{
			var optionsType = Type.GetType($"{AspNetOptionsTypeName}, {AspNetAssemblyName}");

			if (optionsType is null)
			{
				logger.LogUnableToFindType(AspNetOptionsTypeName, AspNetAssemblyName);
				return;
			}

			var configureMethod = FindOptionsConfigureMethod()?.MakeGenericMethod(optionsType);

			if (configureMethod is null)
			{
				logger.LogUnableToFindMethodWarning(typeof(OptionsServiceCollectionExtensions).FullName ?? nameof(OptionsServiceCollectionExtensions),
					"Configure", typeof(OptionsServiceCollectionExtensions).Assembly.GetName().Name ?? "Microsoft.Extensions.Options");
				return;
			}

			Action<object> configureOptions = options => ChainAspNetHttpCaptureEnrichers(options, components);

			builder.ConfigureServices(services =>
			{
				try
				{
					configureMethod.Invoke(null, [services, configureOptions]);
				}
				catch (Exception ex)
				{
					TryLogError(() => logger.LogAspNetHttpCaptureEnricherInstallationFailed(ex));
				}
			});
		}
		catch (Exception ex)
		{
			TryLogError(() => logger.LogAspNetHttpCaptureEnricherInstallationFailed(ex));
		}
	}

	// Selects Configure<TOptions>(IServiceCollection, Action<TOptions>) by generic arity and both parameter shapes.
	private static MethodInfo? FindOptionsConfigureMethod()
	{
		foreach (var method in typeof(OptionsServiceCollectionExtensions).GetMethods(BindingFlags.Static | BindingFlags.Public))
		{
			if (method.Name != "Configure" || !method.IsGenericMethodDefinition || method.GetGenericArguments().Length != 1)
				continue;

			var parameters = method.GetParameters();
			if (parameters.Length != 2 || parameters[0].ParameterType != typeof(IServiceCollection))
				continue;

			var actionType = parameters[1].ParameterType;
			if (actionType.IsGenericType && actionType.GetGenericTypeDefinition() == typeof(Action<>)
				&& actionType.GetGenericArguments()[0] == method.GetGenericArguments()[0])
				return method;
		}

		return null;
	}

	// Runs when the options are resolved. The single NuGet chaining site. Chains rather than replaces any enricher assigned by an earlier
	// configure callback; a callback registered later that assigns an enricher replaces EDOT's unless it chains too.
	internal static void ChainAspNetHttpCaptureEnrichers(object options, ElasticOpenTelemetryComponents components)
	{
		var logger = components.Logger;

		try
		{
			var optionsType = options.GetType();
			var requestEnricherProperty = optionsType.GetProperty("EnrichWithHttpRequest");
			var responseEnricherProperty = optionsType.GetProperty("EnrichWithHttpResponse");

			if (requestEnricherProperty is null || responseEnricherProperty is null)
			{
				logger.LogUnableToFindType($"{optionsType.FullName}.EnrichWithHttpRequest/EnrichWithHttpResponse", optionsType.Assembly.FullName ?? "<unknown>");
				return;
			}

			var priorRequestEnricher = (Action<Activity, System.Web.HttpRequestBase>?)requestEnricherProperty.GetValue(options);
			var priorResponseEnricher = (Action<Activity, System.Web.HttpResponseBase>?)responseEnricherProperty.GetValue(options);

			var requestEnricher = AspNetHttpCapture.CreateRequestEnricher(components.HttpServerCapture, logger, priorRequestEnricher);
			var responseEnricher = AspNetHttpCapture.CreateResponseEnricher(components.HttpServerCapture, logger, priorResponseEnricher,
				AspNetHttpCapture.UsingIntegratedPipeline, AspNetHttpCapture.CurrentContext);

			requestEnricherProperty.SetValue(options, requestEnricher);
			responseEnricherProperty.SetValue(options, responseEnricher);

			logger.LogAspNetHttpCaptureEnrichersInstalled(priorRequestEnricher is not null, priorResponseEnricher is not null);
		}
		catch (Exception ex)
		{
			// Never let EDOT break contrib's options resolution, and so application startup.
			TryLogError(() => logger.LogAspNetHttpCaptureEnricherInstallationFailed(ex));
		}
	}
#endif
}
