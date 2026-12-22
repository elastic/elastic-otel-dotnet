// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Core;
using Elastic.OpenTelemetry.Instrumentation.Http;
using Microsoft.Extensions.Logging;

#if NET || NETSTANDARD2_1
using System.Runtime.CompilerServices;
#endif

namespace Elastic.OpenTelemetry.Diagnostics;

internal static partial class LoggerMessages
{
	// NOTES:
	// - The IDs and EventNames should ideally not change to ensure consistency in log querying.
	// - Avoid using LogLevel.Trace as this level doesn't align well with the upstream diagnostic levels.

	[LoggerMessage(EventId = 1, EventName = "BootstrapInvoked", Level = LogLevel.Debug, Message = "Bootstrap has been invoked {InvocationCount} times.")]
	public static partial void LogBootstrapInvoked(this ILogger logger, int invocationCount);

	[LoggerMessage(EventId = 2, EventName = "ComponentsCreated", Level = LogLevel.Debug, Message = "Elastic OpenTelemetry components created. {newline}{StackTrace}")]
	public static partial void LogComponentsCreated(this ILogger logger, string newline, StackTrace stackTrace);

	[LoggerMessage(EventId = 3, EventName = "SharedComponentsReused", Level = LogLevel.Debug, Message = "Reusing existing shared components.")]
	public static partial void LogSharedComponentsReused(this ILogger logger);

	[LoggerMessage(EventId = 4, EventName = "SharedComponentsNotReused", Level = LogLevel.Debug, Message = "Unable to reuse existing shared components as the provided " +
		"`CompositeElasticOpenTelemetryOptions` do not match.", SkipEnabledCheck = true)]
	public static partial void LogSharedComponentsNotReused(this ILogger logger);

	[LoggerMessage(EventId = 5, EventName = "ServiceCollectionComponentsReused", Level = LogLevel.Debug, Message = "Reusing existing components on IServiceCollection.")]
	public static partial void LogServiceCollectionComponentsReused(this ILogger logger);

	[LoggerMessage(EventId = 6, EventName = "NoExistingComponents", Level = LogLevel.Debug, Message = "No existing components have been found for the {BuilderName} (instance:{BuilderInstanceId}).")]
	public static partial void LogNoExistingComponents(this ILogger logger, string builderName, string builderInstanceId);

	[LoggerMessage(EventId = 7, EventName = "StoringBuilderState", Level = LogLevel.Debug, Message = "Storing state for the current {BuilderName} (instance:{BuilderInstanceId}).")]
	public static partial void LogStoringBuilderState(this ILogger logger, string builderName, string builderInstanceId);

	[LoggerMessage(EventId = 8, EventName = "MultipleWithElasticDefaultsCalls", Level = LogLevel.Warning, Message = "The `WithElasticDefaults` method has been called {CallCount} " +
		"times across all {Target} instances. This method is generally expected to be invoked on a single builder instance. Consider reviewing its usage.")]
	public static partial void LogMultipleWithElasticDefaultsCallsWarning(this ILogger logger, int callCount, string target);

	[LoggerMessage(EventId = 9, EventName = "MultipleAddElasticProcessorsCalls", Level = LogLevel.Warning, Message = "The `AddElasticProcessors` method has been called {CallCount} " +
		"times across all TracerProviderBuilder instances. This method is generally expected to be invoked on a single builder instance. Consider reviewing its usage.")]
	public static partial void LogMultipleAddElasticProcessorsCallsWarning(this ILogger logger, int callCount);

	[LoggerMessage(EventId = 10, EventName = "AddingResourceAttribute", Level = LogLevel.Debug, Message = "Adding resource attribute '{AttributeName}' with value '{AttributeValue}' to " +
		"the ResourceBuilder (instance:{BuilderInstanceId}).")]
	public static partial void LogAddingResourceAttribute(this ILogger logger, string attributeName, string attributeValue, string builderInstanceId);

	[LoggerMessage(EventId = 11, EventName = "ResourceBuilderWithElasticDefaultsMultipleCalls", Level = LogLevel.Debug, Message = "The `WithElasticDefaults` method has been called {CallCount} " +
		"times across all {Target} instances.")]
	public static partial void LogWithElasticDefaultsCallCount(this ILogger logger, int callCount, string target);

	[LoggerMessage(EventId = 12, EventName = "ConfiguredOtlpExporterOptions", Level = LogLevel.Debug, Message = "The `OtlpExporterOptions` for {Signal} have been configured to use the" +
		" `UserAgentProductIdentifier` to set the EDOT .NET user agent.")]
	public static partial void LogConfiguredOtlpExporterOptions(this ILogger logger, string signal);

