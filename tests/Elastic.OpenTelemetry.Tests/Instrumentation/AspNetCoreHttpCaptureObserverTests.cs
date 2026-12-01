// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Collections;
using Elastic.OpenTelemetry.Instrumentation.Http;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Primitives;
using static Elastic.OpenTelemetry.Tests.Instrumentation.HttpCaptureTestSupport;

namespace Elastic.OpenTelemetry.Tests.Instrumentation;

/// <summary>
/// Drives the observer through a test-owned "Microsoft.AspNetCore" listener, attached directly (not through
/// global discovery), so that event delivery, the current Activity and the header dictionaries are controlled.
/// </summary>
[Collection("CompositeLoggerSingleton")]
public sealed class AspNetCoreHttpCaptureObserverTests : IDisposable
{
	private const string ActivityName = AspNetCoreHttpCaptureObserver.ActivityName;

	private readonly DiagnosticListener _listener = new(HttpServerCaptureSubscriber.AspNetCoreListenerName);
	private readonly CapturingLogger _logger = new();

	public void Dispose() => _listener.Dispose();

	private HttpServerCaptureSubscriber Attach(HttpServerCaptureRegistration registration)
	{
		var subscriber = new HttpServerCaptureSubscriber(registration, _logger);
		subscriber.OnNext(_listener);
		return subscriber;
	}

	private static Activity NewActivity(bool allDataRequested = true) =>
		new(ActivityName) { IsAllDataRequested = allDataRequested };

	private void Start(Activity activity, HttpContext context) => _listener.StartActivity(activity, context);

	private void Stop(Activity activity, HttpContext context) => _listener.StopActivity(activity, context);

	private static DefaultHttpContext Context(Action<HttpContext>? configure = null)
	{
		var context = new DefaultHttpContext();
		configure?.Invoke(context);
		return context;
	}

	[Fact]
	public void Attach_SubscribesAndLogsAttachedAtDebug()
	{
		var subscriber = Attach(Registration(["x-a"]));

		Assert.Equal(1, subscriber.ListenerSubscriptionCount);
		Assert.Single(_logger.WithEventId(231), e => e.Level == LogLevel.Debug);
	}

	[Fact]
	public void Subscriber_IgnoresListenersWithOtherNames()
	{
		using var other = new DiagnosticListener("Not.AspNetCore");
		var subscriber = new HttpServerCaptureSubscriber(Registration(["x-a"]), _logger);

		subscriber.OnNext(other);

		Assert.Equal(0, subscriber.ListenerSubscriptionCount);
		Assert.Empty(_logger.WithEventId(231));
	}

	[Fact]
	public void Start_CapturesRequestHeaders_Stop_CapturesResponseHeaders()
	{
		Attach(Registration(["x-req"], ["x-resp"]));
		var context = Context(c =>
		{
			c.Request.Headers["X-Req"] = "a";
			c.Response.Headers["X-Resp"] = "early";
		});
		var activity = NewActivity();

		Start(activity, context);

		Assert.Equal(["a"], TagArray(activity, "http.request.header.x-req"));
		Assert.Null(activity.GetTagItem("http.response.header.x-resp"));

		context.Response.Headers["X-Resp"] = "late";
		Stop(activity, context);

		Assert.Equal(["late"], TagArray(activity, "http.response.header.x-resp"));
	}

	[Fact]
	public void Capture_IsCaseInsensitiveLookup_WithLowerCaseKeys()
	{
		Attach(Registration(["x-mixed-case"]));
		var context = Context(c => c.Request.Headers["X-MIXED-Case"] = "v");
		var activity = NewActivity();

		Start(activity, context);

		Assert.Equal(["v"], TagArray(activity, "http.request.header.x-mixed-case"));
	}

