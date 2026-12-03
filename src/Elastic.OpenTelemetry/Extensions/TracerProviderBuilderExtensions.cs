// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using Elastic.OpenTelemetry;
using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Core;
using Elastic.OpenTelemetry.Diagnostics;
using Elastic.OpenTelemetry.Instrumentation;
#if NETFRAMEWORK
using Elastic.OpenTelemetry.Instrumentation.Http;
#endif
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Logs;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

// Matching namespace with TracerProviderBuilder
#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace OpenTelemetry;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Provides extension methods on the <see cref="TracerProviderBuilder"/> used to register
/// the Elastic Distribution of OpenTelemetry (EDOT) .NET <see href="https://www.elastic.co/docs/reference/opentelemetry/edot-sdks/dotnet/setup/edot-defaults">defaults</see>.
/// </summary>
public static class TracerProviderBuilderExtensions
{
	// Captures the calling overload for diagnostics and creates its builder options.
	private static readonly RegistrationDiagnostics<TracerProviderBuilder> Diagnostics = new(typeof(TracerProviderBuilderExtensions));

	internal static readonly SignalDefaults<TracerProviderBuilder> Defaults = new TraceDefaults();

	/// <summary>
	/// Apply Elastic Distribution of OpenTelemetry (EDOT) .NET
	/// <see href="https://www.elastic.co/docs/reference/opentelemetry/edot-sdks/dotnet/setup/edot-defaults">defaults</see>
	/// to the <see cref="TracerProviderBuilder"/>.
	/// </summary>
	/// <remarks>
	/// <para>
	///   This method is intended for advanced scenarios where per signal Elastic Distribution of OpenTelemetry (EDOT) .NET
	///   defaults are being enabled. In most scenarios, prefer the <c>AddElasticOpenTelemetry</c> method on <see cref="IHostApplicationBuilder"/>
	///   or <see cref="IServiceCollection"/>.
	/// </para>
	/// <para>
	///   <b>Warning:</b> Avoid calling this method when using the <c>AddElasticOpenTelemetry</c> method on <see cref="IHostApplicationBuilder"/>
	///   or <see cref="IServiceCollection"/>. In those scenarios, the OpenTelemetry SDK will have already been configured with
	///   defaults, including the OTLP exporter. Calling this method again may lead to unexpected behavior.
	/// </para>
	/// <para>
	///   When using <c>AddElasticOpenTelemetry</c>, use the overload on the <see cref="IHostApplicationBuilder"/>
	///   or <see cref="IServiceCollection"/> which accepts a configuration <see cref="Action{IOpenTelemetryBuilder}"/>
	///   to further customize the SDK setup. This action is invoked after EDOT .NET defaults have been applied, but
	///   before the OTLP exporter is added.
	/// </para>
	/// <para>
	///   <b>Note:</b> If you wish to customise the <see cref="TracerProviderBuilder"/> after the EDOT .NET defaults have been applied,
	///   use the <see cref="WithElasticDefaults(TracerProviderBuilder, Action{TracerProviderBuilder})"/> overload that accepts a
	///   configuration action.
	/// </para>
	/// </remarks>
	/// <param name="builder">The <see cref="TracerProviderBuilder"/> to configure.</param>
	/// <exception cref="ArgumentNullException">Thrown when the <paramref name="builder"/> is null.</exception>
	/// <returns>
	/// An instance of <see cref="TracerProviderBuilder"/> that can be used to further configure the trace signal.
	/// <para>
	///   <b>Warning:</b> Any further configuration applied via the returned <see cref="TracerProviderBuilder"/> will
	///   be applied <em>after</em> the OTLP exporter has been added.
	/// </para>
	/// <para>
	///   <b>Recommendation:</b>It is strongly recommended to use the <see cref="WithElasticDefaults(TracerProviderBuilder, Action{TracerProviderBuilder})"/>
	///   overload instead. This accepts an <see cref="Action{TracerProviderBuilder}"/> configuration callback and ensures any
	///   customisations are applied before the OTLP exporter is added.
	/// </para>
	/// <para>
	///   Alternatively, the <see cref="ElasticOpenTelemetryOptions.SkipOtlpExporter"/>
	///   <see href="https://www.elastic.co/docs/reference/opentelemetry/edot-sdks/dotnet/configuration#skipotlpexporter">option</see>
	///   automatic addition of the OTLP exporter, allowing you to add it manually at a later stage.
	/// </para>
	/// </returns>
	public static TracerProviderBuilder WithElasticDefaults(this TracerProviderBuilder builder)
	{
		Guard.ThrowIfNull(builder);

		var builderOptions = Diagnostics.CreateBuilderOptions<TracerProviderBuilder>(builder);

		return builder.WithElasticDefaultsCore(null, null, null, builderOptions);
	}