	[LoggerMessage(EventId = 13, EventName = "AssemblyIntrospectionFailed", Level = LogLevel.Warning,
		Message = "Failed to log loaded assembly.")]
	internal static partial void LogAssemblyIntrospectionFailed(this ILogger logger, Exception ex);

	[LoggerMessage(EventId = 14, EventName = "EndOfLifeRuntime", Level = LogLevel.Warning, Message = "The runtime '{Runtime}' is {Reason}. It is past end of life and not supported by " +
		"EDOT .NET. Upgrade to .NET {MinimumDotNet} or later, or .NET Framework 4.6.2 or later.")]
	internal static partial void LogEndOfLifeRuntime(this ILogger logger, string runtime, string reason, int minimumDotNet);

	[LoggerMessage(EventId = 15, EventName = "EndOfLifeRuntimeApproximate", Level = LogLevel.Warning, Message = "The runtime '{Runtime}' appears to be unsupported based on its build number. " +
		"Ensure that you are running .NET Framework 4.6.2 or newer.")]
	internal static partial void LogEndOfLifeRuntimeApproximate(this ILogger logger, string runtime);



	[LoggerMessage(EventId = 20, EventName = "ConfiguredSignalProvider", Level = LogLevel.Debug, Message = "Configured EDOT defaults for {Signal} via the {ProviderBuilderType} (instance:{BuilderInstanceId}).")]
	public static partial void LogConfiguredSignalProvider(this ILogger logger, string signal, string providerBuilderType, string builderInstanceId);

	[LoggerMessage(EventId = 21, EventName = "SkippedOtlpExporter", Level = LogLevel.Information, Message = "Skipped OTLP exporter for {Signal} based on the provided `ElasticOpenTelemetryOptions` " +
		"via the {ProviderBuilderType} (instance:{BuilderInstanceId}).")]
	public static partial void LogSkippedOtlpExporter(this ILogger logger, string signal, string providerBuilderType, string builderInstanceId);

	[LoggerMessage(EventId = 22, EventName = "ProviderBuilderSignalDisabled", Level = LogLevel.Information, Message = "Skipped configuring and setting EDOT defaults for {Signal} on {ProviderBuilderType}" +
		"(instance:{BuilderInstanceId}), as these have been disabled via configuration.")]
	public static partial void LogSignalDisabled(this ILogger logger, string signal, string providerBuilderType, string builderInstanceId);

	[LoggerMessage(EventId = 23, EventName = "SkippingBootstrap", Level = LogLevel.Warning, Message = "Skipping EDOT bootstrap and provider configuration because the `Signals` configuration is set to `None`. " +
		"This likely represents a misconfiguration. If you do not want to use the EDOT for any signals, avoid calling `AddElasticOpenTelemetry` or `WithElasticDefaults` on the builder.")]
	public static partial void LogSkippingBootstrapWarning(this ILogger logger);

	[LoggerMessage(EventId = 24, EventName = "BuilderAlreadyConfigured", Level = LogLevel.Debug, Message = "The {ProviderBuilderType} (instance:{BuilderInstanceId}) has already been configured with EDOT defaults.")]
	public static partial void LogBuilderAlreadyConfigured(this ILogger logger, string providerBuilderType, string builderInstanceId);

	[LoggerMessage(EventId = 25, EventName = "ConfiguringBuilder", Level = LogLevel.Information, Message = "Configuring the {ProviderBuilderType} (instance:{BuilderInstanceId}) with EDOT defaults.")]
	public static partial void LogConfiguringBuilder(this ILogger logger, string providerBuilderType, string builderInstanceId);

	[LoggerMessage(EventId = 26, EventName = "AddedOtlpExporter", Level = LogLevel.Debug, Message = "Added OTLP exporter for {Signal} for {ProviderBuilderType} (instance:{BuilderInstanceId}).")]
	public static partial void LogAddedOtlpExporter(this ILogger logger, string signal, string providerBuilderType, string builderInstanceId);

	[LoggerMessage(EventId = 27, EventName = "InvokedConfigureAction", Level = LogLevel.Debug, Message = "Invoked user-provided builder configuration action on" +
		" the {ProviderBuilderType} (instance:{BuilderInstanceId}).")]
	public static partial void LogInvokedConfigureAction(this ILogger logger, string providerBuilderType, string builderInstanceId);

