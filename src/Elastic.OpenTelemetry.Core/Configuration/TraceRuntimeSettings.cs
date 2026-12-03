// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Instrumentation.Http;

namespace Elastic.OpenTelemetry.Configuration;

/// <summary>
/// The immutable tracing policy published to EDOT's tracing callbacks through one
/// <see cref="SettingsHolder{T}"/> per components instance.
/// </summary>
/// <remarks>
/// Each member is an independent immutable feature model. A replacement aggregate reuses unchanged member
/// references. This is a tracing-policy publication boundary only; logging, metrics and transport settings are
/// not part of it.
/// </remarks>
internal sealed class TraceRuntimeSettings
{
	internal static TraceRuntimeSettings Empty { get; } = new(HttpServerCaptureSettings.Empty);

	internal TraceRuntimeSettings(HttpServerCaptureSettings httpServerCapture) =>
		HttpServerCapture = httpServerCapture;

	internal HttpServerCaptureSettings HttpServerCapture { get; }

	internal static TraceRuntimeSettings FromOptions(CompositeElasticOpenTelemetryOptions options) =>
		new(HttpServerCaptureSettings.FromOptions(options));

	/// <summary>
	/// Returns an aggregate with <paramref name="httpServerCapture"/> and every other member unchanged,
	/// or this instance when the member is already the same reference.
	/// </summary>
	internal TraceRuntimeSettings WithHttpServerCapture(HttpServerCaptureSettings httpServerCapture) =>
		ReferenceEquals(httpServerCapture, HttpServerCapture) ? this : new(httpServerCapture);
}
