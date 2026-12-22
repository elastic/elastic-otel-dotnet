// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Instrumentation.Http;
using OpenTelemetry;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Instrumentation.AspNetCore;
using static Elastic.OpenTelemetry.Tests.Instrumentation.HttpCaptureTestSupport;
using B3Propagator = OpenTelemetry.Extensions.Propagators.B3Propagator;

namespace Elastic.OpenTelemetry.Tests.Instrumentation;

// The contrib instrumentation reads the process-wide default propagator on every request, so tests that replace it
// must not run alongside any other test.
[CollectionDefinition(nameof(GlobalPropagatorCollection), DisableParallelization = true)]
public sealed class GlobalPropagatorCollection;

/// <summary>
/// Header and request body capture when the contrib ASP.NET Core instrumentation replaces the hosting Activity with its
/// own and exports that one instead (https://github.com/elastic/elastic-otel-dotnet/issues/509).
/// </summary>
/// <remarks>
/// <para>
/// Contrib replaces the hosting Activity when it starts a new root for a request that has a parent, and when the default
/// propagator is not W3C-only and extracts a parent that differs from the one ASP.NET Core found. Request headers,
/// response headers and the request body must be captured on the exported Activity, whichever observer the hosting
/// listener calls first. The body is attached at the end of the request, like the response headers.
/// </para>
/// <para>
/// Each case first checks its own premise: that contrib replaced the hosting Activity, and that the listener called the
/// observers in the intended order. The order is read from the framework Activity contrib keeps on the replacement: EDOT
/// tags the request headers onto it only when EDOT's observer runs first at the Start event.
/// </para>
/// </remarks>
[Collection(nameof(GlobalPropagatorCollection))]
public class HttpServerCaptureActivityReplacementTests
{
	// Custom properties contrib's HttpInListener sets on the Activity it creates (OpenTelemetry.Instrumentation.AspNetCore 1.21.0).
	private const string CreatedByInstrumentationProperty = "OpenTelemetry.AspNetCore.CreatedByInstrumentation";
	private const string FrameworkActivityProperty = "OpenTelemetry.AspNetCore.FrameworkActivity";

	private const string NewRootSpanSetting = "OTEL_DOTNET_EXPERIMENTAL_ASPNETCORE_ENABLE_NEW_ROOT_SPAN";

	private const string Path = "/headers";
	private const string BodyPath = "/body";
	private const string BodyKey = "http.request.body.content";
	private const string Body = "{\"name\":\"edot\"}";
	private const int BodyCaptureSkippedEventId = 253;
	private const int CaptureFailedEventId = 238;
	private const string RequestKey = "http.request.header.x-request-id";
	private const string ResponseKey = "http.response.header.x-response-id";

	private const string TraceId = "0af7651916cd43dd8448eb211c80319c";
	private const string SpanId = "b7ad6b7169203331";
	private const string B3TraceId = "463ac35c9f6413ad48485a3953bb6124";
	private const string B3SpanId = "a2fb4a1d1a96d312";

	public enum Trigger
	{
		/// <summary><c>OTEL_PROPAGATORS=b3multi</c> and a caller that sends B3 headers rather than <c>traceparent</c>.</summary>
		B3Propagation,

		/// <summary><c>OTEL_DOTNET_EXPERIMENTAL_ASPNETCORE_ENABLE_NEW_ROOT_SPAN=true</c> and a request with a parent.</summary>
		NewRootSpan,

		/// <summary>
		/// The default propagator, which is composite and so not W3C-only, and a W3C caller whose <c>tracestate</c> is
		/// invalid (W3C keys are lowercase). The OTel propagator drops the tracestate while ASP.NET Core keeps it, so the
		/// two parents differ by tracestate alone. Optional whitespace is not enough: both sides remove it.
		/// </summary>
		InvalidTraceState
	}

	public enum ObserverOrder
	{
		/// <summary>The normal host flow: the tracer provider is built while the host starts.</summary>
		ContribFirst,