	[LoggerMessage(EventId = 28, EventName = "DeferredOtlpExporter", Level = LogLevel.Debug, Message = "Deferred adding OTLP exporter on {ProviderBuilderType} (instance:{BuilderInstanceId}).")]
	public static partial void LogDeferredOtlpExporter(this ILogger logger, string providerBuilderType, string builderInstanceId);

	[LoggerMessage(EventId = 29, EventName = "OptionsDifferFromThoseInUse", Level = LogLevel.Warning, Message = "The {ProviderBuilderType} (instance:{BuilderInstanceId}) " +
		"was configured with options that differ from the options already in use. The options of the first call apply, so the options of this call are ignored. " +
		"The user-provided configuration callback of this call, if any, still runs.")]
	public static partial void LogOptionsDifferFromThoseInUse(this ILogger logger, string providerBuilderType, string builderInstanceId);



	[LoggerMessage(EventId = 30, EventName = "LocatedInstrumentationAssembly", Level = LogLevel.Debug, Message = "Located {AssemblyFilename} in {Path}.")]
	public static partial void LogLocatedInstrumentationAssembly(this ILogger logger, string assemblyFilename, string path);

	[LoggerMessage(EventId = 31, EventName = "AddedInstrumentation", Level = LogLevel.Debug, Message = "Added contrib instrumentation '{InstrumentationName}' " +
		"to {ProviderBuilderType} (instance:{BuilderInstanceId}).")]
	public static partial void LogAddedInstrumentation(this ILogger logger, string instrumentationName, string providerBuilderType, string builderInstanceId);

	[LoggerMessage(EventId = 32, EventName = "HttpInstrumentationFound", Level = LogLevel.Debug, Message = "The contrib HTTP instrumentation library was located alongside the executing assembly. " +
		"Skipping adding native {InstrumentationType} instrumentation from the 'System.Net.Http' ActivitySource to '{ProviderBuilderType}' (instance:{BuilderInstanceId}).")]
	public static partial void LogHttpInstrumentationFound(this ILogger logger, string instrumentationType, string providerBuilderType, string builderInstanceId);

	[LoggerMessage(EventId = 33, EventName = "RuntimeInstrumentationFound", Level = LogLevel.Debug, Message = "The contrib runtime instrumentation library was located alongside the executing assembly. " +
		"Skipping adding native metric instrumentation from the 'System.Runtime' ActivitySource.")]
	public static partial void LogRuntimeInstrumentationFound(this ILogger logger);

	[LoggerMessage(EventId = 34, EventName = "AddedInstrumentationViaReflection", Level = LogLevel.Debug, Message = "Added contrib instrumentation '{InstrumentationName}' to " +
		"{ProviderBuilderType} (instance:{BuilderInstanceIdentifier}) via reflection.")]
	public static partial void LogAddedInstrumentationViaReflection(this ILogger logger, string instrumentationName, string providerBuilderType, string builderInstanceIdentifier);

	[LoggerMessage(EventId = 35, EventName = "UnableToFindTypeViaReflection", Level = LogLevel.Debug, Message = "Unable to find {FullyQualifiedTypeName} in {AssemblyFullName}.")]
	public static partial void LogUnableToFindType(this ILogger logger, string fullyQualifiedTypeName, string assemblyFullName);

	[LoggerMessage(EventId = 36, EventName = "UnableToFindMethodViaReflection", Level = LogLevel.Warning, Message = "Unable to find the {FullyQualifiedTypeName}.{MethodName} extension " +
		"method in {AssemblyFullName}.")]
	public static partial void LogUnableToFindMethodWarning(this ILogger logger, string fullyQualifiedTypeName, string methodName, string assemblyFullName);

	[LoggerMessage(EventId = 37, EventName = "InvalidBaseDirectory", Level = LogLevel.Warning, Message = "The result of `AppContext.BaseDirectory` was null or empty. Unable to " +
		"perform instrumentation assembly scanning.")]
	public static partial void LogBaseDirectoryWarning(this ILogger logger);

	[LoggerMessage(EventId = 38, EventName = "SkippingAssemblyScanning", Level = LogLevel.Debug, Message = "Skipping instrumentation assembly scanning on " +
		"{ProviderBuilderType} (instance:{BuilderInstanceId}) because it is disabled in configuration.")]
	public static partial void LogSkippingAssemblyScanning(this ILogger logger, string providerBuilderType, string builderInstanceId);

	[LoggerMessage(EventId = 39, EventName = "AddedResourceDetectorViaReflection", Level = LogLevel.Debug, Message = "Added contrib resource detector '{InstrumentationName}' to " +
	"{ProviderBuilderType} (instance:{BuilderInstanceIdentifier}) via reflection.")]
	public static partial void LogAddedResourceDetectorViaReflection(this ILogger logger, string instrumentationName, string providerBuilderType, string builderInstanceIdentifier);



