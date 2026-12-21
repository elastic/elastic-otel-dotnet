// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using OpenTelemetry.Metrics;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Elastic.OpenTelemetry.Exporters;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// The EDOT defaults for <see cref="MetricReaderOptions"/>. Shared by the NuGet package (which registers them
/// as options) and the auto-instrumentation plugin (which is handed the options instance by the profiler).
/// </summary>
internal static class MetricReaderDefaults
{
	// The profiler switches to declarative (file-based) configuration only for this exact value. OTEL_CONFIG_FILE
	// merely names the file, so it is not an indicator on its own.
	private const string DeclarativeConfigurationEnabledVariable = "OTEL_EXPERIMENTAL_FILE_BASED_CONFIGURATION_ENABLED";

	private const string TemporalityPreferenceVariable = "OTEL_EXPORTER_OTLP_METRICS_TEMPORALITY_PREFERENCE";

	/// <summary>
	/// The NuGet default. The SDK applies any preference from the injected <c>IConfiguration</c> after this callback,
	/// so it is always safe to set, and the process environment must not be consulted here.
	/// </summary>
	internal static void MetricReaderOptions(MetricReaderOptions options) =>
		options.TemporalityPreference = MetricReaderTemporalityPreference.Delta;

	/// <summary>
	/// The auto-instrumentation default. The profiler reads its settings from the process environment and populates
	/// the options before invoking the plugin, so the EDOT default applies only when the profiler had nothing to apply.
	/// </summary>
	internal static void ProfilerMetricReaderOptions(MetricReaderOptions options)
	{
		// With declarative configuration the profiler has already applied the file's value (the file overrides
		// environment variables), so there is nothing for the EDOT default to fill in.
		if (Environment.GetEnvironmentVariable(DeclarativeConfigurationEnabledVariable) == "true")
			return;

		// An explicit preference has already been applied by the SDK and must not be overwritten.
		if (SdkAppliesPreference(Environment.GetEnvironmentVariable(TemporalityPreferenceVariable)))
			return;

		MetricReaderOptions(options);
	}

	// The same parse the OTLP exporter uses (OtlpServiceCollectionExtensions.AddOtlpExporterMetricsServices), so the
	// EDOT default applies exactly when the SDK ignored the value. Enum.TryParse also accepts surrounding whitespace,
	// numbers and comma-separated flags.
	private static bool SdkAppliesPreference(string? value) =>
		!string.IsNullOrWhiteSpace(value) && Enum.TryParse<MetricReaderTemporalityPreference>(value, true, out _);
}