	/// <summary><inheritdoc cref="WithElasticDefaults(TracerProviderBuilder)" /></summary>
	/// <remarks>
	/// <para>
	///   This method is intended for advanced scenarios where per signal Elastic Distribution of OpenTelemetry (EDOT) .NET
	///   defaults are being enabled. In most scenarios, prefer the <c>AddElasticOpenTelemetry</c> method on <see cref="IHostApplicationBuilder"/>
	///   or <see cref="IServiceCollection"/>.
	/// </para>
	/// <para>
	///   <b>Warning:</b> Avoid calling this method when using the <c>AddElasticOpenTelemetry</c> method on <see cref="IHostApplicationBuilder"/>
	///   or <see cref="IServiceCollection"/>. In those scenarios, the OpenTelemetry SDK will have already been configured with
	///   defaults, including the OTLP exporter. Calling this method again may lead to unexpected behavior.
	/// </para>
	/// <para>
	///   When using <c>AddElasticOpenTelemetry</c>, use the overload on the <see cref="IHostApplicationBuilder"/>
	///   or <see cref="IServiceCollection"/> which accepts a configuration <see cref="Action{IOpenTelemetryBuilder}"/>
	///   to further customize the SDK setup. For example, <see cref="HostApplicationBuilderExtensions.AddElasticOpenTelemetry(IHostApplicationBuilder, Action{IOpenTelemetryBuilder})"/>
	///   This ensures that your configuration is invoked after EDOT .NET defaults have been applied, but before the OTLP exporter is added.
	/// </para>
	/// <para>
	///   <b>Note:</b> If you wish to customise the <see cref="TracerProviderBuilder"/> after the EDOT .NET defaults have been applied,
	///   use the <paramref name="configureBuilder"/> action.
	/// </para>
	/// <para>
	///   <b>Note:</b> The <paramref name="configureBuilder"/> action runs on every call. When this method is called again and the EDOT .NET defaults,
	///   including the OTLP exporter, have already been applied, they are not applied a second time. The action of the repeated call still runs,
	///   and anything it registers is added after the OTLP exporter which the first call added.
	/// </para>
	/// </remarks>
	/// <param name="builder"><inheritdoc cref="WithElasticDefaults(TracerProviderBuilder)" path="/param[@name='builder']"/></param>
	/// <param name="configureBuilder">
	/// An <see cref="Action"/> used to further configure the <see cref="TracerProviderBuilder"/>.
	/// This action is invoked after <see href="https://www.elastic.co/docs/reference/opentelemetry/edot-sdks/dotnet/setup/edot-defaults">EDOT .NET defaults</see>
	/// have been applied, but before the OTLP exporter is added. This ensures that any custom processors run before the exporter.
	/// </param>
	/// <exception cref="ArgumentNullException">Thrown when the <paramref name="builder"/> is null.</exception>
	/// <exception cref="ArgumentNullException">Thrown when the <paramref name="configureBuilder"/> is null.</exception>
	/// <returns>
	/// <para>
	///   An instance of <see cref="TracerProviderBuilder"/> that can be used to further configure the trace signal.
	/// </para>
	/// <para>
	///   <b>Warning:</b> Any further configuration applied via the returned <see cref="TracerProviderBuilder"/> will
	///   be applied <em>after</em> the OTLP exporter has been added.
	/// </para>
	/// <para>
	///   <b>Recommendation:</b>It is strongly recommended to use the <paramref name="configureBuilder"/> action to customise
	///   the <see cref="TracerProviderBuilder"/> after EDOT .NET defaults are applied and before the OTLP exporter is added.
	/// </para>
	/// </returns>
	public static TracerProviderBuilder WithElasticDefaults(this TracerProviderBuilder builder, Action<TracerProviderBuilder> configureBuilder)
	{
		Guard.ThrowIfNull(builder);
		Guard.ThrowIfNull(configureBuilder);

		var builderOptions = Diagnostics.CreateBuilderOptions(builder, configureBuilder);

		return builder.WithElasticDefaultsCore(null, null, null, builderOptions);
	}