		/// <summary>The tracer provider is built before the host creates its listener, as zero-code does.</summary>
		EdotFirst
	}

	public static TheoryData<Trigger, ObserverOrder> Cases()
	{
		var data = new TheoryData<Trigger, ObserverOrder>();
		foreach (var trigger in Enum.GetValues<Trigger>())
		{
			foreach (var order in Enum.GetValues<ObserverOrder>())
				data.Add(trigger, order);
		}

		return data;
	}

	private static void MapHeaders(WebApplication app) => app.MapGet(Path, (HttpContext ctx) =>
	{
		ctx.Response.Headers["X-Response-Id"] = "response-id";
		ctx.Response.Headers["X-User-Owned"] = "from-response";
		return Results.Ok();
	});

	private static void MapHeadersAndBody(WebApplication app)
	{
		MapHeaders(app);
		app.MapPost(BodyPath, async (HttpContext ctx) =>
		{
			ctx.Response.Headers["X-Response-Id"] = "response-id";
			using var reader = new StreamReader(ctx.Request.Body);
			return Results.Text(await reader.ReadToEndAsync());
		});
	}

	private static HttpRequestMessage NewBodyRequest(Trigger trigger, string contentType = "application/json")
	{
		var request = NewRequest(trigger, HttpMethod.Post, BodyPath);
		request.Content = new StringContent(Body, System.Text.Encoding.UTF8);
		request.Content.Headers.ContentType = new(contentType);
		return request;
	}

	private static HttpRequestMessage NewRequest(Trigger trigger) => NewRequest(trigger, HttpMethod.Get, Path);

	private static HttpRequestMessage NewRequest(Trigger trigger, HttpMethod method, string path)
	{
		var request = new HttpRequestMessage(method, path);
		request.Headers.TryAddWithoutValidation("X-Request-Id", "request-id");
		request.Headers.TryAddWithoutValidation("X-User-Owned", "from-request");

		switch (trigger)
		{
			case Trigger.B3Propagation:
				request.Headers.TryAddWithoutValidation("X-B3-TraceId", B3TraceId);
				request.Headers.TryAddWithoutValidation("X-B3-SpanId", B3SpanId);
				request.Headers.TryAddWithoutValidation("X-B3-Sampled", "1");
				break;
			case Trigger.NewRootSpan:
				request.Headers.TryAddWithoutValidation("traceparent", $"00-{TraceId}-{SpanId}-01");
				break;
			case Trigger.InvalidTraceState:
				request.Headers.TryAddWithoutValidation("traceparent", $"00-{TraceId}-{SpanId}-01");
				request.Headers.TryAddWithoutValidation("tracestate", "Vendor=1");
				break;
		}

		return request;
	}

	// The propagator the SDK installs, set explicitly: the value read before the SDK has initialized is a no-op propagator,
	// so restoring a value read earlier could disable propagation for every later test.
	private static CompositeTextMapPropagator SdkDefaultPropagator() => new([new TraceContextPropagator(), new BaggagePropagator()]);

	private static async Task<Activity> RunAsync(
		Trigger trigger,
		ObserverOrder order,
		HttpServerOptions? httpServer = null,
		Action<TracerProviderBuilder>? configureTracing = null,
		Action<IServiceCollection>? configureServices = null,
		bool? skipInstrumentationAssemblyScanning = null)
	{
		Sdk.SetDefaultTextMapPropagator(trigger == Trigger.B3Propagation
			? new CompositeTextMapPropagator([new B3Propagator(), new BaggagePropagator()])
			: SdkDefaultPropagator());

		try
		{
			Dictionary<string, string?>? configuration = trigger == Trigger.NewRootSpan ? new() { [NewRootSpanSetting] = "true" } : null;

			await using var host = await CaptureTestHost.StartAsync(
				httpServer ?? new() { CaptureRequestHeaders = ["X-Request-Id"], CaptureResponseHeaders = ["X-Response-Id"] },
				new CapturingLogger(),
				MapHeaders,
				configureTracing,
				configureServices,
				configuration,
				skipInstrumentationAssemblyScanning,
				buildTracerProviderBeforeStart: order == ObserverOrder.EdotFirst);

			using var request = NewRequest(trigger);
			using var response = await host.Client.SendAsync(request);
			response.EnsureSuccessStatusCode();

			return await host.WaitForServerActivityAsync(Path);
		}
		finally
		{
			Sdk.SetDefaultTextMapPropagator(SdkDefaultPropagator());
		}
	}

