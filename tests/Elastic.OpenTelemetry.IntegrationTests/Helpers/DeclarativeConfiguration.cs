// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

namespace Elastic.OpenTelemetry.IntegrationTests.Helpers;

/// <summary>
/// Writes declarative (file-based) configuration for the OpenTelemetry .NET auto-instrumentation.
/// </summary>
/// <remarks>
/// The profiler switches to the file only when <c>OTEL_EXPERIMENTAL_FILE_BASED_CONFIGURATION_ENABLED</c> is exactly
/// <c>true</c>; <c>OTEL_CONFIG_FILE</c> merely names it. In that mode <c>OTEL_DOTNET_AUTO_PLUGINS</c> is ignored, so
/// the EDOT plugin has to be listed in the file.
/// </remarks>
internal static class DeclarativeConfiguration
{
	private const string EnabledVariable = "OTEL_EXPERIMENTAL_FILE_BASED_CONFIGURATION_ENABLED";
	private const string FileVariable = "OTEL_CONFIG_FILE";

	private const string PluginTypeName =
		"Elastic.OpenTelemetry.AutoInstrumentationPlugin, Elastic.OpenTelemetry.AutoInstrumentation";

	/// <summary>
	/// Writes a configuration that loads the EDOT plugin, enables the ASP.NET Core metrics and exports them over
	/// OTLP/HTTP every second, and points <paramref name="environment"/> at it.
	/// </summary>
	/// <param name="environment">The profiler environment to update.</param>
	/// <param name="directory">The directory to write <c>config.yaml</c> to.</param>
	/// <param name="otlpEndpoint">The base URL of the OTLP receiver.</param>
	/// <param name="temporalityPreference">The <c>temporality_preference</c> to declare, or <c>null</c> to omit it.</param>
	public static void EnableForMetrics(
		Dictionary<string, string> environment, string directory, string otlpEndpoint, string? temporalityPreference)
	{
		var temporality = temporalityPreference is null ? string.Empty : $"            temporality_preference: {temporalityPreference}\n";

		var yaml = $$"""
			file_format: "1.0"
			plugins/development:
			  plugins:
			    - "{{PluginTypeName}}"
			instrumentation/development:
			  dotnet:
			    metrics:
			      aspnetcore: {}
			meter_provider:
			  readers:
			    - periodic:
			        interval: 1000
			        exporter:
			          otlp_http:
			            endpoint: {{otlpEndpoint}}/v1/metrics

			""" + temporality;

		var path = Path.Combine(directory, "config.yaml");
		File.WriteAllText(path, yaml);

		environment[EnabledVariable] = "true";
		environment[FileVariable] = path;
	}
}