	/// <summary><inheritdoc cref="WithElasticDefaults(TracerProviderBuilder)" /></summary>
	/// <remarks>
	/// <para>
	///   This method is intended for advanced scenarios where per signal Elastic Distribution of OpenTelemetry (EDOT) .NET
	///   defaults are being enabled. In most scenarios, prefer the <c>AddElasticOpenTelemetry</c> method on <see cref="IHostApplicationBuilder"/>
	///   or <see cref="IServiceCollection"/>.
	/// </para>
	/// <para>
	///   <b>Warning:</b> Avoid calling this method when using the <c>AddElasticOpenTelemetry</c> method on <see cref="IHostApplicationBuilder"/>
	///   or <see cref="IServiceCollection"/>. In those scenarios, the OpenTelemetry SDK will have already been configured with
	///   defaults, including the OTLP exporter. Calling this method again may lead to unexpected behavior.
	/// </para>
	/// <para>
	///   When using <c>AddElasticOpenTelemetry</c>, use the overload on the <see cref="IHostApplicationBuilder"/>
	///   or <see cref="IServiceCollection"/> which accepts a configuration <see cref="Action{IOpenTelemetryBuilder}"/>
	///   to further customize the SDK setup. This action is invoked after EDOT .NET defaults have been applied, but
	///   before the OTLP exporter is added.
	/// </para>
	/// <para>
	///   <b>Note:</b> If you wish to customise the <see cref="TracerProviderBuilder"/> after the EDOT .NET defaults have been applied,
	///   use the <see cref="WithElasticDefaults(TracerProviderBuilder, ElasticOpenTelemetryOptions, Action{TracerProviderBuilder})"/> overload that accepts a
	///   configuration action.
	/// </para>
	/// </remarks>
	/// <param name="builder"><inheritdoc cref="WithElasticDefaults(TracerProviderBuilder)" path="/param[@name='builder']"/></param>
	/// <param name="options"><see cref="ElasticOpenTelemetryOptions"/> used to configure the Elastic Distribution of OpenTelemetry (EDOT) .NET.</param>
	/// <exception cref="ArgumentNullException">Thrown when the <paramref name="builder"/> is null.</exception>
	/// <exception cref="ArgumentNullException">Thrown when the <paramref name="options"/> is null.</exception>
	/// <returns>
	/// An instance of <see cref="TracerProviderBuilder"/> that can be used to further configure the trace signal.
	/// <para>
	///   <b>Warning:</b> Any further configuration applied via the returned <see cref="TracerProviderBuilder"/> will
	///   be applied <em>after</em> the OTLP exporter has been added.
	/// </para>
	/// <para>
	///   <b>Recommendation:</b>It is strongly recommended to use the
	///   <see cref="WithElasticDefaults(TracerProviderBuilder, ElasticOpenTelemetryOptions, Action{TracerProviderBuilder})"/>
	///   overload instead. This accepts an <see cref="Action{TracerProviderBuilder}"/> configuration action and ensures any
	///   customisations are applied before the OTLP exporter is added.
	/// </para>
	/// <para>
	///   Alternatively, the <see cref="ElasticOpenTelemetryOptions.SkipOtlpExporter"/>
	///   <see href="https://www.elastic.co/docs/reference/opentelemetry/edot-sdks/dotnet/configuration#skipotlpexporter">option</see>
	///   automatic addition of the OTLP exporter, allowing you to add it manually at a later stage.
	/// </para>
	/// </returns>
	public static TracerProviderBuilder WithElasticDefaults(this TracerProviderBuilder builder, ElasticOpenTelemetryOptions options)
	{
		Guard.ThrowIfNull(builder);
		Guard.ThrowIfNull(options);

		var builderOptions = Diagnostics.CreateBuilderOptions<TracerProviderBuilder>(builder, options);

		return WithElasticDefaultsCore(builder, new(options), null, null, builderOptions);
	}