	[Fact]
	public void Capture_CopiesValues_SoMutatingTheFrameworkArrayLaterDoesNotChangeTheTag()
	{
		Attach(Registration(["x-multi"]));
		var backing = new[] { "1", "2" };
		var context = Context(c => c.Request.Headers["X-Multi"] = new StringValues(backing));

		// StringValues.ToArray returns the backing array itself, which is why an indexed copy is required.
		Assert.Same(backing, context.Request.Headers["X-Multi"].ToArray());

		var activity = NewActivity();
		Start(activity, context);
		backing[0] = "mutated";

		var captured = TagArray(activity, "http.request.header.x-multi");
		Assert.Equal(["1", "2"], captured);
		Assert.NotSame(backing, captured);
	}

	[Fact]
	public void Capture_EmptyStringValueIsOneElement_AbsentOrZeroValuesAddNoAttribute()
	{
		Attach(Registration(["x-empty", "x-none", "x-absent"]));
		var context = Context(c =>
		{
			c.Request.Headers["X-Empty"] = new StringValues([""]);
			c.Request.Headers["X-None"] = StringValues.Empty;
		});
		var activity = NewActivity();

		Start(activity, context);

		Assert.Equal([""], TagArray(activity, "http.request.header.x-empty"));
		Assert.Null(activity.GetTagItem("http.request.header.x-none"));
		Assert.Null(activity.GetTagItem("http.request.header.x-absent"));
	}

	[Fact]
	public void Capture_NeverOverwritesAnExistingTag()
	{
		Attach(Registration(["x-req"], ["x-resp"]));
		var context = Context(c =>
		{
			c.Request.Headers["X-Req"] = "edot";
			c.Response.Headers["X-Resp"] = "edot";
		});
		var activity = NewActivity();
		activity.SetTag("http.request.header.x-req", "existing");
		activity.SetTag("http.response.header.x-resp", "existing");

		Start(activity, context);
		Stop(activity, context);

		Assert.Equal("existing", activity.GetTagItem("http.request.header.x-req"));
		Assert.Equal("existing", activity.GetTagItem("http.response.header.x-resp"));
	}

	[Fact]
	public void Capture_SkipsActivitiesThatAreNotDataRequested()
	{
		Attach(Registration(["x-req"], ["x-resp"]));
		var context = Context(c =>
		{
			c.Request.Headers["X-Req"] = "a";
			c.Response.Headers["X-Resp"] = "b";
		});
		var activity = NewActivity(allDataRequested: false);

		Start(activity, context);
		Stop(activity, context);

		Assert.Empty(activity.TagObjects);
	}

	[Fact]
	public void Capture_WithNoCurrentActivity_DoesNothingAndDoesNotFail()
	{
		Attach(Registration(["x-req"]));
		var previous = Activity.Current;
		Activity.Current = null;

		try
		{
			_listener.Write(ActivityName + ".Start", Context(c => c.Request.Headers["X-Req"] = "a"));
		}
		finally
		{
			Activity.Current = previous;
		}

		Assert.Empty(_logger.WithEventId(238));
	}

	[Fact]
	public void Stop_WithLeakedDescendantActivityCurrent_CapturesOnTheHostingActivity()
	{
		Attach(Registration(null, ["x-resp"]));
		var context = Context(c => c.Response.Headers["X-Resp"] = "b");
		var hosting = NewActivity();
		Start(hosting, context);

		// Started during the request and never stopped, so the innermost is still current at the Stop event.
		var child = new Activity("leaked-child").Start();
		var grandchild = new Activity("leaked-grandchild").Start();

		try
		{
			// Hosting writes the Stop event before stopping its own Activity, whichever Activity is current.
			_listener.Write(ActivityName + ".Stop", context);
		}
		finally
		{
			grandchild.Stop();
			child.Stop();
			hosting.Stop();
		}

		Assert.Equal(["b"], TagArray(hosting, "http.response.header.x-resp"));
		Assert.Empty(child.TagObjects);
		Assert.Empty(grandchild.TagObjects);
	}

