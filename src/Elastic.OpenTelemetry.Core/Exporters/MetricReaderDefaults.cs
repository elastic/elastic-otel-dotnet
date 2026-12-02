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
	internal static void MetricReaderOptions(MetricReaderOptions options) =>
		options.TemporalityPreference = MetricReaderTemporalityPreference.Delta;
}