	[LoggerMessage(EventId = 40, EventName = "ProcessorAdded", Level = LogLevel.Debug, Message = "Added '{ProcessorTypeName}' processor to TracerProviderBuilder (instance:{BuilderInstanceId}).")]
	public static partial void LogProcessorAdded(this ILogger logger, string processorTypeName, string builderInstanceId);

	[LoggerMessage(EventId = 41, EventName = "MeterAdded", Level = LogLevel.Debug, Message = "Added '{MeterName}' meter to MeterProviderBuilder (instance:{BuilderInstanceId}).")]
	public static partial void LogMeterAdded(this ILogger logger, string meterName, string builderInstanceId);

	[LoggerMessage(EventId = 42, EventName = "ActivitySourceAdded", Level = LogLevel.Debug, Message = "Added '{ActivitySource}' to TracerProviderBuilder (instance:{BuilderInstanceId}).")]
	public static partial void LogActivitySourceAdded(this ILogger logger, string activitySource, string builderInstanceId);

	[LoggerMessage(EventId = 43, EventName = "ResourceDetectorAdded", Level = LogLevel.Debug, Message = "Added '{ResourceDetector}' to ResourceBuilder (instance:{BuilderInstanceId}).")]
	public static partial void LogResourceDetectorAdded(this ILogger logger, string resourceDetector, string builderInstanceId);

	[LoggerMessage(EventId = 44, EventName = "ContribInstrumentationNotRegisteredOnNativeAot", Level = LogLevel.Warning, Message = "The {ContribAssembly} was found alongside " +
		"the executing assembly. When using Native AOT publishing on .NET, the {Signal} instrumentation is not registered automatically. Either register it manually, " +
		"or remove the dependency so that the native `{NativeInstrumentation}` instrumentation is observed instead.")]
	public static partial void LogContribInstrumentationNotRegisteredOnNativeAot(this ILogger logger, string contribAssembly, string signal, string nativeInstrumentation);



	[LoggerMessage(EventId = 50, EventName = "FoundTag", Level = LogLevel.Debug, Message = "{ProcessorName} found '{AttributeName}' attribute with value '{AttributeValue}' on the span.")]
	internal static partial void LogFoundTag(this ILogger logger, string processorName, string attributeName, object attributeValue);

	[LoggerMessage(EventId = 51, EventName = "SetTag", Level = LogLevel.Debug, Message = "{ProcessorName} set '{AttributeName}' attribute with value '{AttributeValue}' on the span.")]
	internal static partial void LogSetTag(this ILogger logger, string processorName, string attributeName, object attributeValue);





	[LoggerMessage(EventId = 70, EventName = "CompositeLoggerActivated", Level = LogLevel.Debug, Message = "CompositeLogger has been activated and drained {DeferredLogEntries} log entries.")]
	internal static partial void LogCompositeLoggerActivated(this ILogger logger, int deferredLogEntries);



	[LoggerMessage(EventId = 230, EventName = "HttpServerCaptureConfigured", Message = "HTTP server header capture is {CaptureState}. " +
		"Request headers: [{RequestHeaders}]. Response headers: [{ResponseHeaders}].")]
	internal static partial void LogHttpServerCaptureConfigured(this ILogger logger, LogLevel level, string captureState, string requestHeaders, string responseHeaders);

	[LoggerMessage(EventId = 231, EventName = "HttpServerCaptureAttached", Level = LogLevel.Debug, Message = "Discovered the 'Microsoft.AspNetCore' diagnostic listener " +
		"and subscribed the HTTP server header and request body capture observer.")]
	internal static partial void LogHttpServerCaptureAttached(this ILogger logger);

	[LoggerMessage(EventId = 232, EventName = "HttpServerCaptureCredentialHeader", Level = LogLevel.Warning, Message = "HTTP header capture is configured for the " +
		"credential header '{HeaderName}'. Its values are exported without redaction. Remove it from the capture list unless storing these values is intended.")]
	internal static partial void LogHttpServerCaptureCredentialHeader(this ILogger logger, string headerName);

	[LoggerMessage(EventId = 233, EventName = "HttpServerCaptureInvalidHeaderName", Level = LogLevel.Warning, Message = "Ignoring '{HeaderName}' configured in " +
		"'{SettingKey}' from [{Source}] because it is not a valid HTTP header name.")]
	internal static partial void LogHttpServerCaptureInvalidHeaderName(this ILogger logger, string headerName, string settingKey, ConfigSource source);