	private static async Task<(Activity Exported, CapturingLogger Logger)> RunBodyAsync(
		Trigger trigger,
		ObserverOrder order,
		HttpServerOptions? httpServer = null,
		string contentType = "application/json",
		Action<TracerProviderBuilder>? configureTracing = null,
		Func<HttpRequestMessage>? newRequest = null,
		Action<IServiceCollection>? configureServices = null)
	{
		Sdk.SetDefaultTextMapPropagator(trigger == Trigger.B3Propagation
			? new CompositeTextMapPropagator([new B3Propagator(), new BaggagePropagator()])
			: SdkDefaultPropagator());

		try
		{
			Dictionary<string, string?>? configuration = trigger == Trigger.NewRootSpan ? new() { [NewRootSpanSetting] = "true" } : null;
			var logger = new CapturingLogger();

			await using var host = await CaptureTestHost.StartAsync(
				httpServer ?? new() { CaptureRequestHeaders = ["X-Request-Id"], CaptureResponseHeaders = ["X-Response-Id"] },
				logger,
				MapHeadersAndBody,
				configureTracing,
				configureServices,
				configuration: configuration,
				buildTracerProviderBeforeStart: order == ObserverOrder.EdotFirst,
				captureBody: new() { Enabled = true });

			using var request = newRequest?.Invoke() ?? NewBodyRequest(trigger, contentType);
			using var response = await host.Client.SendAsync(request);
			response.EnsureSuccessStatusCode();

			return (await host.WaitForServerActivityAsync(BodyPath), logger);
		}
		finally
		{
			Sdk.SetDefaultTextMapPropagator(SdkDefaultPropagator());
		}
	}

	private static void AssertPremise(Activity exported, Trigger trigger, ObserverOrder order)
	{
		Assert.True(exported.GetCustomProperty(CreatedByInstrumentationProperty) is not null,
			$"Premise: contrib should have replaced the hosting Activity for {trigger}.");

		var framework = Assert.IsType<Activity>(exported.GetCustomProperty(FrameworkActivityProperty));
		Assert.False(framework.IsAllDataRequested);

		var edotRanFirst = framework.GetTagItem(RequestKey) is not null;
		Assert.True(edotRanFirst == (order == ObserverOrder.EdotFirst),
			$"Premise: the listener should have called {(order == ObserverOrder.EdotFirst ? "EDOT's" : "contrib's")} observer first.");

		switch (trigger)
		{
			case Trigger.B3Propagation:
				Assert.Equal(B3TraceId, exported.TraceId.ToHexString());
				Assert.Equal(B3SpanId, exported.ParentSpanId.ToHexString());
				break;
			case Trigger.NewRootSpan:
				Assert.Equal(default, exported.ParentSpanId);
				Assert.Contains(exported.Links, l => l.Context.TraceId.ToHexString() == TraceId);
				break;
			case Trigger.InvalidTraceState:
				Assert.Equal(TraceId, exported.TraceId.ToHexString());
				Assert.Equal(SpanId, exported.ParentSpanId.ToHexString());
				break;
		}
	}

	private static void AssertBothDirectionsCaptured(Activity exported)
	{
		var missing = new[] { RequestKey, ResponseKey }.Where(key => exported.GetTagItem(key) is null).ToArray();
		Assert.True(missing.Length == 0, $"Not on the exported Activity: {string.Join(", ", missing)}.");

		Assert.Equal(["request-id"], TagArray(exported, RequestKey));
		Assert.Equal(["response-id"], TagArray(exported, ResponseKey));
	}

