// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

// Non-web consumer of the packed Elastic.OpenTelemetry package, published trimmed and as native AOT.
// HTTP header capture is configured through the ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_*_HEADERS
// environment variables set by the test. The app registers tracing (which registers EDOT's hosting-event
// subscriber), creates and writes to an unrelated diagnostic listener, disposes everything and then reports any
// ASP.NET Core assembly that was loaded. The SqlClient contrib instrumentation is referenced but never called, so
// only EDOT's assembly scanning can register it.

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using OpenTelemetry;
using OpenTelemetry.Trace;

try
{
	using (var tracerProvider = Sdk.CreateTracerProviderBuilder().WithElasticDefaults().Build())
	{
		using var unrelated = new DiagnosticListener("NuGetConsumer.Aot.Unrelated");
		WriteUnrelatedEvent(unrelated);
	}

	var aspNetCoreAssemblies = AppDomain.CurrentDomain.GetAssemblies()
		.Select(a => a.GetName().Name)
		.Where(n => n is not null && n.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal))
		.ToArray();

	Console.WriteLine($"ASPNETCORE_ASSEMBLIES={aspNetCoreAssemblies.Length}");
	foreach (var name in aspNetCoreAssemblies)
		Console.WriteLine($"ASPNETCORE_ASSEMBLY={name}");

	Console.WriteLine("APP_COMPLETE");
	return 0;
}
catch (Exception ex)
{
	Console.Error.WriteLine($"APP_FAILED: {ex}");
	return 1;
}

// The payload is only written, never reflected over by this app, as ASP.NET Core hosting also does.
[UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Test payload; no subscriber reflects over it.")]
static void WriteUnrelatedEvent(DiagnosticListener listener)
{
	if (listener.IsEnabled("Event"))
		listener.Write("Event", new UnrelatedPayload(1));
}

internal sealed record UnrelatedPayload(int Value);
