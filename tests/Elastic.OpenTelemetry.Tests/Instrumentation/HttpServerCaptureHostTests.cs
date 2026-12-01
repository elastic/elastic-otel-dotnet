// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using static Elastic.OpenTelemetry.Tests.Instrumentation.HttpCaptureTestSupport;

namespace Elastic.OpenTelemetry.Tests.Instrumentation;

/// <summary>
/// Header capture through real ASP.NET Core hosting events (TestServer, W3C propagation, contrib ASP.NET Core
/// instrumentation registered by EDOT), exported through the in-memory exporter.
/// </summary>
[Collection("CompositeLoggerSingleton")]
public class HttpServerCaptureHostTests
{
	private static void MapHeaderEndpoints(WebApplication app) => app.MapGet("/headers/{id?}", (HttpContext ctx) =>
																	   {
																		   ctx.Response.Headers["X-Resp"] = new(["a", "b"]);
																		   ctx.Response.Headers["X-Resp-Empty"] = new([""]);
																		   ctx.Response.OnStarting(() =>
																		   {
																			   ctx.Response.Headers["X-Late"] = "late";
																			   return Task.CompletedTask;
																		   });
																		   return Results.Ok();
																	   });

	[Fact]
	public async Task RequestAndResponseHeaders_AreCapturedAsOwnedStringArrays()
	{
		var logger = new CapturingLogger();
		await using var host = await CaptureTestHost.StartAsync(
			new() { CaptureRequestHeaders = ["X-Request-Id", "X-Multi", "X-Absent"], CaptureResponseHeaders = ["x-resp", "X-Late", "x-resp-empty", "x-absent"] },
			logger, MapHeaderEndpoints);

		using var request = new HttpRequestMessage(HttpMethod.Get, "/headers");
		request.Headers.TryAddWithoutValidation("x-REQUEST-id", "abc");
		request.Headers.TryAddWithoutValidation("X-Multi", ["1", "2"]);

		using var response = await host.Client.SendAsync(request);
		response.EnsureSuccessStatusCode();

		var activity = await host.WaitForServerActivityAsync("/headers");

		Assert.Equal(["abc"], TagArray(activity, "http.request.header.x-request-id"));
		Assert.Equal(["1", "2"], TagArray(activity, "http.request.header.x-multi"));
		Assert.Null(activity.GetTagItem("http.request.header.x-absent"));

		Assert.Equal(["a", "b"], TagArray(activity, "http.response.header.x-resp"));
		Assert.Equal(["late"], TagArray(activity, "http.response.header.x-late"));
		Assert.Equal([""], TagArray(activity, "http.response.header.x-resp-empty"));
		Assert.Null(activity.GetTagItem("http.response.header.x-absent"));

		Assert.Single(logger.WithEventId(230), e => e.Level == LogLevel.Information);
		Assert.Single(logger.WithEventId(231));
		Assert.Empty(logger.WithEventId(238));
	}

	[Fact]
	public async Task ResponseOnlyConfiguration_CapturesNoRequestHeaders()
	{
		await using var host = await CaptureTestHost.StartAsync(
			new() { CaptureResponseHeaders = ["x-resp"] }, new CapturingLogger(), MapHeaderEndpoints);

		using var request = new HttpRequestMessage(HttpMethod.Get, "/headers");
		request.Headers.TryAddWithoutValidation("X-Request-Id", "abc");
		using var response = await host.Client.SendAsync(request);

		var activity = await host.WaitForServerActivityAsync("/headers");

		Assert.DoesNotContain(activity.TagObjects, t => t.Key.StartsWith("http.request.header.", StringComparison.Ordinal));
		Assert.Equal(["a", "b"], TagArray(activity, "http.response.header.x-resp"));
	}

