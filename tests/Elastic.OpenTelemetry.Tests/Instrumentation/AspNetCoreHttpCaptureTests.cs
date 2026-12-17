// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Instrumentation.Http;
using OpenTelemetry.Instrumentation.AspNetCore;
using static Elastic.OpenTelemetry.Tests.Instrumentation.HttpCaptureTestSupport;

namespace Elastic.OpenTelemetry.Tests.Instrumentation;

/// <summary>
/// The enrichers EDOT chains onto the contrib ASP.NET Core options, installed on an options instance and invoked as contrib
/// invokes them.
/// </summary>
public class AspNetCoreHttpCaptureTests
{
	private const int EnrichersInstalled = 240;
	private const int InstallationFailed = 241;

	private static readonly System.Reflection.PropertyInfo RequestProperty =
		typeof(AspNetCoreTraceInstrumentationOptions).GetProperty(AspNetCoreHttpCapture.RequestEnricherPropertyName)!;

	private static readonly System.Reflection.PropertyInfo ResponseProperty =
		typeof(AspNetCoreTraceInstrumentationOptions).GetProperty(AspNetCoreHttpCapture.ResponseEnricherPropertyName)!;

	private readonly CapturingLogger _logger = new();

	private void Install(AspNetCoreTraceInstrumentationOptions options, HttpServerCaptureRegistration registration) =>
		AspNetCoreHttpCapture.InstallEnrichers(options, RequestProperty, ResponseProperty, registration, _logger);

	private static Activity HostingActivity() => new(AspNetCoreHttpCaptureObserver.ActivityName) { IsAllDataRequested = true };

	private static DefaultHttpContext Context()
	{
		var context = new DefaultHttpContext();
		context.Request.Headers["X-Req"] = new(["a", "b"]);
		context.Response.Headers["X-Resp"] = "r";
		return context;
	}

	[Fact]
	public void InstalledEnrichers_CaptureBothDirections()
	{
		var options = new AspNetCoreTraceInstrumentationOptions();
		Install(options, Registration(["x-req"], ["x-resp"]));

		var context = Context();
		var activity = HostingActivity();
		options.EnrichWithHttpRequest!(activity, context.Request);
		options.EnrichWithHttpResponse!(activity, context.Response);

		Assert.Equal(["a", "b"], TagArray(activity, "http.request.header.x-req"));
		Assert.Equal(["r"], TagArray(activity, "http.response.header.x-resp"));
		Assert.Single(_logger.WithEventId(EnrichersInstalled), e => e.Message.Contains("request enricher: False", StringComparison.Ordinal));
	}

	[Fact]
	public void PriorEnrichers_RunFirst_AndTheAttributesTheySetAreKept()
	{
		var calls = new List<string>();
		var options = new AspNetCoreTraceInstrumentationOptions
		{
			EnrichWithHttpRequest = (activity, _) =>
			{
				calls.Add("prior request");
				activity.SetTag("http.request.header.x-req", "prior");
			},
			EnrichWithHttpResponse = (_, _) => calls.Add("prior response")
		};
		Install(options, Registration(["x-req"], ["x-resp"]));

		var context = Context();
		var activity = HostingActivity();
		options.EnrichWithHttpRequest!(activity, context.Request);
		options.EnrichWithHttpResponse!(activity, context.Response);

		Assert.Equal(["prior request", "prior response"], calls);
		Assert.Equal("prior", activity.GetTagItem("http.request.header.x-req"));
		Assert.Equal(["r"], TagArray(activity, "http.response.header.x-resp"));
		Assert.Single(_logger.WithEventId(EnrichersInstalled), e => e.Message.Contains("request enricher: True", StringComparison.Ordinal));
	}

	[Fact]
	public void SecondInstallation_LeavesTheOptionsUnchanged()
	{
		var options = new AspNetCoreTraceInstrumentationOptions();
		var registration = Registration(["x-req"], ["x-resp"]);
		Install(options, registration);
		var request = options.EnrichWithHttpRequest;
		var response = options.EnrichWithHttpResponse;

		Install(options, registration);

		Assert.Same(request, options.EnrichWithHttpRequest);
		Assert.Same(response, options.EnrichWithHttpResponse);
		Assert.Single(_logger.WithEventId(EnrichersInstalled));
	}

	/// <summary>
	/// Contrib passes <see cref="Activity.Current"/> at the Stop event, which is a span a middleware leaked when it
	/// started an Activity and never stopped it. Only the hosting Activity, or contrib's replacement, is tagged.
	/// </summary>
	[Fact]
	public void ActivityWithAnotherOperationName_IsNotTagged()
	{
		var options = new AspNetCoreTraceInstrumentationOptions();
		Install(options, Registration(["x-req"], ["x-resp"]));

		var context = Context();
		var leaked = new Activity("leaked-by-middleware") { IsAllDataRequested = true };
		options.EnrichWithHttpRequest!(leaked, context.Request);
		options.EnrichWithHttpResponse!(leaked, context.Response);

		Assert.Empty(leaked.TagObjects);
	}

