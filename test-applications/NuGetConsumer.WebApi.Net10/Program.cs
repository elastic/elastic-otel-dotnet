// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

// ASP.NET Core consumer of the packed Elastic.OpenTelemetry package. HTTP header capture is configured through
// environment variables set by the test. The app sends itself one request, stops and prints APP_COMPLETE.
// EDOT_TEST_HTTP_CAPTURE_REPLACEMENT exercises named options and variant multicast enrichers on a replacement span.

using System.Diagnostics;
using Elastic.OpenTelemetry;
using OpenTelemetry;
using OpenTelemetry.Instrumentation.AspNetCore;
using OpenTelemetry.Trace;

try
{
	var testReplacement = Environment.GetEnvironmentVariable("EDOT_TEST_HTTP_CAPTURE_REPLACEMENT") == "true";
	const string instrumentationName = "header-capture";
	var requestEnricherCalls = 0;
	var responseEnricherCalls = 0;

	var builder = WebApplication.CreateSlimBuilder(args);
	builder.Logging.ClearProviders();
	builder.WebHost.UseUrls("http://127.0.0.1:0");

	if (testReplacement)
	{
		builder.Services.Configure<AspNetCoreTraceInstrumentationOptions>(instrumentationName, options =>
		{
			Action<object, object> request = (_, _) => requestEnricherCalls++;
			request += (_, _) => requestEnricherCalls++;
			options.EnrichWithHttpRequest = request;

			Action<object, object> response = (_, _) => responseEnricherCalls++;
			response += (_, _) => responseEnricherCalls++;
			options.EnrichWithHttpResponse = response;
		});
	}

	builder.Services.AddElasticOpenTelemetry(new ElasticOpenTelemetryOptions
	{
		SkipInstrumentationAssemblyScanning = testReplacement ? true : null
	}).WithTracing(t => t.AddAspNetCoreInstrumentation(testReplacement ? instrumentationName : null, null).AddConsoleExporter());

	var app = builder.Build();

	app.MapGet("/headers", (HttpContext context) =>
	{
		context.Response.Headers["X-Response-Id"] = "response-id";
		if (testReplacement)
		{
			var activity = Activity.Current;
			var replaced = activity is not null && activity.ParentSpanId == default
				&& activity.GetCustomProperty("OpenTelemetry.AspNetCore.CreatedByInstrumentation") is not null;
			Console.WriteLine($"HOSTING_ACTIVITY_REPLACED={replaced}");
		}
		return "headers";
	});

	await app.StartAsync().ConfigureAwait(false);

	using (var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) })
	using (var request = new HttpRequestMessage(HttpMethod.Get, "/headers"))
	{
		request.Headers.TryAddWithoutValidation("X-Request-Id", "request-id");
		if (testReplacement)
			request.Headers.TryAddWithoutValidation("traceparent", "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01");
		using var response = await client.SendAsync(request).ConfigureAwait(false);
		response.EnsureSuccessStatusCode();
	}

	await app.StopAsync().ConfigureAwait(false);
	await app.DisposeAsync().ConfigureAwait(false);

	if (testReplacement)
	{
		Console.WriteLine($"USER_REQUEST_ENRICHER_CALLS={requestEnricherCalls}");
		Console.WriteLine($"USER_RESPONSE_ENRICHER_CALLS={responseEnricherCalls}");
	}

	Console.WriteLine("APP_COMPLETE");
	return 0;
}
catch (Exception ex)
{
	Console.Error.WriteLine($"APP_FAILED: {ex}");
	return 1;
}