	[Theory]
	[MemberData(nameof(Cases))]
	public async Task ReplacedHostingActivity_ExportsBothRequestAndResponseHeaders(Trigger trigger, ObserverOrder order)
	{
		var exported = await RunAsync(trigger, order);

		AssertPremise(exported, trigger, order);

		AssertBothDirectionsCaptured(exported);
	}

	/// <summary>
	/// The fix chains EDOT's enrichers after any already configured. Enrichers a user configured earlier still run, and a
	/// header attribute they set is not overwritten.
	/// </summary>
	[Fact]
	public async Task ReplacedHostingActivity_UserEnrichersStillRun_AndTheirHeaderAttributesAreKept()
	{
		var exported = await RunAsync(
			Trigger.B3Propagation,
			ObserverOrder.ContribFirst,
			new() { CaptureRequestHeaders = ["X-Request-Id", "X-User-Owned"], CaptureResponseHeaders = ["X-Response-Id", "X-User-Owned"] },
			configureServices: services => services.Configure<AspNetCoreTraceInstrumentationOptions>(o =>
			{
				o.EnrichWithHttpRequest = (activity, _) =>
				{
					activity.SetTag("test.user.request", "ran");
					activity.SetTag("http.request.header.x-user-owned", "user");
				};
				o.EnrichWithHttpResponse = (activity, _) =>
				{
					activity.SetTag("test.user.response", "ran");
					activity.SetTag("http.response.header.x-user-owned", "user");
				};
			}));

		AssertPremise(exported, Trigger.B3Propagation, ObserverOrder.ContribFirst);

		Assert.Equal("ran", exported.GetTagItem("test.user.request"));
		Assert.Equal("ran", exported.GetTagItem("test.user.response"));
		Assert.Equal("user", exported.GetTagItem("http.request.header.x-user-owned"));
		Assert.Equal("user", exported.GetTagItem("http.response.header.x-user-owned"));

		AssertBothDirectionsCaptured(exported);
	}

	/// <summary>
	/// With assembly scanning skipped EDOT does not register the contrib instrumentation, so the application registers it.
	/// Capture must still cover the replaced Activity.
	/// </summary>
	[Theory]
	[InlineData(null, ObserverOrder.ContribFirst)]
	[InlineData(null, ObserverOrder.EdotFirst)]
	[InlineData("custom", ObserverOrder.ContribFirst)]
	[InlineData("custom", ObserverOrder.EdotFirst)]
	public async Task ReplacedHostingActivity_InstrumentationRegisteredByTheApplication_WithAssemblyScanningSkipped(string? optionsName, ObserverOrder order)
	{
		var exported = await RunAsync(
			Trigger.B3Propagation,
			order,
			configureTracing: t => t.AddAspNetCoreInstrumentation(optionsName, null),
			skipInstrumentationAssemblyScanning: true);

		AssertPremise(exported, Trigger.B3Propagation, order);

		AssertBothDirectionsCaptured(exported);
	}

	[Theory]
	[InlineData(true, ObserverOrder.ContribFirst)]
	[InlineData(true, ObserverOrder.EdotFirst)]
	[InlineData(false, ObserverOrder.ContribFirst)]
	[InlineData(false, ObserverOrder.EdotFirst)]
	public async Task ReplacedHostingActivity_ContravariantUserEnricher_CapturesBothDirections(bool isRequest, ObserverOrder order)
	{
		var exported = await RunAsync(
			Trigger.B3Propagation,
			order,
			configureServices: services => services.Configure<AspNetCoreTraceInstrumentationOptions>(options =>
			{
				Action<Activity, object> prior = (activity, _) => activity.SetTag("test.user.enricher", "ran");
				if (isRequest)
					options.EnrichWithHttpRequest = prior;
				else
					options.EnrichWithHttpResponse = prior;
			}));

		AssertPremise(exported, Trigger.B3Propagation, order);
		Assert.Equal("ran", exported.GetTagItem("test.user.enricher"));

		AssertBothDirectionsCaptured(exported);
	}

