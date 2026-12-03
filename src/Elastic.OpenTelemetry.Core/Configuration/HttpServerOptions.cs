// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Elastic.OpenTelemetry;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Options which control what the Elastic Distribution of OpenTelemetry .NET captures for incoming HTTP requests
/// handled by ASP.NET Core and ASP.NET (.NET Framework) server spans.
/// </summary>
public class HttpServerOptions
{
	/// <summary>
	/// Names of incoming request headers to capture as <c>http.request.header.&lt;name&gt;</c> span attributes.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Names are matched case-insensitively and attribute keys use the lower-cased name. Each captured header is
	/// recorded as a string array of the values the framework exposes.
	/// </para>
	/// <para>
	/// Values are captured exactly as received. There is no redaction, deny list or cookie parsing, so only list
	/// headers whose values are safe to store.
	/// </para>
	/// </remarks>
	public IReadOnlyList<string>? CaptureRequestHeaders { get; init; }

	/// <summary>
	/// Names of outgoing response headers to capture as <c>http.response.header.&lt;name&gt;</c> span attributes.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Names are matched case-insensitively and attribute keys use the lower-cased name. Each captured header is
	/// recorded as a string array of the values the framework exposes.
	/// </para>
	/// <para>
	/// Values are captured exactly as sent. There is no redaction, deny list or cookie parsing, so only list
	/// headers whose values are safe to store.
	/// </para>
	/// </remarks>
	public IReadOnlyList<string>? CaptureResponseHeaders { get; init; }
}