	/// <summary><inheritdoc cref="WithElasticDefaults(TracerProviderBuilder)" /></summary>
	/// <remarks><inheritdoc cref="WithElasticDefaults(TracerProviderBuilder, Action{TracerProviderBuilder})" /></remarks>
	/// <param name="builder"><inheritdoc cref="WithElasticDefaults(TracerProviderBuilder)" path="/param[@name='builder']"/></param>
	/// <param name="options"><inheritdoc cref="WithElasticDefaults(TracerProviderBuilder, ElasticOpenTelemetryOptions)" path="/param[@name='options']"/></param>
	/// <param name="configureBuilder"><inheritdoc cref="WithElasticDefaults(TracerProviderBuilder, Action{TracerProviderBuilder})" path="/param[@name='configureBuilder']"/></param>
	/// <exception cref="ArgumentNullException">Thrown when the <paramref name="builder"/> is null.</exception>
	/// <exception cref="ArgumentNullException">Thrown when the <paramref name="options"/> is null.</exception>
	/// <exception cref="ArgumentNullException">Thrown when the <paramref name="configureBuilder"/> is null.</exception>
	/// <returns><inheritdoc cref="WithElasticDefaults(TracerProviderBuilder, Action{TracerProviderBuilder})" /></returns>
	public static TracerProviderBuilder WithElasticDefaults(this TracerProviderBuilder builder,
		ElasticOpenTelemetryOptions options, Action<TracerProviderBuilder> configureBuilder)
	{
		Guard.ThrowIfNull(builder);
		Guard.ThrowIfNull(options);
		Guard.ThrowIfNull(configureBuilder);

		var builderOptions = Diagnostics.CreateBuilderOptions(builder, options, configureBuilder);

		return WithElasticDefaultsCore(builder, new(options), null, null, builderOptions);
	}

	/// <summary><inheritdoc cref="WithElasticDefaults(TracerProviderBuilder)" /></summary>
	/// <remarks>
	/// <para>
	///   This method is intended for advanced scenarios where per signal Elastic Distribution of OpenTelemetry (EDOT) .NET
	///   defaults are being enabled. In most scenarios, prefer the <c>AddElasticOpenTelemetry</c> method on <see cref="IHostApplicationBuilder"/>
	///   or <see cref="IServiceCollection"/>.
	/// </para>
	/// <para>
	///   <b>Warning:</b> Avoid calling this method when using the <c>AddElasticOpenTelemetry</c> method on <see cref="IHostApplicationBuilder"/>
	///   or <see cref="IServiceCollection"/>. In those scenarios, the OpenTelemetry SDK will have already been configured with
	///   defaults, including the OTLP exporter. Calling this method again may lead to unexpected behavior.
	/// </para>
	/// <para>
	///   When using <c>AddElasticOpenTelemetry</c>, use the overload on the <see cref="IHostApplicationBuilder"/>
	///   or <see cref="IServiceCollection"/> which accepts a configuration <see cref="Action{IOpenTelemetryBuilder}"/>
	///   to further customize the SDK setup. This action is invoked after EDOT .NET defaults have been applied, but
	///   before the OTLP exporter is added.
	/// </para>
	/// <para>
	///   <b>Note:</b> If you wish to customise the <see cref="TracerProviderBuilder"/> after the EDOT .NET defaults have been applied,
	///   use the <see cref="WithElasticDefaults(TracerProviderBuilder, IConfiguration, Action{TracerProviderBuilder})"/> overload that accepts a
	///   configuration action.
	/// </para>
	/// </remarks>
	/// <param name="builder"><inheritdoc cref="WithElasticDefaults(TracerProviderBuilder)" path="/param[@name='builder']"/></param>
	/// <param name="configuration">An <see cref="IConfiguration"/> instance from which to bind the OpenTelemetry SDK options.</param>
	/// <exception cref="ArgumentNullException">Thrown when the <paramref name="builder"/> is null.</exception>
	/// <exception cref="ArgumentNullException">Thrown when the <paramref name="configuration"/> is null.</exception>
	/// <returns>
	/// An instance of <see cref="TracerProviderBuilder"/> that can be used to further configure the trace signal.
	/// <para>
	///   <b>Warning:</b> Any further configuration applied via the returned <see cref="TracerProviderBuilder"/> will
	///   be applied <em>after</em> the OTLP exporter has been added.
	/// </para>
	/// <para>
	///   <b>Recommendation:</b>It is strongly recommended to use the
	///   <see cref="WithElasticDefaults(TracerProviderBuilder, IConfiguration, Action{TracerProviderBuilder})"/>
	///   overload instead. This accepts an <see cref="Action{TracerProviderBuilder}"/> configuration action and ensures any
	///   customisations are applied before the OTLP exporter is added.
	/// </para>
	/// <para>
	///   Alternatively, the <see cref="ElasticOpenTelemetryOptions.SkipOtlpExporter"/>
	///   <see href="https://www.elastic.co/docs/reference/opentelemetry/edot-sdks/dotnet/configuration#skipotlpexporter">option</see>
	///   automatic addition of the OTLP exporter, allowing you to add it manually at a later stage.
	/// </para>
	/// </returns>
	public static TracerProviderBuilder WithElasticDefaults(this TracerProviderBuilder builder, IConfiguration configuration)
	{
		Guard.ThrowIfNull(builder);
		Guard.ThrowIfNull(configuration);

		var builderOptions = Diagnostics.CreateBuilderOptions<TracerProviderBuilder>(builder, configuration);

		return WithElasticDefaultsCore(builder, new(configuration), null, null, builderOptions);
	}