	[Theory]
	[InlineData(ObserverOrder.ContribFirst)]
	[InlineData(ObserverOrder.EdotFirst)]
	public async Task ReplacedHostingActivity_UsesCurrentSettingsAndHonorsDisposalDuringTheRequest(ObserverOrder order)
	{
		Sdk.SetDefaultTextMapPropagator(new B3Propagator());
		try
		{
			Action duringRequest = () => { };
			await using var host = await CaptureTestHost.StartAsync(
				new() { CaptureRequestHeaders = ["X-Request-Id"], CaptureResponseHeaders = ["X-Response-Id"] },
				new CapturingLogger(),
				app =>
				{
					app.Use((HttpContext context, RequestDelegate next) =>
					{
						duringRequest();
						return next(context);
					});
					MapHeaders(app);
				},
				buildTracerProviderBeforeStart: order == ObserverOrder.EdotFirst);

			async Task<Activity> SendAsync()
			{
				host.Exported.Clear();
				using var request = NewRequest(Trigger.B3Propagation);
				using var response = await host.Client.SendAsync(request);
				response.EnsureSuccessStatusCode();
				var activity = await host.WaitForServerActivityAsync(Path);
				Assert.NotNull(activity.GetCustomProperty(CreatedByInstrumentationProperty));
				Assert.Equal(B3TraceId, activity.TraceId.ToHexString());
				return activity;
			}

			var initial = await SendAsync();
			AssertPremise(initial, Trigger.B3Propagation, order);
			AssertBothDirectionsCaptured(initial);

			var changed = Capture(["x-user-owned"], ["x-user-owned"]);
			duringRequest = () => Assert.True(host.Components.TraceSettings.TryPublish(changed));
			var updated = await SendAsync();
			Assert.Equal(["request-id"], TagArray(updated, RequestKey));
			Assert.Null(updated.GetTagItem("http.request.header.x-user-owned"));
			Assert.Equal(["from-response"], TagArray(updated, "http.response.header.x-user-owned"));
			Assert.Null(updated.GetTagItem(ResponseKey));

			duringRequest = () => Assert.True(host.Components.TraceSettings.TryPublish(Capture(null)));
			var disabled = await SendAsync();
			Assert.Equal(["from-request"], TagArray(disabled, "http.request.header.x-user-owned"));
			Assert.DoesNotContain(disabled.TagObjects, t => t.Key.StartsWith("http.response.header.", StringComparison.Ordinal));

			duringRequest = () => Assert.True(host.Components.TraceSettings.TryPublish(changed));
			var reenabled = await SendAsync();
			Assert.DoesNotContain(reenabled.TagObjects, t => t.Key.StartsWith("http.request.header.", StringComparison.Ordinal));
			Assert.Equal(["from-response"], TagArray(reenabled, "http.response.header.x-user-owned"));

			duringRequest = host.Components.Dispose;
			var disposed = await SendAsync();
			Assert.Equal(["from-request"], TagArray(disposed, "http.request.header.x-user-owned"));
			Assert.DoesNotContain(disposed.TagObjects, t => t.Key.StartsWith("http.response.header.", StringComparison.Ordinal));

			duringRequest = () => { };
			var afterDisposal = await SendAsync();
			Assert.DoesNotContain(afterDisposal.TagObjects, t =>
				t.Key.StartsWith("http.request.header.", StringComparison.Ordinal) || t.Key.StartsWith("http.response.header.", StringComparison.Ordinal));
		}
		finally
		{
			Sdk.SetDefaultTextMapPropagator(SdkDefaultPropagator());
		}
	}

