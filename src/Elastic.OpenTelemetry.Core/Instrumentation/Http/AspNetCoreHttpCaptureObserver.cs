// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

#if NET
using System.Diagnostics;

namespace Elastic.OpenTelemetry.Instrumentation.Http;

/// <summary>
/// Captures configured headers and the request body onto the hosting (server) Activity of the request: request headers
/// at the hosting Start event, response headers and the body at the hosting Stop event.
/// </summary>
/// <remarks>
/// <para>
/// This type names no ASP.NET Core type: the request and response are reached through <c>AspNetCoreAccessors</c>, so
/// the assembly has no ASP.NET Core reference.
/// </para>
/// <para>
/// When the contrib ASP.NET Core instrumentation replaces the hosting Activity, this observer captures onto the exported
/// Activity at one end of the request only: request headers, or response headers and the body. The enrichers installed
/// by <see cref="AspNetCoreHttpCapture"/> cover that case; this observer is the fallback when they are not installed.
/// </para>
/// <para>
/// The predicate only controls whether hosting produces events. Other subscribers can cause events to be delivered
/// while EDOT capture is disabled, so <see cref="OnNext"/> checks the current settings and the Activity on every
/// event.
/// </para>
/// <para>
/// Header and body capture are independent steps: a skip or failure in one never prevents the other.
/// </para>
/// </remarks>
internal sealed class AspNetCoreHttpCaptureObserver(HttpServerCaptureSubscriber subscriber) : IObserver<KeyValuePair<string, object?>>
{
	internal const string ActivityName = "Microsoft.AspNetCore.Hosting.HttpRequestIn";
	internal const string StartEventName = ActivityName + ".Start";
	internal const string StopEventName = ActivityName + ".Stop";

	private readonly HttpServerCaptureSubscriber _subscriber = subscriber;
	private readonly AspNetCoreRequestBodyCapture _requestBodyCapture = new(subscriber.Registration, subscriber);

	/// <summary>
	/// Accepts the hosting Activity name and its Start and Stop events while capture is active and enabled.
	/// </summary>
	internal bool IsEnabled(string name)
	{
		if (!_subscriber.IsCaptureActive)
			return false;

		if (!_subscriber.Registration.TraceSettings.Current.HttpServerCapture.IsEnabled)
			return false;

		return name is ActivityName or StartEventName or StopEventName;
	}

	/// <inheritdoc />
	public void OnNext(KeyValuePair<string, object?> value)
	{
		bool isStart;
		if (value.Key == StartEventName)
			isStart = true;
		else if (value.Key == StopEventName)
			isStart = false;
		else
			return;

		// One read of the settings serves both steps of this event.
		var settings = _subscriber.Registration.TraceSettings.Current.HttpServerCapture;

		if (isStart)
		{
			if (!_subscriber.IsCaptureActive)
				return;

			CaptureHeaders(isStart: true, settings, value.Value);
			StartRequestBodyCapture(settings.RequestBody, value.Value);
		}
		else
		{
			// The body step runs first and even when capture is no longer active, so state from an earlier Start is
			// always cleaned up.
			_requestBodyCapture.Complete(settings.RequestBody, _subscriber.IsCaptureActive, value.Value);

			if (_subscriber.IsCaptureActive)
				CaptureHeaders(isStart: false, settings, value.Value);
		}
	}

	/// <summary>
	/// The hosting Activity of the request being handled, searched for from <see cref="Activity.Current"/> upwards.
	/// </summary>
	/// <remarks>
	/// Hosting raises both events while its own Activity is current, with one exception: a component that starts an
	/// Activity during the request and never stops it (a middleware that is not async leaves its Activity current for
	/// its caller) is still current at the Stop event. The hosting Activity is then an ancestor. When the chain holds
	/// no hosting Activity nothing is captured, so headers and bodies are never written to an unrelated span.
	/// </remarks>
	internal static Activity? FindHostingActivity()
	{
		for (var activity = Activity.Current; activity is not null; activity = activity.Parent)
		{
			if (activity.OperationName == ActivityName)
				return activity;
		}

		return null;
	}

	private void StartRequestBodyCapture(RequestBodyCaptureSettings settings, object? httpContext)
	{
		try
		{
			// Cheapest checks first, as for headers.
			if (!settings.CapturesHttpServerRequests)
				return;

			var activity = FindHostingActivity();
			if (activity is null || !activity.IsAllDataRequested)
				return;

			if (!AspNetCoreAccessors.IsHttpContext(httpContext))
			{
				_subscriber.ReportUnusablePayload(httpContext);
				return;
			}

			_requestBodyCapture.Start(settings, activity, httpContext);
		}
		catch (Exception ex)
		{
			_subscriber.ReportFailure(ex);
		}
	}

	private void CaptureHeaders(bool isStart, HttpServerCaptureSettings settings, object? httpContext)
	{
		try
		{
			// Cheapest checks first. Other subscribers can enable these events while this policy captures only the other
			// direction, and the request may be sampled out. None of those cases should pay for the payload type check or
			// touch ASP.NET Core.
			var capturedHeaders = isStart ? settings.RequestHeaders : settings.ResponseHeaders;
			if (capturedHeaders.Length == 0)
				return;

			var activity = FindHostingActivity();
			if (activity is null || !activity.IsAllDataRequested)
				return;

			// Accessors do not type-check their argument, so the payload is verified before any accessor is called.
			if (!AspNetCoreAccessors.IsHttpContext(httpContext))
			{
				_subscriber.ReportUnusablePayload(httpContext);
				return;
			}

			var headers = isStart ? AspNetCoreAccessors.RequestHeaders(httpContext) : AspNetCoreAccessors.ResponseHeaders(httpContext);

			AspNetCoreHttpCapture.CaptureHeaders(activity, headers, capturedHeaders);
		}
		catch (Exception ex)
		{
			_subscriber.ReportFailure(ex);
		}
	}

	/// <inheritdoc />
	public void OnError(Exception error) { }

	/// <inheritdoc />
	public void OnCompleted() { }
}
#endif
