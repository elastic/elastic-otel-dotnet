// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Instrumentation.Http;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using static Elastic.OpenTelemetry.Tests.Instrumentation.HttpCaptureTestSupport;

namespace Elastic.OpenTelemetry.Tests.Instrumentation;

/// <summary>
/// Overlap with an upstream header-capture observer that writes unconditionally, in the shapes the pinned
/// auto-instrumentation uses on ASP.NET Core: a string for one value and boxed <see cref="StringValues"/> for several.
/// Both subscribe through <see cref="DiagnosticListener.AllListeners"/>, so callback order depends on subscription
/// order and on whether the hosting listener already existed (replay) or is created afterwards.
/// </summary>
[Collection("CompositeLoggerSingleton")]
public class HttpServerCaptureOverlapTests
{
	// Unique names: EDOT's discovery subscriber attaches to every "Microsoft.AspNetCore" listener in the process.
	private const string SharedSingle = "x-overlap-shared-single";
	private const string SharedMulti = "x-overlap-shared-multi";
	private const string EdotOnly = "x-overlap-edot-only";
	private const string UpstreamOnly = "x-overlap-upstream-only";
	private const string SharedResponse = "x-overlap-shared-response";

	public enum Setup
	{
		CreatedAfter_EdotSubscribedFirst,
		CreatedAfter_UpstreamSubscribedFirst,
		Replayed_EdotSubscribedFirst,
		Replayed_UpstreamSubscribedFirst
	}

	private sealed record Outcome(Activity Activity, bool EdotRanFirst);

	private static Outcome Run(Setup setup)
	{
		var registration = Registration([SharedSingle, SharedMulti, EdotOnly], [SharedResponse]);
		var subscriber = new HttpServerCaptureSubscriber(registration, new CapturingLogger());
		var upstream = new FakeUpstreamDiscovery(
			request: [SharedSingle, SharedMulti, UpstreamOnly],
			response: [SharedResponse]);

		var replay = setup is Setup.Replayed_EdotSubscribedFirst or Setup.Replayed_UpstreamSubscribedFirst;
		var edotFirst = setup is Setup.CreatedAfter_EdotSubscribedFirst or Setup.Replayed_EdotSubscribedFirst;

		DiagnosticListener? listener = null;
		IDisposable? upstreamSubscription = null;

		try
		{
			if (replay)
				listener = upstream.CreateListener();

			if (edotFirst)
			{
				subscriber.Subscribe();
				upstreamSubscription = DiagnosticListener.AllListeners.Subscribe(upstream);
			}
			else
			{
				upstreamSubscription = DiagnosticListener.AllListeners.Subscribe(upstream);
				subscriber.Subscribe();
			}

			listener ??= upstream.CreateListener();

			var context = new DefaultHttpContext();
			context.Request.Headers[SharedSingle] = "s";
			context.Request.Headers[SharedMulti] = new StringValues(["m1", "m2"]);
			context.Request.Headers[EdotOnly] = new StringValues(["e1", "e2"]);
			context.Request.Headers[UpstreamOnly] = "u";
			context.Response.Headers[SharedResponse] = new StringValues(["r1", "r2"]);

			var activity = new Activity(AspNetCoreHttpCaptureObserver.ActivityName) { IsAllDataRequested = true };
			listener.StartActivity(activity, context);
			listener.StopActivity(activity, context);

			return new Outcome(activity, upstream.SawEdotTagBeforeWriting!.Value);
		}
		finally
		{
			subscriber.Dispose();
			upstreamSubscription?.Dispose();
			listener?.Dispose();
		}
	}

	[Theory]
	[InlineData(Setup.CreatedAfter_EdotSubscribedFirst)]
	[InlineData(Setup.CreatedAfter_UpstreamSubscribedFirst)]
	[InlineData(Setup.Replayed_EdotSubscribedFirst)]
	[InlineData(Setup.Replayed_UpstreamSubscribedFirst)]
	public void UpstreamOwnsSharedKeys_AndDisjointKeysKeepTheirOwnShapes(Setup setup)
	{
		var (activity, _) = Run(setup);

		// Shared keys: upstream's value and shape win regardless of order.
		Assert.Equal("s", Assert.IsType<string>(activity.GetTagItem($"http.request.header.{SharedSingle}")));
		Assert.Equal(new StringValues(["m1", "m2"]), Assert.IsType<StringValues>(activity.GetTagItem($"http.request.header.{SharedMulti}")));
		Assert.Equal(new StringValues(["r1", "r2"]), Assert.IsType<StringValues>(activity.GetTagItem($"http.response.header.{SharedResponse}")));

		// Disjoint keys coexist.
		Assert.Equal(["e1", "e2"], TagArray(activity, $"http.request.header.{EdotOnly}"));
		Assert.Equal("u", Assert.IsType<string>(activity.GetTagItem($"http.request.header.{UpstreamOnly}")));
	}

	[Fact]
	public void BothCallbackOrdersAreExercised()
	{
		var orders = Enum.GetValues<Setup>().Select(s => Run(s).EdotRanFirst).ToArray();

		Assert.Contains(true, orders);
		Assert.Contains(false, orders);
	}

	/// <summary>
	/// Mimics the pinned auto-instrumentation's ASP.NET Core header capture: unconditional SetTag with a string for a
	/// single value and boxed StringValues for multiple values. It only attaches to listeners this instance creates.
	/// </summary>
	private sealed class FakeUpstreamDiscovery(string[] request, string[] response) : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>
	{
		private readonly int _threadId = Environment.CurrentManagedThreadId;
		private bool _expectingNewListener;
		private DiagnosticListener? _target;

		internal bool? SawEdotTagBeforeWriting { get; private set; }

		internal DiagnosticListener CreateListener()
		{
			// AllListeners observers are called synchronously from the constructor, before the instance is returned.
			_expectingNewListener = true;
			try
			{
				_target = new DiagnosticListener(HttpServerCaptureSubscriber.AspNetCoreListenerName);
			}
			finally
			{
				_expectingNewListener = false;
			}

			return _target;
		}

		public void OnNext(DiagnosticListener value)
		{
			if (value.Name != HttpServerCaptureSubscriber.AspNetCoreListenerName)
				return;

			var isListenerBeingCreatedHere = _expectingNewListener && Environment.CurrentManagedThreadId == _threadId;
			var isExistingTarget = ReferenceEquals(value, _target);

			if (isListenerBeingCreatedHere || isExistingTarget)
				value.Subscribe(this, _ => true);
		}

		public void OnNext(KeyValuePair<string, object?> value)
		{
			if (value.Value is not HttpContext context || Activity.Current is not { } activity)
				return;

			if (value.Key.EndsWith(".Start", StringComparison.Ordinal))
			{
				SawEdotTagBeforeWriting ??= activity.GetTagItem($"http.request.header.{SharedSingle}") is string[];
				Write(activity, context.Request.Headers, request, "http.request.header.");
			}
			else if (value.Key.EndsWith(".Stop", StringComparison.Ordinal))
			{
				Write(activity, context.Response.Headers, response, "http.response.header.");
			}
		}

		private static void Write(Activity activity, IHeaderDictionary headers, string[] names, string prefix)
		{
			foreach (var name in names)
			{
				if (!headers.TryGetValue(name, out var values) || values.Count == 0)
					continue;

				if (values.Count == 1)
					activity.SetTag(prefix + name, values[0]);
				else
					activity.SetTag(prefix + name, values);
			}
		}

		public void OnCompleted() { }
		public void OnError(Exception error) { }
	}
}
