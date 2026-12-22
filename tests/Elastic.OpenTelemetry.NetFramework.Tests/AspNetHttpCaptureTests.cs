// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Web;
using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Instrumentation.Http;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Elastic.OpenTelemetry.NetFramework.Tests;

public class AspNetHttpCaptureTests
{
	private readonly CapturingLogger _logger = new();

	private static HttpServerCaptureRegistration Registration(string[]? request, string[]? response = null) =>
		new(new SettingsHolder<TraceRuntimeSettings>(Settings(request, response)));

	private static TraceRuntimeSettings Settings(string[]? request, string[]? response = null) =>
		TraceRuntimeSettings.Empty.WithHttpServerCapture(HttpServerCaptureSettings.Create(request, response));

	private static Activity NewActivity(bool allDataRequested = true) => new("test") { IsAllDataRequested = allDataRequested };

	private static FakeRequest Request(params (string Name, string Value)[] headers)
	{
		var collection = new NameValueCollection(StringComparer.OrdinalIgnoreCase);
		foreach (var (name, value) in headers)
			collection.Add(name, value);
		return new FakeRequest(collection);
	}

	private static FakeResponse Response(params (string Name, string Value)[] headers)
	{
		var collection = new NameValueCollection(StringComparer.OrdinalIgnoreCase);
		foreach (var (name, value) in headers)
			collection.Add(name, value);
		return new FakeResponse(collection);
	}

	private Action<Activity, HttpRequestBase> RequestEnricher(HttpServerCaptureRegistration registration, Action<Activity, HttpRequestBase>? prior = null) =>
		AspNetHttpCapture.CreateRequestEnricher(registration, _logger, prior);

	private Action<Activity, HttpResponseBase> ResponseEnricher(
		HttpServerCaptureRegistration registration,
		Action<Activity, HttpResponseBase>? prior = null,
		bool integrated = true) =>
		AspNetHttpCapture.CreateResponseEnricher(registration, _logger, prior, () => integrated, () => null);

	private static string[] TagArray(Activity activity, string key) => Assert.IsType<string[]>(activity.GetTagItem(key));

	[Fact]
	public void RequestAndResponseHeaders_AreCapturedAsOwnedStringArrays()
	{
		var registration = Registration(["x-req", "x-multi", "x-absent"], ["x-resp"]);
		var activity = NewActivity();
		var request = Request(("X-REQ", "a"), ("X-Multi", "1"), ("X-Multi", "2"));

		RequestEnricher(registration)(activity, request);
		ResponseEnricher(registration)(activity, Response(("X-Resp", "r")));

		Assert.Equal(["a"], TagArray(activity, "http.request.header.x-req"));
		Assert.Equal(["1", "2"], TagArray(activity, "http.request.header.x-multi"));
		Assert.Null(activity.GetTagItem("http.request.header.x-absent"));
		Assert.Equal(["r"], TagArray(activity, "http.response.header.x-resp"));

		// The captured array is owned: changing the framework collection afterwards does not change it.
		request.Headers.Set("X-Multi", "changed");
		Assert.Equal(["1", "2"], TagArray(activity, "http.request.header.x-multi"));
	}

	[Fact]
	public void CommaJoinedValue_IsKeptAsExposed()
	{
		var activity = NewActivity();

		RequestEnricher(Registration(["x-joined"]))(activity, Request(("X-Joined", "1, 2")));

		Assert.Equal(["1, 2"], TagArray(activity, "http.request.header.x-joined"));
	}

	[Fact]
	public void PriorDelegate_RunsFirst_AndEdotNeverOverwritesItsTags()
	{
		var calls = new List<string>();
		var registration = Registration(["x-req"], ["x-resp"]);
		var activity = NewActivity();

		RequestEnricher(registration, (a, _) =>
		{
			calls.Add("prior-request");
			a.SetTag("http.request.header.x-req", "upstream");
		})(activity, Request(("X-Req", "edot")));

		ResponseEnricher(registration, (a, _) =>
		{
			calls.Add("prior-response");
			a.SetTag("http.response.header.x-resp", new[] { "u1", "u2" });
		})(activity, Response(("X-Resp", "edot")));

		Assert.Equal(["prior-request", "prior-response"], calls);
		Assert.Equal("upstream", activity.GetTagItem("http.request.header.x-req"));
		Assert.Equal(["u1", "u2"], TagArray(activity, "http.response.header.x-resp"));
	}