	[Fact]
	public async Task SampledOutActivity_IsNotTagged()
	{
		Activity? observed = null;

		await using var host = await CaptureTestHost.StartAsync(
			new() { CaptureRequestHeaders = ["x-request-id"], CaptureResponseHeaders = ["x-resp"] },
			new CapturingLogger(),
			app => app.MapGet("/sampled-out", (HttpContext ctx) =>
			{
				observed = Activity.Current;
				ctx.Response.Headers["X-Resp"] = "a";
				return Results.Ok();
			}),
			t => t.SetSampler(new AlwaysOffSampler()));

		using var request = new HttpRequestMessage(HttpMethod.Get, "/sampled-out");
		request.Headers.TryAddWithoutValidation("X-Request-Id", "abc");
		using var response = await host.Client.SendAsync(request);
		response.EnsureSuccessStatusCode();

		Assert.NotNull(observed);
		Assert.False(observed.IsAllDataRequested);
		Assert.Null(observed.GetTagItem("http.request.header.x-request-id"));

		// Stop runs after the response is returned; give it the same opportunity it would have to write.
		await Task.Delay(200);
		Assert.Null(observed.GetTagItem("http.response.header.x-resp"));
	}

	[Fact]
	public async Task ActivityLeakedByMiddleware_DoesNotReceiveTheResponseHeaders()
	{
		Activity? leaked = null;

		await using var host = await CaptureTestHost.StartAsync(
			new() { CaptureResponseHeaders = ["x-resp"] },
			new CapturingLogger(),
			app =>
			{
				// This middleware is not async, so the Activity it starts and never stops is still current when hosting
				// raises its Stop event.
				app.Use((HttpContext ctx, RequestDelegate next) =>
				{
					leaked = new Activity("leaked-by-middleware").Start();
					return next(ctx);
				});
				MapHeaderEndpoints(app);
			});

		using var response = await host.Client.GetAsync("/headers");
		response.EnsureSuccessStatusCode();

		var server = await host.WaitForServerActivityAsync("/headers");

		Assert.NotNull(leaked);
		Assert.Same(server, leaked.Parent);
		Assert.Equal(["a", "b"], TagArray(server, "http.response.header.x-resp"));
		Assert.DoesNotContain(leaked.TagObjects, t => t.Key.StartsWith("http.response.header.", StringComparison.Ordinal));
	}

	[Fact]
	public async Task DisabledBySwap_EventsStillDelivered_ButNothingCaptured_ThenReEnabled()
	{
		await using var host = await CaptureTestHost.StartAsync(
			new() { CaptureRequestHeaders = ["x-request-id"], CaptureResponseHeaders = ["x-resp"] },
			new CapturingLogger(), MapHeaderEndpoints);

		var enabled = host.Components.TraceSettings.Current;

		async Task<Activity> SendAsync(string id)
		{
			using var request = new HttpRequestMessage(HttpMethod.Get, $"/headers/{id}");
			request.Headers.TryAddWithoutValidation("X-Request-Id", id);
			using var response = await host.Client.SendAsync(request);
			response.EnsureSuccessStatusCode();

			return await host.WaitForServerActivityAsync($"/headers/{id}");
		}

		var first = await SendAsync("1");
		Assert.Equal(["1"], TagArray(first, "http.request.header.x-request-id"));

		// Swap an aggregate whose capture member is empty. Contrib still enables the hosting events.
		Assert.True(host.Components.TraceSettings.TryPublish(enabled.WithHttpServerCapture(Elastic.OpenTelemetry.Instrumentation.Http.HttpServerCaptureSettings.Empty)));

		var second = await SendAsync("2");
		Assert.DoesNotContain(second.TagObjects, t => t.Key.StartsWith("http.request.header.", StringComparison.Ordinal) || t.Key.StartsWith("http.response.header.", StringComparison.Ordinal));

		Assert.True(host.Components.TraceSettings.TryPublish(enabled));

		var third = await SendAsync("3");
		Assert.Equal(["3"], TagArray(third, "http.request.header.x-request-id"));
		Assert.Equal(["a", "b"], TagArray(third, "http.response.header.x-resp"));
	}

