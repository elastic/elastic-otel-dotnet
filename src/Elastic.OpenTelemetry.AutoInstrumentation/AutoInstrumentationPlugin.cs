// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Core;
using Elastic.OpenTelemetry.Diagnostics;
using Elastic.OpenTelemetry.Exporters;
#if NETFRAMEWORK
using Elastic.OpenTelemetry.Instrumentation.Http;
using OpenTelemetry.Instrumentation.AspNet;
#endif
#if NET
using System.Reflection;
using Elastic.OpenTelemetry.Instrumentation.Http;
using OpenTelemetry.Instrumentation.AspNetCore;
#endif
using Elastic.OpenTelemetry.Resources;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.AutoInstrumentation.PluginApi;
using OpenTelemetry.AutoInstrumentation.PluginApi.Telemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Elastic.OpenTelemetry;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Elastic Distribution of OpenTelemetry .NET plugin for Auto Instrumentation.
/// <para>Ensures all signals are rich enough to report to Elastic.</para>
/// </summary>
public class AutoInstrumentationPlugin :
	IPlugin,
	ITelemetryPlugin,
	IConfigureTracesOptions<OtlpExporterOptions>,
	IConfigureMetricsOptions<OtlpExporterOptions>,
	IConfigureMetricsOptions<MetricReaderOptions>,
	IConfigureLogsOptions<OtlpExporterOptions>,
	IConfigureLogsOptions<OpenTelemetryLoggerOptions>
#if NETFRAMEWORK
	, IConfigureTracesOptions<AspNetTraceInstrumentationOptions>
#endif
#if NET
	, IConfigureTracesOptions<AspNetCoreTraceInstrumentationOptions>