	[Fact]
	public void Overlap_UpstreamShapesWin_DisjointKeysCoexist()
	{
		// The pinned auto-instrumentation writes a string for one value and string[] for several on ASP.NET.
		static void Upstream(Activity activity, NameValueCollection headers, string prefix, string name)
		{
			var values = headers.GetValues(name);
			if (values is null)
				return;
			if (values.Length == 1)
				activity.SetTag(prefix + name, values[0]);
			else
				activity.SetTag(prefix + name, values);
		}

		var registration = Registration(["x-shared-single", "x-shared-multi", "x-edot"], ["x-shared-resp"]);
		var activity = NewActivity();
		var request = Request(("X-Shared-Single", "s"), ("X-Shared-Multi", "m1"), ("X-Shared-Multi", "m2"), ("X-Edot", "e"), ("X-Upstream", "u"));
		var response = Response(("X-Shared-Resp", "r"));

		RequestEnricher(registration, (a, r) =>
		{
			Upstream(a, r.Headers, "http.request.header.", "x-shared-single");
			Upstream(a, r.Headers, "http.request.header.", "x-shared-multi");
			Upstream(a, r.Headers, "http.request.header.", "x-upstream");
		})(activity, request);
		ResponseEnricher(registration, (a, r) => Upstream(a, r.Headers, "http.response.header.", "x-shared-resp"))(activity, response);

		Assert.Equal("s", Assert.IsType<string>(activity.GetTagItem("http.request.header.x-shared-single")));
		Assert.Equal(["m1", "m2"], TagArray(activity, "http.request.header.x-shared-multi"));
		Assert.Equal("r", Assert.IsType<string>(activity.GetTagItem("http.response.header.x-shared-resp")));
		Assert.Equal(["e"], TagArray(activity, "http.request.header.x-edot"));
		Assert.Equal("u", Assert.IsType<string>(activity.GetTagItem("http.request.header.x-upstream")));
	}

	[Fact]
	public void ResponseOnlyConfiguration_CapturesNoRequestHeaders()
	{
		var registration = Registration(null, ["x-resp"]);
		var activity = NewActivity();

		RequestEnricher(registration)(activity, Request(("X-Resp", "request-side")));
		ResponseEnricher(registration)(activity, Response(("X-Resp", "r")));

		Assert.Null(activity.GetTagItem("http.request.header.x-resp"));
		Assert.Equal(["r"], TagArray(activity, "http.response.header.x-resp"));
	}

	[Fact]
	public void ResponseCapture_DoesNotDependOnTheRequestEnricherHavingRun()
	{
		var activity = NewActivity();

		ResponseEnricher(Registration(["x-req"], ["x-resp"]))(activity, Response(("X-Resp", "r")));

		Assert.Equal(["r"], TagArray(activity, "http.response.header.x-resp"));
	}

	[Fact]
	public void NotDataRequested_CapturesNothing_ButPriorStillRuns()
	{
		var priorRan = false;
		var activity = NewActivity(allDataRequested: false);
		var registration = Registration(["x-req"], ["x-resp"]);

		RequestEnricher(registration, (_, _) => priorRan = true)(activity, Request(("X-Req", "a")));
		ResponseEnricher(registration)(activity, Response(("X-Resp", "r")));

		Assert.True(priorRan);
		Assert.Empty(activity.TagObjects);
	}

	[Fact]
	public void OffToOn_AndOnToOff_UseTheSettingsCurrentAtEachCall()
	{
		var registration = Registration(null);
		var request = RequestEnricher(registration);
		var response = ResponseEnricher(registration);

		// Off to on during a request: request headers skipped, response headers captured.
		var inFlight = NewActivity();
		request(inFlight, Request(("X-Req", "a")));
		registration.TraceSettings.TryPublish(Settings(["x-req"], ["x-resp"]));
		response(inFlight, Response(("X-Resp", "r")));
		Assert.Null(inFlight.GetTagItem("http.request.header.x-req"));
		Assert.Equal(["r"], TagArray(inFlight, "http.response.header.x-resp"));

		// On to off during a request: request header kept, nothing captured at the end.
		var disabledInFlight = NewActivity();
		request(disabledInFlight, Request(("X-Req", "a")));
		registration.TraceSettings.TryPublish(Settings(null));
		response(disabledInFlight, Response(("X-Resp", "r")));
		Assert.Equal(["a"], TagArray(disabledInFlight, "http.request.header.x-req"));
		Assert.Null(disabledInFlight.GetTagItem("http.response.header.x-resp"));
	}