	[Theory]
	[MemberData(nameof(Cases))]
	public async Task ReplacedHostingActivity_ExportsTheRequestBodyWithBothHeaderDirections(Trigger trigger, ObserverOrder order)
	{
		var (exported, logger) = await RunBodyAsync(trigger, order);

		AssertPremise(exported, trigger, order);

		AssertBothDirectionsCaptured(exported);
		Assert.Equal(Body, exported.GetTagItem(BodyKey));
		Assert.Empty(logger.WithEventId(BodyCaptureSkippedEventId));
		Assert.Empty(logger.WithEventId(CaptureFailedEventId));
	}

	/// <summary>
	/// With no header configured the enrichers are still installed, for the body alone.
	/// </summary>
	[Theory]
	[MemberData(nameof(Cases))]
	public async Task ReplacedHostingActivity_BodyCaptureOnly_ExportsTheRequestBody(Trigger trigger, ObserverOrder order)
	{
		var (exported, _) = await RunBodyAsync(trigger, order, httpServer: new());

		Assert.NotNull(exported.GetCustomProperty(CreatedByInstrumentationProperty));
		Assert.Equal(Body, exported.GetTagItem(BodyKey));
		Assert.DoesNotContain(exported.TagObjects, t => t.Key.StartsWith("http.request.header.", StringComparison.Ordinal));
	}

	/// <summary>
	/// The hosting events and the enrichers both see the request: capture starts once, so the skip is logged once.
	/// </summary>
	[Theory]
	[InlineData(true, ObserverOrder.ContribFirst)]
	[InlineData(true, ObserverOrder.EdotFirst)]
	[InlineData(false, ObserverOrder.ContribFirst)]
	[InlineData(false, ObserverOrder.EdotFirst)]
	public async Task SkippedRequestBody_IsLoggedOnce_WhetherOrNotTheHostingActivityIsReplaced(bool replace, ObserverOrder order)
	{
		var (exported, logger) = await RunBodyAsync(
			Trigger.B3Propagation,
			order,
			contentType: "application/octet-stream",
			newRequest: replace ? null : () =>
			{
				// No B3 parent, so the B3 propagator extracts nothing and contrib keeps the hosting Activity.
				var request = new HttpRequestMessage(HttpMethod.Post, BodyPath) { Content = new StringContent(Body) };
				request.Content.Headers.ContentType = new("application/octet-stream");
				request.Headers.TryAddWithoutValidation("X-Request-Id", "request-id");
				return request;
			});

		Assert.Equal(replace, exported.GetCustomProperty(CreatedByInstrumentationProperty) is not null);
		Assert.Null(exported.GetTagItem(BodyKey));
		var skipped = Assert.Single(logger.WithEventId(BodyCaptureSkippedEventId));
		Assert.Contains(nameof(RequestBodyCaptureSkipReason.MediaTypeNotMatched), skipped.Message, StringComparison.Ordinal);
	}

	/// <summary>
	/// The hosting Stop event and the response enricher can both reach a captured body: it is attached, or here its skip
	/// logged, once, by whichever sees the exported Activity first.
	/// </summary>
	[Theory]
	[InlineData(true, ObserverOrder.ContribFirst)]
	[InlineData(true, ObserverOrder.EdotFirst)]
	[InlineData(false, ObserverOrder.ContribFirst)]
	[InlineData(false, ObserverOrder.EdotFirst)]
	public async Task UndecodableRequestBody_IsLoggedOnce_WhetherOrNotTheHostingActivityIsReplaced(bool replace, ObserverOrder order)
	{
		var (exported, logger) = await RunBodyAsync(
			Trigger.B3Propagation,
			order,
			newRequest: () =>
			{
				var request = replace ? NewRequest(Trigger.B3Propagation, HttpMethod.Post, BodyPath) : new HttpRequestMessage(HttpMethod.Post, BodyPath);
				request.Content = new ByteArrayContent([0xFF, 0xFE, 0xFD]);
				request.Content.Headers.ContentType = new("application/json");
				return request;
			});

		Assert.Equal(replace, exported.GetCustomProperty(CreatedByInstrumentationProperty) is not null);
		Assert.Null(exported.GetTagItem(BodyKey));
		var skipped = Assert.Single(logger.WithEventId(BodyCaptureSkippedEventId));
		Assert.Contains(nameof(RequestBodyCaptureSkipReason.DecodingError), skipped.Message, StringComparison.Ordinal);
	}