	[LoggerMessage(EventId = 234, EventName = "HttpServerCaptureWildcardIgnored", Level = LogLevel.Warning, Message = "Ignoring '*' configured in '{SettingKey}' " +
		"from [{Source}]. Capturing all headers is not supported; list each header name to capture.")]
	internal static partial void LogHttpServerCaptureWildcardIgnored(this ILogger logger, string settingKey, ConfigSource source);

	[LoggerMessage(EventId = 235, EventName = "HttpServerCaptureUnsupportedTarget", Level = LogLevel.Warning, Message = "HTTP capture settings are configured, " +
		"but this application uses the {TargetFramework} build of the Elastic Distribution of OpenTelemetry .NET, which does not support HTTP capture. " +
		"No HTTP headers or request bodies will be captured. HTTP capture requires .NET 10 or later, or .NET Framework 4.6.2 or later.")]
	internal static partial void LogHttpServerCaptureUnsupportedTarget(this ILogger logger, string targetFramework);

	[LoggerMessage(EventId = 236, EventName = "AspNetResponseHeaderCaptureUnavailable", Level = LogLevel.Warning, Message = "ASP.NET response header capture " +
		"is skipped because the IIS pipeline is not running in integrated mode. Request headers are still captured.")]
	internal static partial void LogAspNetResponseHeaderCaptureUnavailable(this ILogger logger);

	[LoggerMessage(EventId = 237, EventName = "AspNetHeaderCaptureDelegatesInstalled", Level = LogLevel.Debug, Message = "Installed ASP.NET header and request body capture enrichers. " +
		"Chained an existing request enricher: {ChainedRequestEnricher}. Chained an existing response enricher: {ChainedResponseEnricher}.")]
	internal static partial void LogAspNetHttpCaptureEnrichersInstalled(this ILogger logger, bool chainedRequestEnricher, bool chainedResponseEnricher);

	[LoggerMessage(EventId = 238, EventName = "HttpServerCaptureHandlerFailed", Level = LogLevel.Warning, Message = "HTTP server header or request body capture failed. " +
		"The request is unaffected; further capture failures are not logged.")]
	internal static partial void LogHttpServerCaptureHandlerFailed(this ILogger logger, Exception exception);

	[LoggerMessage(EventId = 239, EventName = "HttpServerCaptureConflictingPolicy", Level = LogLevel.Warning, Message = "The HTTP server header and request body capture policy of " +
		"components '{InstanceId}' (request headers [{RequestHeaders}], response headers [{ResponseHeaders}], request body {RequestBody}) differs from the live " +
		"components '{OtherInstanceId}' (request headers [{OtherRequestHeaders}], response headers [{OtherResponseHeaders}], request body {OtherRequestBody}). " +
		"Only one capture policy per process is supported. Providers observing the same server span can export the union of both policies' headers, and the " +
		"request body under either policy; this warning neither enforces nor isolates either policy.")]
	internal static partial void LogHttpServerCaptureConflictingPolicy(this ILogger logger, Guid instanceId, string requestHeaders, string responseHeaders,
		string requestBody, Guid otherInstanceId, string otherRequestHeaders, string otherResponseHeaders, string otherRequestBody);

	[LoggerMessage(EventId = 240, EventName = "AspNetCoreHeaderCaptureEnrichersInstalled", Level = LogLevel.Debug, Message = "Installed ASP.NET Core header " +
		"and request body capture enrichers. Chained an existing request enricher: {ChainedRequestEnricher}. Chained an existing response enricher: {ChainedResponseEnricher}.")]
	internal static partial void LogAspNetCoreHttpCaptureEnrichersInstalled(this ILogger logger, bool chainedRequestEnricher, bool chainedResponseEnricher);

	[LoggerMessage(EventId = 241, EventName = "AspNetCoreHeaderCaptureEnricherInstallationFailed", Level = LogLevel.Warning, Message = "Failed to install the " +
		"ASP.NET Core header and request body capture enrichers. Headers and request bodies are still captured from the hosting events, but request headers, or response headers " +
		"and the request body, can be missing when the ASP.NET Core instrumentation replaces the hosting span, for example for a new root span or a non-W3C propagator.")]
	internal static partial void LogAspNetCoreHttpCaptureEnricherInstallationFailed(this ILogger logger, Exception exception);