	[Fact]
	public void DeactivatedRegistration_StopsCapture_ButPriorDelegatesStillRun_AndSwapsCannotRevive()
	{
		var calls = new List<string>();
		var registration = Registration(["x-req"], ["x-resp"]);
		var request = RequestEnricher(registration, (_, _) => calls.Add("request"));
		var response = ResponseEnricher(registration, (_, _) => calls.Add("response"));

		registration.Deactivate();
		registration.TraceSettings.TryPublish(Settings(["x-req"], ["x-resp"]));

		var activity = NewActivity();
		request(activity, Request(("X-Req", "a")));
		response(activity, Response(("X-Resp", "r")));

		Assert.Equal(["request", "response"], calls);
		Assert.Empty(activity.TagObjects);
	}

	[Fact]
	public void ClassicPipeline_SkipsResponseCapture_LogsOncePerRegistration_AndLeavesRequestCaptureUnaffected()
	{
		var registration = Registration(["x-req"], ["x-resp"]);
		var request = RequestEnricher(registration);
		var response = ResponseEnricher(registration, integrated: false);

		for (var i = 0; i < 3; i++)
		{
			var activity = NewActivity();
			request(activity, Request(("X-Req", "a")));
			response(activity, new ThrowingResponse());

			Assert.Equal(["a"], TagArray(activity, "http.request.header.x-req"));
			Assert.Null(activity.GetTagItem("http.response.header.x-resp"));
		}

		var warning = Assert.Single(_logger.WithEventId(236));
		Assert.Equal(LogLevel.Warning, warning.Level);
		Assert.Empty(_logger.WithEventId(238));

		// A separate registration warns independently.
		var other = Registration(null, ["x-resp"]);
		ResponseEnricher(other, integrated: false)(NewActivity(), new ThrowingResponse());
		Assert.Equal(2, _logger.WithEventId(236).Count());
	}

	[Fact]
	public void IntegratedPipeline_CapturesResponseHeaders_WithoutWarning()
	{
		var activity = NewActivity();

		ResponseEnricher(Registration(null, ["x-resp"]), integrated: true)(activity, Response(("X-Resp", "r")));

		Assert.Equal(["r"], TagArray(activity, "http.response.header.x-resp"));
		Assert.Empty(_logger.WithEventId(236));
	}

	[Fact]
	public void EdotFailures_AreSwallowed_AndLoggedOncePerRegistration()
	{
		var registration = Registration(["x-req"], ["x-resp"]);
		var request = RequestEnricher(registration);
		var response = ResponseEnricher(registration);

		for (var i = 0; i < 3; i++)
		{
			var activity = NewActivity();
			Assert.Null(Record.Exception(() => request(activity, new ThrowingRequest())));
			Assert.Null(Record.Exception(() => response(activity, new ThrowingResponse())));
		}

		var failure = Assert.Single(_logger.WithEventId(238));
		Assert.IsType<InvalidOperationException>(failure.Exception);
	}

	[Fact]
	public void PriorDelegateException_PropagatesUnchanged()
	{
		var expected = new InvalidOperationException("prior failure");
		var registration = Registration(["x-req"]);

		var actual = Assert.Throws<InvalidOperationException>(() =>
			RequestEnricher(registration, (_, _) => throw expected)(NewActivity(), Request(("X-Req", "a"))));

		Assert.Same(expected, actual);
		Assert.Empty(_logger.WithEventId(238));
	}

	private sealed class FakeRequest(NameValueCollection headers) : HttpRequestBase
	{
		public override NameValueCollection Headers => headers;
	}

	private sealed class FakeResponse(NameValueCollection headers) : HttpResponseBase
	{
		public override NameValueCollection Headers => headers;
	}

	private sealed class ThrowingRequest : HttpRequestBase
	{
		public override NameValueCollection Headers => throw new InvalidOperationException("request headers unavailable");
	}

	// HttpResponse.Headers throws PlatformNotSupportedException outside the integrated pipeline.
	private sealed class ThrowingResponse : HttpResponseBase
	{
		public override NameValueCollection Headers => throw new InvalidOperationException("response headers unavailable");
	}
}

internal sealed class CapturingLogger : ILogger
{
	private readonly ConcurrentQueue<(LogLevel Level, EventId EventId, string Message, Exception? Exception)> _entries = new();

	public IEnumerable<(LogLevel Level, EventId EventId, string Message, Exception? Exception)> WithEventId(int id) =>
		_entries.Where(e => e.EventId.Id == id).ToArray();

	public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

	public bool IsEnabled(LogLevel logLevel) => true;

	public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
		_entries.Enqueue((logLevel, eventId, formatter(state, exception), exception));
}