	/// <summary>
	/// A new root is sampled on its own, so contrib can record it when the sampler dropped the hosting Activity, here
	/// because its parent was not sampled. The request enricher, which sees the new root, starts the capture that the
	/// hosting Start event declined.
	/// </summary>
	[Theory]
	[InlineData(ObserverOrder.ContribFirst)]
	[InlineData(ObserverOrder.EdotFirst)]
	public async Task NewRootSpan_RecordedWhenTheHostingActivityIsNot_ExportsTheRequestBody(ObserverOrder order)
	{
		var (exported, _) = await RunBodyAsync(
			Trigger.NewRootSpan,
			order,
			newRequest: () =>
			{
				var request = new HttpRequestMessage(HttpMethod.Post, BodyPath) { Content = new StringContent(Body) };
				request.Content.Headers.ContentType = new("application/json");
				request.Headers.TryAddWithoutValidation("traceparent", $"00-{TraceId}-{SpanId}-00");
				return request;
			});

		Assert.NotNull(exported.GetCustomProperty(CreatedByInstrumentationProperty));
		Assert.Equal(default, exported.ParentSpanId);
		var framework = Assert.IsType<Activity>(exported.GetCustomProperty(FrameworkActivityProperty));
		Assert.False(framework.Recorded, "Premise: the sampler should have dropped the hosting Activity.");

		Assert.Equal(Body, exported.GetTagItem(BodyKey));
	}

	[Theory]
	[InlineData(ObserverOrder.ContribFirst)]
	[InlineData(ObserverOrder.EdotFirst)]
	public async Task B3Replacement_NotRecordingWhenTheHostingActivityIs_DoesNotBufferTheRequestBody(ObserverOrder order)
	{
		Sdk.SetDefaultTextMapPropagator(new CompositeTextMapPropagator([new B3Propagator(), new BaggagePropagator()]));
		try
		{
			var logger = new CapturingLogger();
			await using var host = await CaptureTestHost.StartAsync(
				new(), logger, app => app.MapPost(BodyPath, async (HttpContext context) =>
				{
					var activity = Activity.Current!;
					Assert.NotNull(activity.GetCustomProperty(CreatedByInstrumentationProperty));
					Assert.False(activity.IsAllDataRequested);
					var framework = Assert.IsType<Activity>(activity.GetCustomProperty(FrameworkActivityProperty));
					Assert.True(framework.Recorded);

					using var reader = new StreamReader(context.Request.Body, leaveOpen: true);
					var body = await reader.ReadToEndAsync();

					if (context.Request.Body is RequestBodyCaptureStream stream)
					{
						Assert.Equal(0, stream.BufferedBytes);
						Assert.Null(stream.CapturedBuffer);
					}

					return Results.Text(body);
				}),
				buildTracerProviderBeforeStart: order == ObserverOrder.EdotFirst,
				captureBody: new() { Enabled = true });

			using var request = NewBodyRequest(Trigger.B3Propagation);
			request.Headers.Remove("X-B3-Sampled");
			request.Headers.TryAddWithoutValidation("X-B3-Sampled", "0");
			request.Headers.TryAddWithoutValidation("traceparent", $"00-{TraceId}-{SpanId}-01");

			using var response = await host.Client.SendAsync(request);
			response.EnsureSuccessStatusCode();
			Assert.Equal(Body, await response.Content.ReadAsStringAsync());
			Assert.Empty(logger.WithEventId(CaptureFailedEventId));
		}
		finally
		{
			Sdk.SetDefaultTextMapPropagator(SdkDefaultPropagator());
		}
	}

