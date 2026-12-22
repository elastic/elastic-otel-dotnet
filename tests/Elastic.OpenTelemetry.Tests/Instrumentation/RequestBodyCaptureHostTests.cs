// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Text;
using Elastic.OpenTelemetry.Core;
using Elastic.OpenTelemetry.Instrumentation.Http;
using Elastic.OpenTelemetry.Tests.Conformance;
using OpenTelemetry;

namespace Elastic.OpenTelemetry.Tests.Instrumentation;

/// <summary>
/// Request body capture through real ASP.NET Core hosting (TestServer, contrib ASP.NET Core instrumentation registered by
/// EDOT), exported through the in-memory exporter. The cross-EDOT examples drive the conformance cases.
/// </summary>
[Collection("CompositeLoggerSingleton")]
public class RequestBodyCaptureHostTests
{
	private const string Attribute = RequestBodyCaptureSettings.AttributeName;
	private const string WrappedHeader = "X-Body-Wrapped";

	private static CaptureBodyOptions Enabled(int? maxSize = null, string[]? mediaTypes = null) =>
		new() { Enabled = true, MaxSize = maxSize, HttpMediaTypes = mediaTypes };

	// Reads the whole body through the request stream and reports whether capture wrapped it.
	private static void MapStreamEndpoint(WebApplication app) => MapStreamEndpoint(app, useApm: false);

	private static void MapStreamEndpoint(WebApplication app, bool useApm) => app.MapPost("/body", async (HttpContext ctx) =>
	{
		ctx.Response.Headers[WrappedHeader] = (ctx.Request.Body is RequestBodyCaptureStream).ToString();

		var buffer = new byte[64];
		var total = 0;
		int read;
		while ((read = useApm
			? await Task.Factory.FromAsync(ctx.Request.Body.BeginRead, ctx.Request.Body.EndRead, buffer, 0, buffer.Length, null)
			: await ctx.Request.Body.ReadAsync(buffer)) > 0)
			total += read;

		return Results.Text(total.ToString(System.Globalization.CultureInfo.InvariantCulture));
	});

	private static async Task<HttpResponseMessage> PostAsync(
		CaptureTestHost host, string path, byte[] body, IEnumerable<KeyValuePair<string, string>> headers)
	{
		var content = new ByteArrayContent(body);
		foreach (var (name, value) in headers)
			Assert.True(content.Headers.TryAddWithoutValidation(name, value), $"The test client rejected the header '{name}'.");

		using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
		return await host.Client.SendAsync(request);
	}

	private static Task<HttpResponseMessage> PostTextAsync(CaptureTestHost host, string path, string body, string contentType = "text/plain") =>
		PostAsync(host, path, Encoding.UTF8.GetBytes(body), [new("Content-Type", contentType)]);

	private static RequestBodyCaptureSkipReason[] SkipReasons(CapturingLogger logger) =>
		[.. logger.WithEventId(253).Select(e => Enum.GetValues<RequestBodyCaptureSkipReason>().Single(r => e.Message.Contains($": {r}.", StringComparison.Ordinal)))];

	public static TheoryData<string> Examples() => [.. BodyCaptureExample.All.Select(e => e.Name)];

	[Theory]
	[MemberData(nameof(Examples))]
	public async Task CrossEdotExample(string name)
	{
		var example = BodyCaptureExample.Named(name);
		var logger = new CapturingLogger();

		await using var host = await CaptureTestHost.StartAsync(
			new(), logger, MapStreamEndpoint,
			example.SpanRecording ? null : t => t.SetSampler(new AlwaysOffSampler()),
			captureBody: example.Options);

		using var response = await PostAsync(host, "/body", example.Body, example.Headers);
		response.EnsureSuccessStatusCode();

		// The application always reads the whole body, unchanged.
		Assert.Equal(example.Body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), await response.Content.ReadAsStringAsync());

		if (!example.SpanRecording)
		{
			// A request sampled out at creation is never wrapped, so the span is not exported to look at.
			Assert.Equal("False", Assert.Single(response.Headers.GetValues(WrappedHeader)));
			Assert.Empty(SkipReasons(logger));
			return;
		}