	[Fact]
	public void ActivityNotRecording_OrDeactivatedRegistration_IsNotTagged()
	{
		var options = new AspNetCoreTraceInstrumentationOptions();
		var registration = Registration(["x-req"], ["x-resp"]);
		Install(options, registration);
		var context = Context();

		var notRecording = new Activity(AspNetCoreHttpCaptureObserver.ActivityName) { IsAllDataRequested = false };
		options.EnrichWithHttpRequest!(notRecording, context.Request);
		Assert.Empty(notRecording.TagObjects);

		registration.Deactivate();
		var afterDeactivation = HostingActivity();
		options.EnrichWithHttpRequest!(afterDeactivation, context.Request);
		options.EnrichWithHttpResponse!(afterDeactivation, context.Response);
		Assert.Empty(afterDeactivation.TagObjects);
	}

	[Fact]
	public void MissingProperty_LeavesTheOptionsUnchanged()
	{
		var options = new AspNetCoreTraceInstrumentationOptions();

		AspNetCoreHttpCapture.InstallEnrichers(options, null, ResponseProperty, Registration(["x-req"]), _logger);

		Assert.Null(options.EnrichWithHttpRequest);
		Assert.Null(options.EnrichWithHttpResponse);
		Assert.Empty(_logger.WithEventId(EnrichersInstalled));
		Assert.Empty(_logger.WithEventId(InstallationFailed));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void PriorContravariantMulticastDelegates_RunInOrderAndCaptureBothDirections(bool acceptsAnyActivity)
	{
		var calls = new List<string>();
		var context = Context();
		var activity = HostingActivity();
		var options = new AspNetCoreTraceInstrumentationOptions();

		void First(object receivedActivity, object payload)
		{
			Assert.Same(activity, receivedActivity);
			Assert.True(ReferenceEquals(payload, context.Request) || ReferenceEquals(payload, context.Response));
			var direction = ReferenceEquals(payload, context.Request) ? "request" : "response";
			calls.Add($"{direction}:first");
			Assert.Null(activity.GetTagItem(direction == "request" ? "http.request.header.x-req" : "http.response.header.x-resp"));
		}

		void Second(object _, object payload) =>
			calls.Add(ReferenceEquals(payload, context.Request) ? "request:second" : "response:second");

		if (acceptsAnyActivity)
		{
			Action<object, object> variant = First;
			variant += Second;
			options.EnrichWithHttpRequest = variant;
			options.EnrichWithHttpResponse = variant;
		}
		else
		{
			Action<Activity, object> variant = First;
			variant += Second;
			options.EnrichWithHttpRequest = variant;
			options.EnrichWithHttpResponse = variant;
		}

		Install(options, Registration(["x-req"], ["x-resp"]));
		options.EnrichWithHttpRequest!(activity, context.Request);
		options.EnrichWithHttpResponse!(activity, context.Response);

		Assert.Equal(["request:first", "request:second", "response:first", "response:second"], calls);
		Assert.Equal(["a", "b"], TagArray(activity, "http.request.header.x-req"));
		Assert.Equal(["r"], TagArray(activity, "http.response.header.x-resp"));
		Assert.Single(_logger.WithEventId(EnrichersInstalled));
		Assert.Empty(_logger.WithEventId(InstallationFailed));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void ThrowingContravariantEnricher_PreservesTheExceptionAndStopsTheInvocationList(bool isRequest)
	{
		var exception = new InvalidOperationException("User enricher failed");
		var laterEnricherCalled = false;
		Action<Activity, object> variant = (_, _) => throw exception;
		variant += (_, _) => laterEnricherCalled = true;
		var options = new AspNetCoreTraceInstrumentationOptions();
		if (isRequest)
			options.EnrichWithHttpRequest = variant;
		else
			options.EnrichWithHttpResponse = variant;

		Install(options, Registration(["x-req"], ["x-resp"]));
		var context = Context();
		var activity = HostingActivity();

		var thrown = isRequest
			? Assert.Throws<InvalidOperationException>(() => options.EnrichWithHttpRequest!(activity, context.Request))
			: Assert.Throws<InvalidOperationException>(() => options.EnrichWithHttpResponse!(activity, context.Response));

		Assert.Same(exception, thrown);
		Assert.False(laterEnricherCalled);
		Assert.Empty(activity.TagObjects);
		Assert.Single(_logger.WithEventId(EnrichersInstalled));
		Assert.Empty(_logger.WithEventId(InstallationFailed));
	}
}