#endif
{
	// NOTE: We don't use nameof + string interpolation for the bootstrap log messages.
	// This avoids cluttering the bootstrap failure path with a check to see if bootstrap logging is enabled.
	// This class will change rarely so the risk of renaming issues is low.

	private static readonly ElasticOpenTelemetryComponents Components;

	static AutoInstrumentationPlugin()
	{
		try
		{
			BootstrapLogger.LogWithStackTrace("AutoInstrumentationPlugin: Initializing via static constructor");
			Components = ElasticOpenTelemetry.Bootstrap(SdkActivationMethod.AutoInstrumentation, new(), null);
			Components.Logger.LogDebug("AutoInstrumentationPlugin: Static constructor completed successfully");
		}
		catch (Exception ex)
		{
			BootstrapLogger.Log($"AutoInstrumentationPlugin: Static constructor failed with exception: {ex}");
			BootstrapLogger.LogWithStackTrace($"Stack trace: {ex.StackTrace}");

			// Throw a new exception that wraps the original with more context.
			// This will appear in the OTEL auto-instrumentation logs, likely the StartupHook log for .NET targets.
			throw new InvalidOperationException(
				$"AutoInstrumentationPlugin initialization failed. " +
				$"Original error: {ex.Message}",
				ex);
		}
	}

	/// <inheritdoc />
	public void Initializing() =>
		Components.Logger.LogDebug("AutoInstrumentationPlugin: Initializing invoked");

	/// <inheritdoc />
	public void Initialized() =>
		Components.Logger.LogDebug("AutoInstrumentationPlugin: Initialized invoked");

	/// <inheritdoc />
	public void TracerProviderInitialized(TracerProvider tracerProvider) =>
		Components.Logger.LogDebug("AutoInstrumentationPlugin: TracerProviderInitialized invoked");

	/// <inheritdoc />
	public void MeterProviderInitialized(MeterProvider meterProvider) =>
		Components.Logger.LogDebug("AutoInstrumentationPlugin: MeterProviderInitialized invoked");

	/// <summary>
	/// Configure Resource Builder for Logs, Metrics and Traces
	/// </summary>
	/// <param name="builder"><see cref="ResourceBuilder"/> to configure</param>
	/// <returns>Returns <see cref="ResourceBuilder"/> for chaining.</returns>
	public ResourceBuilder ConfigureResource(ResourceBuilder builder)
	{
		Components.Logger.LogDebug("AutoInstrumentationPlugin: ConfigureResource invoked");
		builder.WithElasticDefaultsCore(Components, null, null);
		return builder;
	}

	/// <summary>
	/// To configure tracing SDK before Auto Instrumentation configured SDK.
	/// </summary>
	public TracerProviderBuilder BeforeConfigureTracerProvider(TracerProviderBuilder builder)
	{
		var logger = Components.Logger;
		logger.LogDebug("AutoInstrumentationPlugin: BeforeConfigureTracerProvider invoked");

		try
		{
			logger.LogInformation("Configuring Elastic Distribution of OpenTelemetry .NET defaults for tracing auto-instrumentation.");

			ElasticTracerProviderBuilderExtensions.AddElasticProcessorsCore(builder, null, Components, null);

			logger.LogConfiguredSignalProvider("Traces", nameof(TracerProviderBuilder), "<n/a>");

			return builder;
		}
		catch (Exception ex)
		{
			logger.LogError(new EventId(520, "AutoInstrumentationTracerFailure"), ex,
				"Failed to register EDOT defaults for tracing auto-instrumentation to the TracerProviderBuilder.");
		}

		return builder;
	}

	/// <inheritdoc />
	public MeterProviderBuilder BeforeConfigureMeterProvider(MeterProviderBuilder builder) => builder;

	/// <inheritdoc />
	public TracerProviderBuilder AfterConfigureTracerProvider(TracerProviderBuilder builder) => builder;

	/// <inheritdoc />
	public MeterProviderBuilder AfterConfigureMeterProvider(MeterProviderBuilder builder) => builder;

	/// <summary>
	/// Configure traces OTLP exporter options.
	/// </summary>
	/// <param name="options">Otlp options.</param>
	public void ConfigureTracesOptions(OtlpExporterOptions options)
	{
		Components.Logger.LogDebug("AutoInstrumentationPlugin: ConfigureTracesOptions(OtlpExporterOptions) invoked");
		ConfigureOtlpExporter(options, "traces");
	}

#if NETFRAMEWORK
	/// <summary>
	/// Chains the Elastic HTTP header and request body capture enrichers onto the ASP.NET trace instrumentation options.
	/// </summary>
	/// <remarks>
	/// The auto-instrumentation assigns its own header enrichers before invoking this hook, so they always run
	/// first. The options are left untouched unless header or request body capture is configured or OpAMP is enabled.
	/// </remarks>
	/// <param name="options">ASP.NET trace instrumentation options.</param>
	public void ConfigureTracesOptions(AspNetTraceInstrumentationOptions options)
	{
		var logger = Components.Logger;
		logger.LogDebug("AutoInstrumentationPlugin: ConfigureTracesOptions(AspNetTraceInstrumentationOptions) invoked");

		try
		{
			if (!Components.ShouldRegisterHttpServerCapture())
				return;

			var priorRequestEnricher = options.EnrichWithHttpRequest;
			var priorResponseEnricher = options.EnrichWithHttpResponse;

			options.EnrichWithHttpRequest = AspNetHttpCapture.CreateRequestEnricher(Components.HttpServerCapture, logger, priorRequestEnricher);
			options.EnrichWithHttpResponse = AspNetHttpCapture.CreateResponseEnricher(Components.HttpServerCapture, logger, priorResponseEnricher,
				AspNetHttpCapture.UsingIntegratedPipeline, AspNetHttpCapture.CurrentContext);

			logger.LogAspNetHttpCaptureEnrichersInstalled(priorRequestEnricher is not null, priorResponseEnricher is not null);
		}
		catch (Exception ex)
		{
			try
			{
				logger.LogAspNetHttpCaptureEnricherInstallationFailed(ex);
			}
			catch
			{
				// Diagnostics must never fail options configuration.
			}
		}
	}
#endif

#if NET
	/// <summary>
	/// Chains the Elastic HTTP header and request body capture enrichers onto the ASP.NET Core trace instrumentation options.
	/// </summary>
	/// <remarks>
	/// The auto-instrumentation assigns its own header enrichers before invoking this hook, so they always run first. The
	/// hook is only invoked once ASP.NET Core is loaded. The enrichers capture onto the Activity the instrumentation exports,
	/// including one it creates in place of the hosting Activity. The options are left untouched unless header or request
	/// body capture is configured or OpAMP is enabled.
	/// </remarks>
	/// <param name="options">ASP.NET Core trace instrumentation options.</param>
	public void ConfigureTracesOptions(AspNetCoreTraceInstrumentationOptions options)
	{
		var logger = Components.Logger;
		logger.LogDebug("AutoInstrumentationPlugin: ConfigureTracesOptions(AspNetCoreTraceInstrumentationOptions) invoked");

		try
		{
			if (!Components.ShouldRegisterHttpServerCapture())
				return;

			// Resolved here, not in static fields, which every application would initialize: the properties are typed with
			// HttpRequest and HttpResponse, which a console application cannot load. Named through nameof, so the plugin
			// names no ASP.NET Core type.
			var optionsType = typeof(AspNetCoreTraceInstrumentationOptions);
			var requestEnricherProperty = optionsType.GetProperty(nameof(AspNetCoreTraceInstrumentationOptions.EnrichWithHttpRequest), BindingFlags.Public | BindingFlags.Instance);
			var responseEnricherProperty = optionsType.GetProperty(nameof(AspNetCoreTraceInstrumentationOptions.EnrichWithHttpResponse), BindingFlags.Public | BindingFlags.Instance);

			AspNetCoreHttpCapture.InstallEnrichers(options, requestEnricherProperty, responseEnricherProperty, Components.HttpServerCapture, logger);
		}
		catch (Exception ex)
		{
			try
			{
				logger.LogAspNetCoreHttpCaptureEnricherInstallationFailed(ex);
			}
			catch
			{
				// Diagnostics must never fail options configuration.
			}
		}
	}
#endif

	/// <summary>
	/// Configure metrics OTLP exporter options
	/// </summary>
	/// <param name="options">Otlp options</param>
	public void ConfigureMetricsOptions(OtlpExporterOptions options)
	{
		Components.Logger.LogDebug("AutoInstrumentationPlugin: ConfigureMetricsOptions(OtlpExporterOptions) invoked");
		ConfigureOtlpExporter(options, "metrics");
	}

	/// <summary>
	/// Configure metrics OTLP exporter options
	/// </summary>
	/// <param name="options">Otlp options</param>
	public void ConfigureMetricsOptions(MetricReaderOptions options)
	{
		var logger = Components.Logger;
		logger.LogDebug("AutoInstrumentationPlugin: ConfigureMetricsOptions(MetricReaderOptions) invoked");
		MetricReaderDefaults.ProfilerMetricReaderOptions(options);
		logger.LogInformation("Configured Elastic Distribution of OpenTelemetry .NET defaults for metrics auto-instrumentation.");
	}

	/// <summary>
	/// Configure logging OTLP exporter options.
	/// </summary>
	/// <param name="options">Otlp options.</param>
	public void ConfigureLogsOptions(OtlpExporterOptions options)
	{
		Components.Logger.LogDebug("AutoInstrumentationPlugin: ConfigureLogsOptions(OtlpExporterOptions) invoked");
		ConfigureOtlpExporter(options, "logs");
	}

	/// <summary>
	/// To configure logs SDK (the method name is the same as for other logs options).
	/// </summary>
	public void ConfigureLogsOptions(OpenTelemetryLoggerOptions options)
	{
		Components.Logger.LogDebug("AutoInstrumentationPlugin: ConfigureLogsOptions(OpenTelemetryLoggerOptions) invoked");
		options.WithElasticDefaults(Components.Logger);
	}

	private static void ConfigureOtlpExporter(OtlpExporterOptions options, string signal)
	{
		options.ConfigureElasticUserAgent();
		Components.Logger.LogConfiguredOtlpExporterOptions(signal);
	}
}
