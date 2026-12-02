// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

#if NET
using System.Diagnostics;

namespace Elastic.OpenTelemetry.Instrumentation.Http;

/// <summary>
/// Captures configured request headers at the hosting Start event and response headers at the hosting Stop event
/// onto the hosting (server) Activity of the request.
/// </summary>
/// <remarks>
/// <para>
/// This type names no ASP.NET Core type: the request and response headers are reached through
/// <c>AspNetCoreAccessors</c>, so the assembly has no ASP.NET Core reference.
/// </para>
/// <para>
/// The predicate only controls whether hosting produces events. Other subscribers can cause events to be delivered
/// while EDOT capture is disabled, so <see cref="OnNext"/> checks the current settings and the Activity on every
/// event. No per-request state is kept: Start and Stop are independent captures.
/// </para>
/// </remarks>
internal sealed class AspNetCoreHttpCaptureObserver(HttpServerCaptureSubscriber subscriber) : IObserver<KeyValuePair<string, object?>>
{
	internal const string ActivityName = "Microsoft.AspNetCore.Hosting.HttpRequestIn";
	internal const string StartEventName = ActivityName + ".Start";
	internal const string StopEventName = ActivityName + ".Stop";

	private readonly HttpServerCaptureSubscriber _subscriber = subscriber;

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
		try
		{
			if (!_subscriber.IsCaptureActive)
				return;

			bool isStart;
			if (value.Key == StartEventName)
				isStart = true;
			else if (value.Key == StopEventName)
				isStart = false;
			else
				return;

			// Cheapest checks first. Other subscribers can enable these events while this policy is disabled or captures
			// only the other direction, and the request may be sampled out. None of those cases should pay for the
			// payload type check or touch ASP.NET Core.
			var settings = _subscriber.Registration.TraceSettings.Current.HttpServerCapture;
			var capturedHeaders = isStart ? settings.RequestHeaders : settings.ResponseHeaders;
			if (capturedHeaders.Length == 0)
				return;

			var activity = FindHostingActivity();
			if (activity is null || !activity.IsAllDataRequested)
				return;

			// Accessors do not type-check their argument, so the payload is verified before any accessor is called.
			var httpContext = value.Value;
			if (!AspNetCoreAccessors.IsHttpContext(httpContext))
			{
				ReportUnusablePayload(httpContext);
				return;
			}

			var headers = isStart ? AspNetCoreAccessors.RequestHeaders(httpContext) : AspNetCoreAccessors.ResponseHeaders(httpContext);

			foreach (var header in capturedHeaders)
			{
				// Never overwrite a value another instrumentation already set.
				if (activity.GetTagItem(header.AttributeKey) is not null)
					continue;

				if (!headers.TryGetValue(header.Name, out var values) || values.Count == 0)
					continue;

				// StringValues.ToArray can return the framework's backing array, so copy into an array this span owns.
				var copiedValues = new string?[values.Count];
				for (var i = 0; i < values.Count; i++)
					copiedValues[i] = values[i];

				activity.SetTag(header.AttributeKey, copiedValues);
			}
		}
		catch (Exception ex)
		{
			_subscriber.ReportFailure(ex);
		}
	}

	/// <summary>
	/// The hosting Activity of the request being handled, searched for from <see cref="Activity.Current"/> upwards.
	/// </summary>
	/// <remarks>
	/// Hosting raises both events while its own Activity is current, with one exception: a component that starts an
	/// Activity during the request and never stops it (a middleware that is not async leaves its Activity current for
	/// its caller) is still current at the Stop event. The hosting Activity is then an ancestor. When the chain holds
	/// no hosting Activity nothing is captured, so headers are never written to an unrelated span.
	/// </remarks>
	private static Activity? FindHostingActivity()
	{
		for (var activity = Activity.Current; activity is not null; activity = activity.Parent)
		{
			if (activity.OperationName == ActivityName)
				return activity;
		}

		return null;
	}

	/// <summary>
	/// Hosting always supplies an <c>HttpContext</c> with these events, so a payload the accessors cannot use means
	/// capture is not working. Each cause is reported once instead of dropping every request silently.
	/// </summary>
	private void ReportUnusablePayload(object? payload)
	{
		// ASP.NET Core could not be bound: its HttpContext type did not resolve, or a member failed to bind.
		if (payload is not null && !AspNetCoreAccessors.IsAvailable)
		{
			if (!_subscriber.HasReportedFailure)
			{
				_subscriber.ReportFailure(AspNetCoreAccessors.BindingFailure ?? new InvalidOperationException(
					$"HTTP capture is unavailable: '{AspNetCoreAccessors.HttpContextTypeName}' could not be resolved."));
			}

			return;
		}

		// Otherwise the payload itself is the problem: it is null, or another type such as the HttpContext of a second
		// copy of ASP.NET Core loaded into another assembly load context.
		if (!_subscriber.HasReportedUnexpectedPayload)
		{
			_subscriber.ReportUnexpectedPayload(
				payload?.GetType().AssemblyQualifiedName ?? "null",
				AspNetCoreAccessors.ResolvedHttpContextTypeName);
		}
	}

	/// <inheritdoc />
	public void OnError(Exception error) { }

	/// <inheritdoc />
	public void OnCompleted() { }
}
#endif