	[LoggerMessage(EventId = 245, EventName = "AspNetCoreExceptionEnricherConfigurationFailed", Level = LogLevel.Error,
		Message = "Failed to configure the ASP.NET Core exception enricher.")]
	internal static partial void LogAspNetCoreExceptionEnricherConfigurationFailed(this ILogger logger, Exception exception);

	[LoggerMessage(EventId = 246, EventName = "AspNetHeaderCaptureEnricherInstallationFailed", Level = LogLevel.Error,
		Message = "Failed to install ASP.NET header and request body capture enrichers.")]
	internal static partial void LogAspNetHttpCaptureEnricherInstallationFailed(this ILogger logger, Exception exception);

	[LoggerMessage(EventId = 247, EventName = "HttpServerCaptureUnexpectedPayload", Level = LogLevel.Debug, Message = "HTTP server header and request body capture skipped an ASP.NET Core " +
		"hosting event because its payload type '{PayloadType}' is not the expected HttpContext type '{ExpectedType}'. No headers or bodies are captured for such events; " +
		"further occurrences are not logged.")]
	internal static partial void LogHttpServerCaptureUnexpectedPayload(this ILogger logger, string payloadType, string expectedType);

	[LoggerMessage(EventId = 248, EventName = "HttpServerCaptureAsteriskIsLiteral", Level = LogLevel.Warning, Message = "The header name '{HeaderName}' configured in " +
		"'{SettingKey}' from [{Source}] contains '*', which is not a wildcard. It only matches a header with exactly that name; list each header name to capture.")]
	internal static partial void LogHttpServerCaptureAsteriskIsLiteral(this ILogger logger, string headerName, string settingKey, ConfigSource source);

	[LoggerMessage(EventId = 250, EventName = "HttpServerBodyCaptureConfigured", Message = "HTTP request body capture is {CaptureState}. " +
		"Enabled: {Enabled}. Scopes: [{Scopes}]. Max size: {MaxSize} bytes. HTTP media types: [{HttpMediaTypes}].")]
	internal static partial void LogHttpServerBodyCaptureConfigured(this ILogger logger, LogLevel level, string captureState, bool enabled, string scopes,
		int maxSize, string httpMediaTypes);

	[LoggerMessage(EventId = 251, EventName = "HttpServerBodyCaptureInvalidSetting", Level = LogLevel.Warning, Message = "Ignoring the value '{Value}' configured " +
		"in '{SettingKey}' from [{Source}] because it is not {AcceptedValues}. The value from a lower-precedence source, or the default, applies.")]
	internal static partial void LogHttpServerBodyCaptureInvalidSetting(this ILogger logger, string value, string settingKey, ConfigSource source, string acceptedValues);

	[LoggerMessage(EventId = 252, EventName = "HttpServerBodyCaptureInvalidMediaType", Level = LogLevel.Warning, Message = "Ignoring the media type pattern " +
		"'{Pattern}' configured in '{SettingKey}' from [{Source}] because it can never match a request: {Reason}.")]
	internal static partial void LogHttpServerBodyCaptureInvalidMediaType(this ILogger logger, string pattern, string settingKey, ConfigSource source, string reason);

	[LoggerMessage(EventId = 253, EventName = "HttpServerBodyCaptureSkipped", Level = LogLevel.Debug, Message = "HTTP request body capture skipped a request: {Reason}.")]
	internal static partial void LogHttpServerBodyCaptureSkipped(this ILogger logger, RequestBodyCaptureSkipReason reason);

	[LoggerMessage(EventId = 254, EventName = "HttpServerBodyCaptureFormMediaType", Level = LogLevel.Warning, Message = "HTTP request body capture matches the " +
		"form media type 'application/x-www-form-urlencoded'. Form bodies are captured as raw text with no redaction of field values such as passwords or tokens. " +
		"Remove the matching pattern from the HTTP media types unless storing these values is intended.")]
	internal static partial void LogHttpServerBodyCaptureFormMediaType(this ILogger logger);




