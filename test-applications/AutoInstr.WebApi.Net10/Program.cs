// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

// Minimal API with no Elastic or OpenTelemetry references. The auto-instrumentation profiler injects EDOT at
// runtime. After starting it sends itself requests, then stops and prints APP_COMPLETE.
//
// - /ok, /healthz and /ok with a kube-probe user agent are used by the ignore-rules tests.
// - /headers is requested over a raw socket so that repeated header lines reach Kestrel as separate values; it
//   is used by the HTTP header capture tests. It carries a W3C parent and a different B3 parent. With the default
//   propagators the contrib ASP.NET Core instrumentation keeps the hosting Activity; with OTEL_PROPAGATORS=b3multi or
//   OTEL_DOTNET_EXPERIMENTAL_ASPNETCORE_ENABLE_NEW_ROOT_SPAN=true it replaces it with its own.
// - /body echoes a JSON request body; it is used by the request body capture tests. It is also requested over a raw
//   socket, with the same parents as /headers, so the same settings replace its hosting Activity.

using System.Diagnostics;
using System.Net.Sockets;
using System.Text;

// The W3C parent and the different B3 parent that /headers and /body carry.
const string Parents =
	"traceparent: 00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01\r\n" +
	"X-B3-TraceId: 463ac35c9f6413ad48485a3953bb6124\r\n" +
	"X-B3-SpanId: a2fb4a1d1a96d312\r\n" +
	"X-B3-Sampled: 1\r\n";

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.WebHost.UseUrls("http://127.0.0.1:0");

var app = builder.Build();

app.MapGet("/ok", () => "ok");
app.MapGet("/healthz", () => "healthy");
app.MapGet("/headers", (HttpContext context) =>
{
	context.Response.Headers["X-Response-Id"] = "response-id";
	context.Response.Headers["X-Shared-Response"] = "shared-response";
	return "headers";
});
app.MapPost("/body", async (HttpContext context) =>
{
	using var reader = new StreamReader(context.Request.Body);
	return await reader.ReadToEndAsync().ConfigureAwait(false);
});

await app.StartAsync().ConfigureAwait(false);

try
{
	var address = new Uri(app.Urls.First());
	Console.WriteLine($"APP_STARTED {address}");

	using var transport = new ActivitySource("Elastic.Transport");
	using (transport.StartActivity("transport-switch"))
	{ }

	using (var client = new HttpClient { BaseAddress = address })
	{
		using (var response = await client.GetAsync("/ok").ConfigureAwait(false))
			response.EnsureSuccessStatusCode();

		using (var response = await client.GetAsync("/healthz").ConfigureAwait(false))
			response.EnsureSuccessStatusCode();

		using var probe = new HttpRequestMessage(HttpMethod.Get, "/ok");
		probe.Headers.TryAddWithoutValidation("User-Agent", "kube-probe/1.0");
		using (var response = await client.SendAsync(probe).ConfigureAwait(false))
			response.EnsureSuccessStatusCode();
	}

	await SendHeadersRequestAsync(address).ConfigureAwait(false);
	await SendBodyRequestAsync(address).ConfigureAwait(false);
}
finally
{
	await app.StopAsync().ConfigureAwait(false);
}

Console.WriteLine("APP_COMPLETE");

static Task SendHeadersRequestAsync(Uri address) =>
	SendRawRequestAsync(address,
		"GET /headers HTTP/1.1\r\n" +
		$"Host: {address.Authority}\r\n" +
		"X-Request-Id: request-id\r\n" +
		"X-Shared-Single: s\r\n" +
		"X-Shared-Multi: m1\r\n" +
		"X-Shared-Multi: m2\r\n" +
		"X-Elastic-Only: e1\r\n" +
		"X-Elastic-Only: e2\r\n" +
		Parents +
		"Connection: close\r\n" +
		"\r\n");

// Sent without HttpClient for the same parents as /headers: the profiler instruments HttpClient, whose span would
// otherwise replace them with its own.
static Task SendBodyRequestAsync(Uri address)
{
	const string body = "{\"name\":\"edot\"}";
	return SendRawRequestAsync(address,
		"POST /body HTTP/1.1\r\n" +
		$"Host: {address.Authority}\r\n" +
		"Content-Type: application/json; charset=utf-8\r\n" +
		$"Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\n" +
		Parents +
		"Connection: close\r\n" +
		"\r\n" +
		body);
}

static async Task SendRawRequestAsync(Uri address, string request)
{
	using var tcp = new TcpClient();
	await tcp.ConnectAsync(address.Host, address.Port).ConfigureAwait(false);
	using var stream = tcp.GetStream();

	var bytes = Encoding.UTF8.GetBytes(request);
	await stream.WriteAsync(bytes).ConfigureAwait(false);

	using var reader = new StreamReader(stream, Encoding.ASCII);
	var response = await reader.ReadToEndAsync().ConfigureAwait(false);

	if (!response.StartsWith("HTTP/1.1 200", StringComparison.Ordinal))
		throw new InvalidOperationException($"Unexpected response to '{request[..request.IndexOf('\r')]}': {response}");
}