	[Fact]
	public void Capture_WithNoHostingActivityInTheCurrentChain_WritesNothing()
	{
		Attach(Registration(["x-req"], ["x-resp"]));
		var context = Context(c =>
		{
			c.Request.Headers["X-Req"] = "a";
			c.Response.Headers["X-Resp"] = "b";
		});
		var previous = Activity.Current;
		Activity.Current = null;
		var unrelated = new Activity("unrelated").Start();

		try
		{
			_listener.Write(ActivityName + ".Start", context);
			_listener.Write(ActivityName + ".Stop", context);
		}
		finally
		{
			unrelated.Stop();
			Activity.Current = previous;
		}

		Assert.Empty(unrelated.TagObjects);
		Assert.Empty(_logger.WithEventId(238));
	}

	[Fact]
	public void Capture_IgnoresUnrelatedEventsAndNonHttpContextPayloads()
	{
		Attach(Registration(["x-req"], ["x-resp"]));
		var context = Context(c => c.Request.Headers["X-Req"] = "a");
		var activity = NewActivity().Start();

		try
		{
			_listener.Write("Microsoft.AspNetCore.Hosting.UnhandledException", new { httpContext = context, exception = new Exception() });
			_listener.Write("Microsoft.AspNetCore.Diagnostics.UnhandledException", context);
			_listener.Write(ActivityName + ".Start", new object());
			_listener.Write(ActivityName, context);
		}
		finally
		{
			activity.Stop();
		}

		Assert.Empty(activity.TagObjects);
		Assert.Empty(_logger.WithEventId(238));
	}

	[Fact]
	public void UnexpectedPayload_IsLoggedOnceAtDebug_WithThePayloadAndExpectedTypes()
	{
		Attach(Registration(["x-req"], ["x-resp"]));
		var activity = NewActivity().Start();

		try
		{
			_listener.Write(ActivityName + ".Start", new object());
			_listener.Write(ActivityName + ".Stop", "not an HttpContext");
			_listener.Write(ActivityName + ".Start", null);
		}
		finally
		{
			activity.Stop();
		}

		var entry = Assert.Single(_logger.WithEventId(247));
		Assert.Equal(LogLevel.Debug, entry.Level);
		Assert.Contains(typeof(object).AssemblyQualifiedName!, entry.Message);
		Assert.Contains(typeof(HttpContext).AssemblyQualifiedName!, entry.Message);
		Assert.Empty(activity.TagObjects);
		Assert.Empty(_logger.WithEventId(238));
	}

	[Fact]
	public void UnexpectedPayload_IsNotLogged_WhenThereIsNothingToCapture()
	{
		Attach(Registration(["x-req"]));

		// No response headers are configured, so the Stop event returns before its payload is looked at.
		var sampled = NewActivity().Start();
		try
		{
			_listener.Write(ActivityName + ".Stop", new object());
		}
		finally
		{
			sampled.Stop();
		}

		// A sampled-out request returns before its payload is looked at.
		var sampledOut = NewActivity(allDataRequested: false).Start();
		try
		{
			_listener.Write(ActivityName + ".Start", new object());
		}
		finally
		{
			sampledOut.Stop();
		}

		Assert.Empty(_logger.WithEventId(247));
	}

	[Fact]
	public void IsEnabled_AcceptsOnlyTheHostingActivityAndItsStartStopEvents_WhileEnabled()
	{
		var observer = new AspNetCoreHttpCaptureObserver(new HttpServerCaptureSubscriber(Registration(["x-req"]), _logger));

		Assert.True(observer.IsEnabled(ActivityName));
		Assert.True(observer.IsEnabled(ActivityName + ".Start"));
		Assert.True(observer.IsEnabled(ActivityName + ".Stop"));
		Assert.False(observer.IsEnabled("Microsoft.AspNetCore.Hosting.UnhandledException"));
		Assert.False(observer.IsEnabled("Microsoft.AspNetCore.Diagnostics.UnhandledException"));
		Assert.False(observer.IsEnabled("Microsoft.AspNetCore.Hosting.BeginRequest"));
	}