	public static void LogDistroPreamble(this ILogger logger, SdkActivationMethod activationMethod, ElasticOpenTelemetryComponents components)
	{
		// This occurs once per initialisation, so we don't use `LoggerMessage`s.

		EndOfLifeRuntime.LogWarningIfEndOfLife(logger);

		if (!logger.IsEnabled(LogLevel.Information))
			return;

		logger.LogInformation("Elastic Distribution of OpenTelemetry (EDOT) .NET: {AgentInformationalVersion}", VersionHelper.InformationalVersion);

		if (components.Logger.LogFileEnabled)
		{
			logger.LogInformation("EDOT log file: {LogFilePath}", components.Logger.LogFilePath);
		}
		else
		{
			logger.LogInformation("EDOT log file: <disabled>");
		}

		if (logger.IsEnabled(LogLevel.Debug))
		{
			logger.LogDebug("Activation method: {ActivationMethod}", activationMethod.ToString());

#if NET11_0_OR_GREATER
			logger.LogDebug("Matched TFM: {TargetFrameworkMoniker}", "net11.0");
#elif NET10_0
			logger.LogDebug("Matched TFM: {TargetFrameworkMoniker}", "net10.0");
#elif NETSTANDARD2_0
			logger.LogDebug("Matched TFM: {TargetFrameworkMoniker}", "netstandard2.0");
#elif NETSTANDARD2_1
			logger.LogDebug("Matched TFM: {TargetFrameworkMoniker}", "netstandard2.1");
#elif NET462
			logger.LogDebug("Matched TFM: {TargetFrameworkMoniker}", "net462");
#else
			logger.LogDebug("Matched TFM: {TargetFrameworkMoniker}", "<unknown>");
#endif

			try
			{
				var process = Process.GetCurrentProcess();

				logger.LogDebug("Process ID: {ProcessId}", process.Id);
				logger.LogDebug("Process name: {ProcessName}", process.ProcessName);
				logger.LogDebug("Process started: {ProcessStartTime:O}", process.StartTime.ToUniversalTime());
				logger.LogDebug("Process working set: {WorkingSet} bytes", process.WorkingSet64);
				logger.LogDebug("Thread count: {ThreadCount}", process.Threads.Count);
			}
			catch (Exception ex)
			{
				// GetCurrentProcess can throw PlatformNotSupportedException
				if (BootstrapLogger.IsEnabled)
					BootstrapLogger.Log($"{nameof(LoggerMessage)}.{nameof(LogDistroPreamble)}: Unable to get current process information due to '{ex.Message}'.");
			}

#if NET
			logger.LogDebug("Process path: {ProcessPath}", Environment.ProcessPath);
#elif NETSTANDARD
			logger.LogDebug("Process path: {ProcessPath}", "<Not available on .NET Standard>");
#elif NETFRAMEWORK
			logger.LogDebug("Process path: {ProcessPath}", "<Not available on .NET Framework>");
#endif

			logger.LogDebug("Process architecture: {ProcessArchitecture}", RuntimeInformation.ProcessArchitecture);

			logger.LogDebug("Current AppDomain name: {AppDomainName}", AppDomain.CurrentDomain.FriendlyName);
			logger.LogDebug("Is default AppDomain: {IsDefaultAppDomain}", AppDomain.CurrentDomain.IsDefaultAppDomain());

			logger.LogDebug("Machine name: {MachineName}", Environment.MachineName);
			logger.LogDebug("Process username: {UserName}", Environment.UserName);
			logger.LogDebug("User domain name: {UserDomainName}", Environment.UserDomainName);
			logger.LogDebug("Application base directory: {BaseDirectory}", AppDomain.CurrentDomain.BaseDirectory);
			logger.LogDebug("Command current directory: {CurrentDirectory}", Environment.CurrentDirectory);
			logger.LogDebug("Processor count: {ProcessorCount}", Environment.ProcessorCount);
			logger.LogDebug("GC is server GC: {IsServerGC}", System.Runtime.GCSettings.IsServerGC);

			logger.LogDebug("OS architecture: {OSArchitecture}", RuntimeInformation.OSArchitecture);
			logger.LogDebug("OS description: {OSDescription}", RuntimeInformation.OSDescription);
			logger.LogDebug("OS version: {OSVersion}", Environment.OSVersion);

			logger.LogDebug(".NET framework: {FrameworkDescription}", RuntimeInformation.FrameworkDescription);
			logger.LogDebug("CLR version: {CLRVersion}", Environment.Version);

			logger.LogDebug("Current culture: {CurrentCulture}", CultureInfo.CurrentCulture.Name);
			logger.LogDebug("Current UI culture: {CurrentUICulture}", CultureInfo.CurrentUICulture.Name);
#if NETFRAMEWORK || NETSTANDARD2_0
			logger.LogDebug("Dynamic code supported: {IsDynamicCodeSupported}", true);
#else
			logger.LogDebug("Dynamic code supported: {IsDynamicCodeSupported}", RuntimeFeature.IsDynamicCodeSupported);
#endif

			string[] microsoftEnvironmentVariables =
			[
				EnvironmentVariables.DOTNET_RUNNING_IN_CONTAINER,
				"COR_ENABLE_PROFILING",
				"COR_PROFILER",
				"COR_PROFILER_PATH_32",
				"COR_PROFILER_PATH_64",
				"CORECLR_ENABLE_PROFILING",
				"CORECLR_PROFILER",
				"CORECLR_PROFILER_PATH",
				"CORECLR_PROFILER_PATH_32",
				"CORECLR_PROFILER_PATH_64",
				"ASPNETCORE_HOSTINGSTARTUPASSEMBLIES",
				"DOTNET_ADDITIONAL_DEPS",
				"DOTNET_SHARED_STORE",
				"DOTNET_STARTUP_HOOKS"
			];

			foreach (var variable in microsoftEnvironmentVariables)
			{
				var envVarValue = Environment.GetEnvironmentVariable(variable);

				if (envVarValue is not null)
					logger.LogDebug("Effective runtime environment variable '{EnvironmentVariable}' = '{EnvironmentVariableValue}'.", variable, envVarValue);
			}
		}

		LogPrefixedEnvironmentVariables(logger, "OTEL_", Environment.GetEnvironmentVariables);
		LogPrefixedEnvironmentVariables(logger, "ELASTIC_OTEL_", Environment.GetEnvironmentVariables);

		components.Options.LogApplicationConfigurationValues(logger);
		components.Options.LogConfigSources(logger);
	}