	[Fact]
	public async Task UpdatesDuringInFlightRequest_UseTheSettingsCurrentAtEachEvent()
	{
		var entered = new SemaphoreSlim(0);
		var release = new SemaphoreSlim(0);

		await using var host = await CaptureTestHost.StartAsync(
			new() { CaptureRequestHeaders = ["x-a"], CaptureResponseHeaders = ["x-resp"] },
			new CapturingLogger(),
			app =>
			{
				app.MapGet("/blocking/{id}", async (HttpContext ctx) =>
				{
					entered.Release();
					await release.WaitAsync();
					ctx.Response.Headers["X-Resp"] = "r";
					ctx.Response.Headers["X-Other"] = "o";
					return Results.Ok();
				});
				MapHeaderEndpoints(app);
			});

		var holder = host.Components.TraceSettings;
		var original = holder.Current;
		var disabled = original.WithHttpServerCapture(Elastic.OpenTelemetry.Instrumentation.Http.HttpServerCaptureSettings.Empty);

		async Task<Activity> RunBlockingAsync(string id, Action whileBlocked)
		{
			using var request = new HttpRequestMessage(HttpMethod.Get, $"/blocking/{id}");
			request.Headers.TryAddWithoutValidation("X-A", "a");
			request.Headers.TryAddWithoutValidation("X-B", "b");

			var send = host.Client.SendAsync(request);
			Assert.True(await entered.WaitAsync(TimeSpan.FromSeconds(10)));
			whileBlocked();
			release.Release();
			using var response = await send;
			response.EnsureSuccessStatusCode();

			return await host.WaitForServerActivityAsync($"/blocking/{id}");
		}

		// Off to on while in flight: Start ran disabled, Stop runs enabled, so only response headers are captured.
		holder.TryPublish(disabled);
		var enabledInFlight = await RunBlockingAsync("1", () => holder.TryPublish(original));
		Assert.Null(enabledInFlight.GetTagItem("http.request.header.x-a"));
		Assert.Equal(["r"], TagArray(enabledInFlight, "http.response.header.x-resp"));

		// The next request captures both directions.
		var next = await RunBlockingAsync("2", () => { });
		Assert.Equal(["a"], TagArray(next, "http.request.header.x-a"));
		Assert.Equal(["r"], TagArray(next, "http.response.header.x-resp"));

		// List change: request headers from the old list, response headers from the new one.
		var changed = Capture(["x-b"], ["x-other"]);
		var listChange = await RunBlockingAsync("3", () => holder.TryPublish(changed));
		Assert.Equal(["a"], TagArray(listChange, "http.request.header.x-a"));
		Assert.Null(listChange.GetTagItem("http.request.header.x-b"));
		Assert.Null(listChange.GetTagItem("http.response.header.x-resp"));
		Assert.Equal(["o"], TagArray(listChange, "http.response.header.x-other"));

		// Disable then re-enable before Stop: both captures happen, each under the policy current at its event.
		holder.TryPublish(original);
		var reEnabled = await RunBlockingAsync("4", () => { holder.TryPublish(disabled); holder.TryPublish(original); });
		Assert.Equal(["a"], TagArray(reEnabled, "http.request.header.x-a"));
		Assert.Equal(["r"], TagArray(reEnabled, "http.response.header.x-resp"));

		// On to off while in flight: the request header captured at Start stays; nothing is captured at Stop.
		var disabledInFlight = await RunBlockingAsync("5", () => holder.TryPublish(disabled));
		Assert.Equal(["a"], TagArray(disabledInFlight, "http.request.header.x-a"));
		Assert.Null(disabledInFlight.GetTagItem("http.response.header.x-resp"));
	}

	[Fact]
	public async Task DisposedComponents_StopCapturing_WhileHostKeepsRunning()
	{
		await using var host = await CaptureTestHost.StartAsync(
			new() { CaptureRequestHeaders = ["x-request-id"] }, new CapturingLogger(), MapHeaderEndpoints);

		host.Components.Dispose();

		using var request = new HttpRequestMessage(HttpMethod.Get, "/headers");
		request.Headers.TryAddWithoutValidation("X-Request-Id", "abc");
		using var response = await host.Client.SendAsync(request);
		response.EnsureSuccessStatusCode();

		var activity = await host.WaitForServerActivityAsync("/headers");
		Assert.Null(activity.GetTagItem("http.request.header.x-request-id"));
	}
}