	[Theory]
	[InlineData(ObserverOrder.ContribFirst, false)]
	[InlineData(ObserverOrder.ContribFirst, true)]
	[InlineData(ObserverOrder.EdotFirst, false)]
	[InlineData(ObserverOrder.EdotFirst, true)]
	public async Task RecordingReplacement_CapturesTheBodyRegardlessOfTheReadersActivity(ObserverOrder order, bool suppressContext)
	{
		Sdk.SetDefaultTextMapPropagator(new CompositeTextMapPropagator([new B3Propagator(), new BaggagePropagator()]));
		try
		{
			await using var host = await CaptureTestHost.StartAsync(
				new(), new CapturingLogger(), app => app.MapPost(BodyPath, async (HttpContext context) =>
				{
					Assert.NotNull(Activity.Current!.GetCustomProperty(CreatedByInstrumentationProperty));
					using var child = new Activity("body-reader") { IsAllDataRequested = false }.Start();

					if (suppressContext)
					{
						Task read;
						using (ExecutionContext.SuppressFlow())
							read = Task.Run(() => context.Request.Body.CopyToAsync(Stream.Null));

						await read;
					}
					else
					{
						await context.Request.Body.CopyToAsync(Stream.Null);
					}

					return Results.Ok();
				}),
				buildTracerProviderBeforeStart: order == ObserverOrder.EdotFirst,
				captureBody: new() { Enabled = true });

			using var request = NewBodyRequest(Trigger.B3Propagation);
			using var response = await host.Client.SendAsync(request);
			response.EnsureSuccessStatusCode();

			var exported = await host.WaitForServerActivityAsync(BodyPath);
			Assert.Equal(Body, exported.GetTagItem(BodyKey));
		}
		finally
		{
			Sdk.SetDefaultTextMapPropagator(SdkDefaultPropagator());
		}
	}

	[Fact]
	public async Task RecordingReplacement_WithoutTheRequestEnricher_IsResolvedWhenTheBodyIsRead()
	{
		var (exported, logger) = await RunBodyAsync(
			Trigger.B3Propagation,
			ObserverOrder.EdotFirst,
			configureServices: services => services.PostConfigure<AspNetCoreTraceInstrumentationOptions>(
				options => options.EnrichWithHttpRequest = null));

		AssertPremise(exported, Trigger.B3Propagation, ObserverOrder.EdotFirst);
		Assert.Equal(Body, exported.GetTagItem(BodyKey));
		Assert.Empty(logger.WithEventId(CaptureFailedEventId));
	}

	/// <summary>
	/// Control: with the default propagator, a plain W3C parent matches the one ASP.NET Core found, so contrib keeps the
	/// hosting Activity and both directions are captured whichever observer runs first.
	/// </summary>
	[Theory]
	[InlineData(ObserverOrder.ContribFirst)]
	[InlineData(ObserverOrder.EdotFirst)]
	public async Task PlainTraceparent_KeepsTheHostingActivity_AndCapturesBothDirections(ObserverOrder order)
	{
		Sdk.SetDefaultTextMapPropagator(SdkDefaultPropagator());

		await using var host = await CaptureTestHost.StartAsync(
			new() { CaptureRequestHeaders = ["X-Request-Id"], CaptureResponseHeaders = ["X-Response-Id"] },
			new CapturingLogger(),
			MapHeaders,
			buildTracerProviderBeforeStart: order == ObserverOrder.EdotFirst);

		using var request = new HttpRequestMessage(HttpMethod.Get, Path);
		request.Headers.TryAddWithoutValidation("X-Request-Id", "request-id");
		request.Headers.TryAddWithoutValidation("traceparent", $"00-{TraceId}-{SpanId}-01");
		using var response = await host.Client.SendAsync(request);
		response.EnsureSuccessStatusCode();

		var exported = await host.WaitForServerActivityAsync(Path);

		Assert.Null(exported.GetCustomProperty(CreatedByInstrumentationProperty));
		Assert.Equal(TraceId, exported.TraceId.ToHexString());
		AssertBothDirectionsCaptured(exported);
	}
}