	/// <summary>
	/// Logs the environment variables starting with <paramref name="prefix"/>, redacting the values of any
	/// <see cref="EnvironmentVariables.SensitiveEnvironmentVariables"/>.
	/// </summary>
	/// <param name="logger">The logger to write to.</param>
	/// <param name="prefix">The environment variable name prefix to match.</param>
	/// <param name="getEnvironmentVariables">
	/// Reads the environment variables for an <see cref="EnvironmentVariableTarget"/>. Production code passes
	/// <see cref="Environment.GetEnvironmentVariables(EnvironmentVariableTarget)"/>; tests supply their own so the
	/// machine and user scopes can be exercised without modifying them.
	/// </param>
	internal static void LogPrefixedEnvironmentVariables(ILogger logger, string prefix, Func<EnvironmentVariableTarget, IDictionary> getEnvironmentVariables)
	{
		if (!logger.IsEnabled(LogLevel.Information))
			return;

		try
		{
			if (logger.IsEnabled(LogLevel.Debug))
			{
				var systemEnvVars = getEnvironmentVariables(EnvironmentVariableTarget.Machine);

				foreach (DictionaryEntry entry in systemEnvVars)
				{
					if (entry.Key is not string key || !key.StartsWith(prefix))
						continue;

					var value = EnvironmentVariables.RedactIfSensitive(key, entry.Value?.ToString() ?? string.Empty);
					logger.LogDebug("System-level environment variable '{EnvironmentVariable}' = '{EnvironmentVariableValue}'", key, value);
				}

				var userEnvVars = getEnvironmentVariables(EnvironmentVariableTarget.User);

				foreach (DictionaryEntry entry in userEnvVars)
				{
					if (entry.Key is not string key || !key.StartsWith(prefix))
						continue;

					var value = EnvironmentVariables.RedactIfSensitive(key, entry.Value?.ToString() ?? string.Empty);
					logger.LogDebug("User-level environment variable '{EnvironmentVariable}' = '{EnvironmentVariableValue}'", key, value);
				}
			}

			var allVars = getEnvironmentVariables(EnvironmentVariableTarget.Process);

			foreach (DictionaryEntry entry in allVars)
			{
				if (entry.Key is not string key || !key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
					continue;

				var value = EnvironmentVariables.RedactIfSensitive(key, entry.Value?.ToString() ?? string.Empty);
				var source = "unknown";

				// Check process, user, and machine scopes
				var processValue = Environment.GetEnvironmentVariable(key, EnvironmentVariableTarget.Process);
				var userValue = Environment.GetEnvironmentVariable(key, EnvironmentVariableTarget.User);
				var machineValue = Environment.GetEnvironmentVariable(key, EnvironmentVariableTarget.Machine);

				if (!string.IsNullOrEmpty(processValue))
					source = "process";
				else if (!string.IsNullOrEmpty(userValue))
					source = "user";
				else if (!string.IsNullOrEmpty(machineValue))
					source = "system";
				else
					source = "unknown";

				logger.LogInformation("Effective environment variable '{EnvironmentVariable}' = '{EnvironmentVariableValue}' (source: {Source})", key, value, source);
			}
		}
		catch (Exception ex)
		{
			logger.LogError(ex, "An error occurred while reading environment variables with prefix '{Prefix}'.", prefix);
		}
	}
}