		var activity = await host.WaitForServerActivityAsync("/body");

		if (example.Captured)
		{
			Assert.Equal(example.Content, activity.GetTagItem(Attribute));
			Assert.Empty(SkipReasons(logger));
		}
		else
		{
			Assert.Null(activity.GetTagItem(Attribute));

			var expected = example.ExpectedSkipReasons;
			if (expected.Length == 0)
			{
				Assert.Equal("False", Assert.Single(response.Headers.GetValues(WrappedHeader)));
				Assert.Empty(SkipReasons(logger));
			}
			else
			{
				Assert.Contains(Assert.Single(SkipReasons(logger)), expected);
			}
		}

		Assert.Empty(logger.WithEventId(238));

		// Admitting form data, as the MAY case configures (and a "*/*" pattern does), is warned about once.
		var requestBody = host.Components.TraceSettings.Current.HttpServerCapture.RequestBody;
		Assert.Equal(requestBody.CapturesFormData ? 1 : 0, logger.WithEventId(254).Count());
	}

	[Fact]
	public async Task BodyReadThroughThePipeReader_IsCaptured()
	{
		await using var host = await CaptureTestHost.StartAsync(new(), new CapturingLogger(), app => app.MapPost("/pipe", async (HttpContext ctx) =>
		{
			var reader = ctx.Request.BodyReader;
			while (true)
			{
				var result = await reader.ReadAsync();
				reader.AdvanceTo(result.Buffer.End);
				if (result.IsCompleted)
					break;
			}

			return Results.Ok();
		}), captureBody: Enabled());

		using var response = await PostTextAsync(host, "/pipe", "{\"via\":\"pipe\"}", "application/json");
		response.EnsureSuccessStatusCode();

		var activity = await host.WaitForServerActivityAsync("/pipe");
		Assert.Equal("{\"via\":\"pipe\"}", activity.GetTagItem(Attribute));
	}

	[Fact]
	public async Task BodyReadByModelBinding_IsCaptured()
	{
		await using var host = await CaptureTestHost.StartAsync(new(), new CapturingLogger(),
			app => app.MapPost("/bound", (BoundModel model) => Results.Text(model.Name)), captureBody: Enabled());

		using var response = await PostTextAsync(host, "/bound", "{\"name\":\"café\"}", "application/json; charset=utf-8");
		Assert.Equal("café", await response.Content.ReadAsStringAsync());

		var activity = await host.WaitForServerActivityAsync("/bound");
		Assert.Equal("{\"name\":\"café\"}", activity.GetTagItem(Attribute));
	}

	[Fact]
	public async Task BodyTheApplicationNeverReads_IsNotCaptured()
	{
		var logger = new CapturingLogger();
		await using var host = await CaptureTestHost.StartAsync(new(), logger,
			app => app.MapPost("/unread", () => Results.Ok()), captureBody: Enabled());

		using var response = await PostTextAsync(host, "/unread", "never read");
		response.EnsureSuccessStatusCode();

		var activity = await host.WaitForServerActivityAsync("/unread");
		Assert.Null(activity.GetTagItem(Attribute));
		Assert.Equal([RequestBodyCaptureSkipReason.EmptyBody], SkipReasons(logger));
	}

	[Fact]
	public async Task PartlyReadBody_CapturesTheBytesTheApplicationRead()
	{
		await using var host = await CaptureTestHost.StartAsync(new(), new CapturingLogger(), app => app.MapPost("/partial", async (HttpContext ctx) =>
		{
			var buffer = new byte[5];
			var read = 0;
			while (read < buffer.Length)
			{
				var n = await ctx.Request.Body.ReadAsync(buffer.AsMemory(read));
				if (n == 0)
					break;
				read += n;
			}

			return Results.Ok();
		}), captureBody: Enabled());

		using var response = await PostTextAsync(host, "/partial", "hello world");
		response.EnsureSuccessStatusCode();

		var activity = await host.WaitForServerActivityAsync("/partial");
		Assert.Equal("hello", activity.GetTagItem(Attribute));
	}

	[Fact]
	public async Task ReadAfterEnableBuffering_IsCapturedOnce_AndTheApplicationCanRewind()
	{
		await using var host = await CaptureTestHost.StartAsync(new(), new CapturingLogger(), app => app.MapPost("/buffered", async (HttpContext ctx) =>
		{
			ctx.Request.EnableBuffering();

			using var first = new StreamReader(ctx.Request.Body, leaveOpen: true);
			var once = await first.ReadToEndAsync();

			ctx.Request.Body.Position = 0;
			using var second = new StreamReader(ctx.Request.Body, leaveOpen: true);
			var twice = await second.ReadToEndAsync();

			return Results.Text(once + "|" + twice);
		}), captureBody: Enabled());

		using var response = await PostTextAsync(host, "/buffered", "abc");
		Assert.Equal("abc|abc", await response.Content.ReadAsStringAsync());

		var activity = await host.WaitForServerActivityAsync("/buffered");
		Assert.Equal("abc", activity.GetTagItem(Attribute));
	}

	[Fact]
	public async Task InvalidUtf8AfterValidText_CapturesTheTextBeforeIt()
	{
		await using var host = await CaptureTestHost.StartAsync(new(), new CapturingLogger(), MapStreamEndpoint, captureBody: Enabled());

		using var response = await PostAsync(host, "/body", [(byte)'o', (byte)'k', 0xFF, (byte)'x'], [new("Content-Type", "text/plain")]);
		response.EnsureSuccessStatusCode();

		var activity = await host.WaitForServerActivityAsync("/body");
		Assert.Equal("ok", activity.GetTagItem(Attribute));
	}

	[Theory]
	[InlineData("utf-16", new byte[] { 0x6F, 0x00, 0x6B, 0x00, 0x00, 0xD8, 0x00 })]
	[InlineData("utf-16be", new byte[] { 0x00, 0x6F, 0x00, 0x6B, 0xD8, 0x00, 0x00 })]
	public async Task Utf16HighSurrogateBeforeAnOddByte_CapturesTheValidPrefix(string charset, byte[] body)
	{
		var logger = new CapturingLogger();
		await using var host = await CaptureTestHost.StartAsync(new(), logger, MapStreamEndpoint, captureBody: Enabled());

		using var response = await PostAsync(host, "/body", body, [new("Content-Type", $"text/plain; charset={charset}")]);
		response.EnsureSuccessStatusCode();

		var activity = await host.WaitForServerActivityAsync("/body");
		Assert.Equal("ok", activity.GetTagItem(Attribute));
		Assert.Empty(logger.WithEventId(238));
	}

	[Fact]
	public async Task BodyLargerThanMaxSize_IsTruncated_AndTheApplicationReadsAllOfIt()
	{
		var body = new string('x', 100_000);

		await using var host = await CaptureTestHost.StartAsync(new(), new CapturingLogger(), MapStreamEndpoint, captureBody: Enabled(maxSize: 10_000));

		using var response = await PostTextAsync(host, "/body", body);
		Assert.Equal("100000", await response.Content.ReadAsStringAsync());

		var activity = await host.WaitForServerActivityAsync("/body");
		Assert.Equal(body[..10_000], activity.GetTagItem(Attribute));
	}

	[Fact]
	public async Task ValueAlreadySetByTheApplication_IsNotOverwritten()
	{
		await using var host = await CaptureTestHost.StartAsync(new(), new CapturingLogger(), app => app.MapPost("/tagged", async (HttpContext ctx) =>
		{
			Activity.Current!.SetTag(Attribute, "set by the application");
			await ctx.Request.Body.CopyToAsync(Stream.Null);
			return Results.Ok();
		}), captureBody: Enabled());

		using var response = await PostTextAsync(host, "/tagged", "captured?");
		response.EnsureSuccessStatusCode();

		var activity = await host.WaitForServerActivityAsync("/tagged");
		Assert.Equal("set by the application", activity.GetTagItem(Attribute));
	}

	[Fact]
	public async Task BodyCaptureOnly_SubscribesTheObserver_AndLogsTheEffectiveConfiguration()
	{
		var logger = new CapturingLogger();
		await using var host = await CaptureTestHost.StartAsync(new(), logger, MapStreamEndpoint, captureBody: Enabled());

		Assert.Single(logger.WithEventId(231));
		var configured = Assert.Single(logger.WithEventId(250));
		Assert.Equal(LogLevel.Information, configured.Level);
		Assert.Contains("Max size: 1024 bytes", configured.Message, StringComparison.Ordinal);
		Assert.Empty(logger.WithEventId(254));
	}

	[Fact]
	public async Task GetRequest_IsNotWrapped()
	{
		var logger = new CapturingLogger();
		await using var host = await CaptureTestHost.StartAsync(new(), logger,
			app => app.MapGet("/get", (HttpContext ctx) => Results.Text((ctx.Request.Body is RequestBodyCaptureStream).ToString())),
			captureBody: Enabled());

		Assert.Equal("False", await host.Client.GetStringAsync("/get"));

		var activity = await host.WaitForServerActivityAsync("/get");
		Assert.Null(activity.GetTagItem(Attribute));
		Assert.Empty(SkipReasons(logger));
	}

	[Fact]
	public async Task DisablingCaptureDuringARequest_DoesNotAttachTheBody()
	{
		var logger = new CapturingLogger();
		CaptureTestHost? hostRef = null;

		await using var host = await CaptureTestHost.StartAsync(new(), logger, app => app.MapPost("/disable", async (HttpContext ctx) =>
		{
			await ctx.Request.Body.CopyToAsync(Stream.Null);

			// Central configuration turning capture off while the request is in flight.
			var holder = hostRef!.Components.TraceSettings;
			Assert.True(holder.TryPublish(holder.Current.WithHttpServerCapture(HttpServerCaptureSettings.Create(null, null, RequestBodyCaptureSettings.Disabled))));

			return Results.Ok();
		}), captureBody: Enabled());
		hostRef = host;

		using var response = await PostTextAsync(host, "/disable", "secret");
		response.EnsureSuccessStatusCode();

		var activity = await host.WaitForServerActivityAsync("/disable");
		Assert.Null(activity.GetTagItem(Attribute));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Http2Request_OnKestrel_IsCapturedWithoutSynchronousIo(bool useApm)
	{
		var exported = new SynchronizedActivityCollection();

		var builder = WebApplication.CreateBuilder();
		builder.Logging.ClearProviders();
		builder.WebHost.ConfigureKestrel(k =>
		{
			k.AllowSynchronousIO = false;
			k.Listen(System.Net.IPAddress.Loopback, 0, o => o.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http2);
		});
		builder.Services
			.AddElasticOpenTelemetry(new ElasticOpenTelemetryOptions
			{
				SkipOtlpExporter = true,
				AdditionalLogger = new CapturingLogger(),
				CaptureBody = Enabled()
			})
			.WithTracing(t => t.AddInMemoryExporter(exported));

		await using var app = builder.Build();
		MapStreamEndpoint(app, useApm);
		await app.StartAsync();

		var components = app.Services.GetRequiredService<ElasticOpenTelemetryComponents>();
		try
		{
			using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
			using var request = new HttpRequestMessage(HttpMethod.Post, "/body")
			{
				Version = System.Net.HttpVersion.Version20,
				VersionPolicy = HttpVersionPolicy.RequestVersionExact,
				Content = new StringContent("{\"over\":\"h2\"}", Encoding.UTF8, "application/json")
			};

			using var response = await client.SendAsync(request);
			response.EnsureSuccessStatusCode();
			Assert.Equal(System.Net.HttpVersion.Version20, response.Version);

			var deadline = DateTime.UtcNow.AddSeconds(10);
			Activity? activity = null;
			while (activity is null && DateTime.UtcNow < deadline)
			{
				activity = exported.Snapshot().FirstOrDefault(a => a.Kind == ActivityKind.Server && (string?)a.GetTagItem("url.path") == "/body");
				if (activity is null)
					await Task.Delay(20);
			}

			Assert.NotNull(activity);
			Assert.Equal("{\"over\":\"h2\"}", activity.GetTagItem(Attribute));
		}
		finally
		{
			await app.StopAsync();
			components.Dispose();
		}
	}

	public sealed class BoundModel
	{
		public string Name { get; set; } = string.Empty;
	}
}