	[Fact]
	public void IsEnabled_IsFalse_WhenDisabledDeactivatedOrDisposed()
	{
		var disabled = new AspNetCoreHttpCaptureObserver(new HttpServerCaptureSubscriber(Registration(null), _logger));
		Assert.False(disabled.IsEnabled(ActivityName + ".Start"));

		var deactivatedRegistration = Registration(["x-req"]);
		var deactivated = new AspNetCoreHttpCaptureObserver(new HttpServerCaptureSubscriber(deactivatedRegistration, _logger));
		deactivatedRegistration.Deactivate();
		Assert.False(deactivated.IsEnabled(ActivityName + ".Start"));

		var disposedSubscriber = new HttpServerCaptureSubscriber(Registration(["x-req"]), _logger);
		var disposed = new AspNetCoreHttpCaptureObserver(disposedSubscriber);
		disposedSubscriber.Dispose();
		Assert.False(disposed.IsEnabled(ActivityName + ".Start"));
	}

	[Fact]
	public void DisabledPolicy_EventsDeliveredByAnotherSubscriber_AreNotCaptured()
	{
		var subscriber = Attach(Registration(null));

		// Another subscriber enabling the events, as contrib would.
		using var other = _listener.Subscribe(new NoOpObserver(), _ => true);

		var context = Context(c => c.Request.Headers["X-Req"] = "a");
		var activity = NewActivity();
		Start(activity, context);
		Stop(activity, context);

		Assert.Empty(activity.TagObjects);
		Assert.Equal(1, subscriber.ListenerSubscriptionCount);
	}

	[Fact]
	public void DeactivatedRegistration_CannotBeRevivedBySwap()
	{
		var registration = Registration(["x-req"]);
		Attach(registration);
		using var other = _listener.Subscribe(new NoOpObserver(), _ => true);

		registration.Deactivate();
		registration.TraceSettings.TryPublish(Capture(["x-req"], ["x-resp"]));

		var context = Context(c => c.Request.Headers["X-Req"] = "a");
		var activity = NewActivity();
		Start(activity, context);
		Stop(activity, context);

		Assert.Empty(activity.TagObjects);
	}

