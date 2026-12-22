// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

namespace Elastic.OpenTelemetry.Instrumentation.Http;

/// <summary>
/// Where a capture path reports its diagnostics: the hosting-event subscriber, or the enrichers chained onto the contrib
/// ASP.NET Core instrumentation. Each keeps its own once-only flags. No member throws.
/// </summary>
internal interface IHttpCaptureDiagnostics
{
	/// <summary>
	/// Logs the first capture failure of this path; later failures are suppressed.
	/// </summary>
	void ReportFailure(Exception exception);

	/// <summary>
	/// Reports, once, that request body capture cannot run because an ASP.NET Core member it needs did not bind.
	/// </summary>
	void ReportBodyCaptureUnavailable(Exception exception);

	/// <summary>
	/// Logs why a request body was not captured, when Debug logging is enabled.
	/// </summary>
	void LogBodyCaptureSkipped(RequestBodyCaptureSkipReason reason);
}
