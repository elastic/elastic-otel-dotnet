// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

// ASP.NET Core consumer of the packed Elastic.OpenTelemetry package. HTTP header capture is configured through
// environment variables set by the test. The app sends itself one request, stops and prints APP_COMPLETE.

using OpenTelemetry;
using OpenTelemetry.Trace;

try
{
	var builder = WebApplication.CreateSlimBuilder(args);
	builder.Logging.ClearProviders();
	builder.WebHost.UseUrls("http://127.0.0.1:0");

	builder.Services.AddElasticOpenTelemetry()
		.WithTracing(t => t.AddAspNetCoreInstrumentation().AddConsoleExporter());

	var app = builder.Build();

	app.MapGet("/headers", (HttpContext context) =>
	{
		context.Response.Headers["X-Response-Id"] = "response-id";
		return "headers";
	});

	await app.StartAsync().ConfigureAwait(false);

	using (var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) })
	using (var request = new HttpRequestMessage(HttpMethod.Get, "/headers"))
	{
		request.Headers.TryAddWithoutValidation("X-Request-Id", "request-id");
		using var response = await client.SendAsync(request).ConfigureAwait(false);
		response.EnsureSuccessStatusCode();
	}

	await app.StopAsync().ConfigureAwait(false);
	await app.DisposeAsync().ConfigureAwait(false);

	Console.WriteLine("APP_COMPLETE");
	return 0;
}
catch (Exception ex)
{
	Console.Error.WriteLine($"APP_FAILED: {ex}");
	return 1;
}