	[Fact]
	public void FailedRequestCapture_DoesNotPreventResponseCapture_AndLogsOnce()
	{
		Attach(Registration(["x-req"], ["x-resp"]));
		var context = new DefaultHttpContext();
		context.Features.Set<IHttpRequestFeature>(new HttpRequestFeature { Headers = new ThrowingHeaderDictionary() });
		context.Response.Headers["X-Resp"] = "b";
		var activity = NewActivity();

		Start(activity, context);
		Stop(activity, context);

		Assert.Equal(["b"], TagArray(activity, "http.response.header.x-resp"));
		var failure = Assert.Single(_logger.WithEventId(238));
		Assert.Equal(LogLevel.Warning, failure.Level);
		Assert.IsType<InvalidOperationException>(failure.Exception);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void HeaderProviderFailure_DoesNotDisableResponseOrLaterCapture(bool throwFromGetter)
	{
		using var subscriber = Attach(Registration(["x-req"], ["x-resp"]));
		var exception = new FileNotFoundException("header provider failure");
		var context = new DefaultHttpContext();
		context.Features.Set<IHttpRequestFeature>(throwFromGetter
			? new ThrowingRequestFeature(exception)
			: new HttpRequestFeature { Headers = new ThrowingHeaderDictionary(exception) });
		context.Response.Headers["X-Resp"] = "first-response";
		var activity = NewActivity();

		Start(activity, context);
		Stop(activity, context);

		Assert.Equal(["first-response"], TagArray(activity, "http.response.header.x-resp"));

		var healthyContext = Context(c =>
		{
			c.Request.Headers["X-Req"] = "next-request";
			c.Response.Headers["X-Resp"] = "next-response";
		});
		var nextActivity = NewActivity();
		Start(nextActivity, healthyContext);
		Stop(nextActivity, healthyContext);

		Assert.Equal(["next-request"], TagArray(nextActivity, "http.request.header.x-req"));
		Assert.Equal(["next-response"], TagArray(nextActivity, "http.response.header.x-resp"));
		Assert.Same(exception, Assert.Single(_logger.WithEventId(238)).Exception);
	}

	[Fact]
	public async Task ConcurrentFailures_LogOnlyTheFirst()
	{
		Attach(Registration(["x-req"]));
		using var start = new Barrier(16);

		var tasks = Enumerable.Range(0, 16).Select(_ => Task.Run(() =>
		{
			var context = new DefaultHttpContext();
			context.Features.Set<IHttpRequestFeature>(new HttpRequestFeature { Headers = new ThrowingHeaderDictionary() });
			var activity = NewActivity();
			start.SignalAndWait();
			Start(activity, context);
			Stop(activity, context);
		}));

		await Task.WhenAll(tasks);

		Assert.Single(_logger.WithEventId(238));
	}

	[Fact]
	public void LoggerFailure_DuringFailureReporting_DoesNotEscape()
	{
		var subscriber = new HttpServerCaptureSubscriber(Registration(["x-req"]), new ThrowingLogger());
		subscriber.OnNext(_listener);
		var context = new DefaultHttpContext();
		context.Features.Set<IHttpRequestFeature>(new HttpRequestFeature { Headers = new ThrowingHeaderDictionary() });

		var exception = Record.Exception(() => Start(NewActivity(), context));

		Assert.Null(exception);
	}

	private sealed class NoOpObserver : IObserver<KeyValuePair<string, object?>>
	{
		public void OnCompleted() { }
		public void OnError(Exception error) { }
		public void OnNext(KeyValuePair<string, object?> value) { }
	}

	private sealed class ThrowingLogger : ILogger
	{
		public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
		public bool IsEnabled(LogLevel logLevel) => true;
		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
			throw new InvalidOperationException("logger failure");
	}

	private sealed class ThrowingRequestFeature(Exception exception) : HttpRequestFeature, IHttpRequestFeature
	{
		IHeaderDictionary IHttpRequestFeature.Headers { get => throw exception; set => throw exception; }
	}

	/// <summary>
	/// A header dictionary whose lookups throw, standing in for a framework or EDOT failure during capture.
	/// </summary>
	private sealed class ThrowingHeaderDictionary(Exception? exception = null) : IHeaderDictionary
	{
		private Exception Failure() => exception ?? new InvalidOperationException("header lookup failure");

		public StringValues this[string key] { get => throw Failure(); set => throw Failure(); }
		public long? ContentLength { get => null; set { } }
		public ICollection<string> Keys => [];
		public ICollection<StringValues> Values => [];
		public int Count => 0;
		public bool IsReadOnly => false;
		public void Add(string key, StringValues value) => throw Failure();
		public void Add(KeyValuePair<string, StringValues> item) => throw Failure();
		public void Clear() { }
		public bool Contains(KeyValuePair<string, StringValues> item) => throw Failure();
		public bool ContainsKey(string key) => throw Failure();
		public void CopyTo(KeyValuePair<string, StringValues>[] array, int arrayIndex) { }
		public IEnumerator<KeyValuePair<string, StringValues>> GetEnumerator() => Enumerable.Empty<KeyValuePair<string, StringValues>>().GetEnumerator();
		public bool Remove(string key) => throw Failure();
		public bool Remove(KeyValuePair<string, StringValues> item) => throw Failure();
		public bool TryGetValue(string key, out StringValues value) => throw Failure();
		IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
	}
}