	/// <summary><inheritdoc cref="WithElasticDefaults(TracerProviderBuilder)" /></summary>
	/// <remarks><inheritdoc cref="WithElasticDefaults(TracerProviderBuilder, Action{TracerProviderBuilder})" /></remarks>
	/// <param name="builder"><inheritdoc cref="WithElasticDefaults(TracerProviderBuilder)" path="/param[@name='builder']"/></param>
	/// <param name="configuration"><inheritdoc cref="WithElasticDefaults(TracerProviderBuilder, IConfiguration)" path="/param[@name='configuration']"/></param>
	/// <param name="configureBuilder"><inheritdoc cref="WithElasticDefaults(TracerProviderBuilder, Action{TracerProviderBuilder})" path="/param[@name='configureBuilder']"/></param>
	/// <exception cref="ArgumentNullException">Thrown when the <paramref name="builder"/> is null.</exception>
	/// <exception cref="ArgumentNullException">Thrown when the <paramref name="configuration"/> is null.</exception>
	/// <exception cref="ArgumentNullException">Thrown when the <paramref name="configureBuilder"/> is null.</exception>
	/// <returns><inheritdoc cref="WithElasticDefaults(TracerProviderBuilder, Action{TracerProviderBuilder})" /></returns>
	public static TracerProviderBuilder WithElasticDefaults(this TracerProviderBuilder builder,
		IConfiguration configuration, Action<TracerProviderBuilder> configureBuilder)
	{
		Guard.ThrowIfNull(builder);
		Guard.ThrowIfNull(configuration);
		Guard.ThrowIfNull(configureBuilder);

		var builderOptions = Diagnostics.CreateBuilderOptions(builder, configuration, configureBuilder);

		return WithElasticDefaultsCore(builder, new(configuration), null, null, builderOptions);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	internal static TracerProviderBuilder WithElasticDefaultsCore(
		this TracerProviderBuilder builder,
		CompositeElasticOpenTelemetryOptions? options,
		ElasticOpenTelemetryComponents? components,
		IServiceCollection? services,
		in BuilderOptions<TracerProviderBuilder> builderOptions) =>
			SignalBuilder.WithElasticDefaults(builder, Defaults, options, components, services, builderOptions);

	private sealed class TraceDefaults : SignalDefaults<TracerProviderBuilder>
	{
		internal override Signals Signal => Signals.Traces;

		internal override void WithSignal(IOpenTelemetryBuilder builder, Action<TracerProviderBuilder> configure) =>
			builder.WithTracing(configure);

		internal override void ConfigureServices(TracerProviderBuilder builder, Action<IServiceCollection> configure) =>
			builder.ConfigureServices(configure);

		internal override void ConfigureResource(TracerProviderBuilder builder, BuilderState builderState, IServiceCollection? services) =>
			builder.ConfigureResource(r => r.WithElasticDefaults(builderState, services));

		internal override void AddOtlpExporter(TracerProviderBuilder builder) => builder.AddOtlpExporter();

		[UnconditionalSuppressMessage("ReflectionAnalysis", "IL2026", Justification = "The call to AssemblyScanning.AddInstrumentationViaReflection` " +
			"is guarded by a RuntimeFeature.IsDynamicCodeSupported` check and, therefore, this method is safe to call in AoT scenarios.")]
		internal override void ConfigureSignal(BuilderContext<TracerProviderBuilder> builderContext)
		{
			var builder = builderContext.Builder;
			var builderState = builderContext.BuilderState;
			var components = builderState.Components;
			var logger = components.Logger;

#if NET
			// FullName may return null so we fallback to Name when required.
			var tracerProviderBuilderName = builder.GetType().FullName ?? builder.GetType().Name;

			// .NET 9 introduced semantic convention compatible instrumentation in System.Net.Http so it's recommended to no longer
			// use the contrib instrumentation. We don't bring in the dependency for .NET 9+. However, if the consuming app depends
			// on it, it will be assumed that the user prefers it and therefore we allow the assembly scanning to add it. We don't
			// add the native source to avoid doubling up on spans.
			if (SignalBuilder.InstrumentationAssemblyExists("OpenTelemetry.Instrumentation.Http.dll"))
			{
				logger.LogHttpInstrumentationFound("trace", tracerProviderBuilderName, builderState.InstanceIdentifier);

				if (!RuntimeFeature.IsDynamicCodeSupported)
					logger.LogWarning("The OpenTelemetry.Instrumentation.Http.dll was found alongside the executing assembly. " +
						"When using Native AOT publishing on .NET, the trace instrumentation is not registered automatically. Either register it manually, " +
						"or remove the dependency so that the native `System.Net.Http` instrumentation (available in .NET 9) is observed instead.");
			}
			else
			{
				ElasticTracerProviderBuilderExtensions.AddActivitySourceWithLogging(builder, logger, "System.Net.Http", builderState.InstanceIdentifier);
			}
#endif

			ElasticTracerProviderBuilderExtensions.AddActivitySourceWithLogging(builder, logger, "Elastic.Transport", builderState.InstanceIdentifier);

#if NET
			if (RuntimeFeature.IsDynamicCodeSupported)
#endif
			{
				SignalBuilder.AddInstrumentationViaReflection(builder, components, ContribTraceInstrumentation.GetReflectionInstrumentationAssemblies(), builderState.InstanceIdentifier);

				// This is special-cased because we need to register additional options to ensure we capture exceptions by default
				// This improves the UI experience as requests which cause an exception are highlighted in the UI and users can view the
				// log generated from the span event.
				AddAspNetCoreInstrumentation(builder, builderState);

#if NETFRAMEWORK
				// Special-cased: instrumentation registration is gated by assembly scanning, whereas EDOT's capture options
				// configuration is independent of it so that manually registered instrumentation also captures headers.
				AddAspNetInstrumentation(builder, builderState);
				ConfigureAspNetHeaderCapture(builder, builderState);
#endif
			}

			ElasticTracerProviderBuilderExtensions.AddElasticProcessorsCore(builder, builderState, null, builderContext.Services);
		}
	}

	[UnconditionalSuppressMessage("DynamicCode", "IL2026", Justification = "The call to this method is guarded by a RuntimeFeature.IsDynamicCodeSupported` " +
		"check and therefore this method is safe to call in AoT scenarios.")]
	[UnconditionalSuppressMessage("DynamicCode", "IL3050", Justification = "The call to this method is guarded by a RuntimeFeature.IsDynamicCodeSupported` " +
		"check and therefore this method is safe to call in AoT scenarios.")]
	[UnconditionalSuppressMessage("DynamicallyAccessMembers", "IL2075", Justification = "The call to this method is guarded by a RuntimeFeature.IsDynamicCodeSupported` " +
		"check and therefore this method is safe to call in AoT scenarios.")]
	private static void AddAspNetCoreInstrumentation(TracerProviderBuilder builder, BuilderState builderState)
	{
		if (builderState.Components.Options.SkipInstrumentationAssemblyScanning)
			return;

		var logger = builderState.Components.Logger;

		const string tracerProviderBuilderExtensionsTypeName = "OpenTelemetry.Trace.AspNetCoreInstrumentationTracerProviderBuilderExtensions";
		const string aspNetCoreTraceInstrumentationOptionsTypeName = "OpenTelemetry.Instrumentation.AspNetCore.AspNetCoreTraceInstrumentationOptions";
		const string extensionMethodName = "AddAspNetCoreInstrumentation";
		const string assemblyName = "OpenTelemetry.Instrumentation.AspNetCore";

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

			var methodInfo = tracerProviderBuilderExtensionsType.GetMethod(extensionMethodName, BindingFlags.Static | BindingFlags.Public,
				Type.DefaultBinder, [typeof(TracerProviderBuilder), typeof(Action<>).MakeGenericType(optionsType)], null);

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

	/// <summary>
	/// Assigns the chained exception enricher to the contrib ASP.NET Core options. Runs when contrib resolves its
	/// options, so it must never throw: a missing accessor (for example removed by trimming), an unexpected delegate
	/// type or any other failure leaves the options unchanged.
	/// </summary>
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

	/// <summary>
	/// Chains an exception enricher after <paramref name="prior"/>. It records the exception unless the prior delegate
	/// adds an exception event during this invocation, and sets <c>exception.source</c> only when that tag is absent.
	/// </summary>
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

#if NETFRAMEWORK
	private const string AspNetAssemblyName = "OpenTelemetry.Instrumentation.AspNet";
	private const string AspNetOptionsTypeName = "OpenTelemetry.Instrumentation.AspNet.AspNetTraceInstrumentationOptions";

	// Registers contrib ASP.NET instrumentation when assembly scanning is enabled. Capture options are configured
	// independently by ConfigureAspNetHeaderCapture; no EDOT callback is passed to contrib here so delegates cannot be wrapped twice.
	private static void AddAspNetInstrumentation(TracerProviderBuilder builder, BuilderState builderState)
	{
		if (builderState.Components.Options.SkipInstrumentationAssemblyScanning)
			return;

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
	private static void ConfigureAspNetHeaderCapture(TracerProviderBuilder builder, BuilderState builderState)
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

			Action<object> configureOptions = options => ChainAspNetHeaderCaptureEnrichers(options, components);

			builder.ConfigureServices(services =>
			{
				try
				{
					configureMethod.Invoke(null, [services, configureOptions]);
				}
				catch (Exception ex)
				{
					TryLogError(() => logger.LogAspNetHeaderCaptureEnricherInstallationFailed(ex));
				}
			});
		}
		catch (Exception ex)
		{
			TryLogError(() => logger.LogAspNetHeaderCaptureEnricherInstallationFailed(ex));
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
	internal static void ChainAspNetHeaderCaptureEnrichers(object options, ElasticOpenTelemetryComponents components)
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
				AspNetHttpCapture.UsingIntegratedPipeline);

			requestEnricherProperty.SetValue(options, requestEnricher);
			responseEnricherProperty.SetValue(options, responseEnricher);

			logger.LogAspNetHeaderCaptureDelegatesInstalled(priorRequestEnricher is not null, priorResponseEnricher is not null);
		}
		catch (Exception ex)
		{
			// Never let EDOT break contrib's options resolution, and so application startup.
			TryLogError(() => logger.LogAspNetHeaderCaptureEnricherInstallationFailed(ex));
		}
	}
#endif
}
