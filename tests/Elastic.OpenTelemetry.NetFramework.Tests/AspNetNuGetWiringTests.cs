// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Collections.Specialized;
using System.Diagnostics;
using System.Web;
using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Core;
using Elastic.OpenTelemetry.Instrumentation;
using Elastic.OpenTelemetry.Instrumentation.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Instrumentation.AspNet;
using OpenTelemetry.Trace;
using Xunit;

namespace Elastic.OpenTelemetry.NetFramework.Tests;

/// <summary>
/// The NuGet install on .NET Framework. Contrib ASP.NET instrumentation registration is gated by assembly scanning,
/// whereas EDOT's HTTP capture options configurator is registered independently under the capture/OpAMP condition.
/// </summary>
public class AspNetNuGetWiringTests
{
	private sealed class Harness(ServiceProvider provider, ElasticOpenTelemetryComponents components, CapturingLogger logger) : IDisposable
	{
		public CapturingLogger Logger { get; } = logger;
		public ElasticOpenTelemetryComponents Components { get; } = components;

		// Resolving the options runs the configure callbacks. Contrib does this when its instrumentation is registered;
		// tests call it explicitly only where explicit resolution is the subject.
		public AspNetTraceInstrumentationOptions Options =>
			provider.GetRequiredService<IOptionsMonitor<AspNetTraceInstrumentationOptions>>().Get(Microsoft.Extensions.Options.Options.DefaultName);

		public int Installed => Logger.WithEventId(237).Count();

		public bool InstrumentationRegistered =>
			Logger.WithEventId(34).Any(e => e.Message.Contains("OpenTelemetry.Instrumentation.AspNet"));

		public void Dispose()
		{
			provider.Dispose();
			Components.Dispose();
		}
	}

	// Builds the tracer provider only. It never resolves the ASP.NET options itself.
	private static Harness Build(
		ElasticOpenTelemetryOptions edotOptions,
		Action<IServiceCollection>? before = null,
		Action<IServiceCollection>? after = null)
	{
		var logger = new CapturingLogger();
		var services = new ServiceCollection();
		before?.Invoke(services);
		services.AddElasticOpenTelemetry(new ElasticOpenTelemetryOptions
		{
			SkipOtlpExporter = true,
			SkipInstrumentationAssemblyScanning = edotOptions.SkipInstrumentationAssemblyScanning,
			AdditionalLogger = logger,
			HttpServer = edotOptions.HttpServer,
			CaptureBody = edotOptions.CaptureBody,
			OpAmpClientOptions = edotOptions.OpAmpClientOptions
		}).WithTracing();
		after?.Invoke(services);

		var provider = services.BuildServiceProvider();
		_ = provider.GetRequiredService<TracerProvider>();
		return new Harness(provider, provider.GetRequiredService<ElasticOpenTelemetryComponents>(), logger);
	}

	private static ElasticOpenTelemetryOptions Capture(bool skipScanning, string[]? request = null, string[]? response = null) =>
		new()
		{
			SkipInstrumentationAssemblyScanning = skipScanning,
			HttpServer = new() { CaptureRequestHeaders = request ?? ["x-wiring"], CaptureResponseHeaders = response ?? [] }
		};

	private static void Manual(IServiceCollection services, Action<AspNetTraceInstrumentationOptions>? configure = null) =>
		services.AddOpenTelemetry().WithTracing(b =>
		{
			if (configure is null)
				b.AddAspNetInstrumentation();
			else
				b.AddAspNetInstrumentation(configure);
		});

	private static HttpRequestBase Request(string name, string value) => new FakeRequest(new NameValueCollection { { name, value } });

	private static Activity NewActivity() => new("test") { IsAllDataRequested = true };

	[Fact]
	public void CaptureConfigured_ChainsEnrichersAfterAnEarlierUserEnricher()
	{
		var calls = new List<string>();

		using var harness = Build(Capture(false, ["x-nuget-wiring"]),
			services => services.Configure<AspNetTraceInstrumentationOptions>(o => o.EnrichWithHttpRequest = (_, _) => calls.Add("user")));

		var options = harness.Options;
		Assert.NotNull(options.EnrichWithHttpRequest);
		Assert.NotNull(options.EnrichWithHttpResponse);

		var activity = NewActivity();
		options.EnrichWithHttpRequest!(activity, Request("X-NuGet-Wiring", "v"));

		Assert.Equal(["user"], calls);
		Assert.Equal(["v"], Assert.IsType<string[]>(activity.GetTagItem("http.request.header.x-nuget-wiring")));

		var installed = Assert.Single(harness.Logger.WithEventId(237));
		Assert.Contains("request enricher: True", installed.Message);
		Assert.Contains("response enricher: False", installed.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void NoCaptureAndNoOpAmp_LeavesContribOptionsUntouched(bool skipScanning)
	{
		using var harness = Build(new ElasticOpenTelemetryOptions { SkipInstrumentationAssemblyScanning = skipScanning },
			skipScanning ? services => Manual(services) : null);

		var options = harness.Options;

		Assert.Null(options.EnrichWithHttpRequest);
		Assert.Null(options.EnrichWithHttpResponse);
		Assert.Equal(0, harness.Installed);
	}

	[Fact]
	public void ScanningEnabled_WithoutCapture_StillRegistersInstrumentation()
	{
		using var harness = Build(new ElasticOpenTelemetryOptions());

		Assert.True(harness.InstrumentationRegistered);
		Assert.Equal(0, harness.Installed);
	}

	[Fact]
	public void BodyCaptureOnly_InstallsTheEnrichers_WhichKeepAndRemoveTheRequestState()
	{
		using var harness = Build(new ElasticOpenTelemetryOptions { CaptureBody = new() { Enabled = true } });

		Assert.Equal(1, harness.Installed);
		Assert.NotNull(harness.Options.EnrichWithHttpRequest);
		Assert.NotNull(harness.Options.EnrichWithHttpResponse);

		var stateProperty = harness.Components.HttpServerCapture.RequestBodyStatePropertyName;
		var activity = NewActivity();

		harness.Options.EnrichWithHttpRequest!(activity, new FakeRequest(new NameValueCollection { { "Content-Type", "application/json" } }, "application/json"));
		Assert.NotNull(activity.GetCustomProperty(stateProperty));

		// No HttpContext.Current here, so nothing is read or attached, but the state is removed.
		harness.Options.EnrichWithHttpResponse!(activity, new FakeResponse([]));
		Assert.Null(activity.GetCustomProperty(stateProperty));
		Assert.Null(activity.GetTagItem("http.request.body.content"));
	}

	[Fact]
	public void ScanningEnabled_WithCapture_RegistersInstrumentationAndCapturesOnce()
	{
		using var harness = Build(Capture(false));

		Assert.True(harness.InstrumentationRegistered);

		var activity = NewActivity();
		harness.Options.EnrichWithHttpRequest!(activity, Request("x-wiring", "v"));

		Assert.Equal(["v"], Assert.IsType<string[]>(activity.GetTagItem("http.request.header.x-wiring")));
		Assert.Equal(1, harness.Installed);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void ScanningDisabled_ManualRegistration_PreservesCapture_InEitherOrder(bool manualBeforeEdot)
	{
		using var harness = Build(Capture(true),
			manualBeforeEdot ? services => Manual(services) : null,
			manualBeforeEdot ? null : services => Manual(services));

		Assert.False(harness.InstrumentationRegistered);

		var activity = NewActivity();
		harness.Options.EnrichWithHttpRequest!(activity, Request("x-wiring", "v"));

		Assert.Equal(["v"], Assert.IsType<string[]>(activity.GetTagItem("http.request.header.x-wiring")));
		Assert.NotNull(harness.Options.EnrichWithHttpResponse);
		Assert.Equal(1, harness.Installed);
	}

	[Fact]
	public void ScanningDisabled_EarlierUserCallback_IsChainedAndRunsFirst()
	{
		var order = new List<string>();

		using var harness = Build(Capture(true), services => Manual(services, o => o.EnrichWithHttpRequest = (a, _) =>
		{
			order.Add("user");
			a.SetTag("user.tag", "kept");
		}));

		var activity = NewActivity();
		harness.Options.EnrichWithHttpRequest!(activity, Request("x-wiring", "v"));

		Assert.Equal(["user"], order);
		Assert.Equal("kept", activity.GetTagItem("user.tag"));
		Assert.Equal(["v"], Assert.IsType<string[]>(activity.GetTagItem("http.request.header.x-wiring")));

		var installed = Assert.Single(harness.Logger.WithEventId(237));
		Assert.Contains("request enricher: True", installed.Message);
		Assert.Contains("response enricher: False", installed.Message);
	}

	[Fact]
	public void ScanningDisabled_LaterUserAssignment_ReplacesOnlyThatDirection()
	{
		var userRequestCalls = 0;

		using var harness = Build(Capture(true, ["x-wiring"], ["x-resp"]), null,
			services => Manual(services, o => o.EnrichWithHttpRequest = (_, _) => userRequestCalls++));

		var options = harness.Options;
		var activity = NewActivity();
		options.EnrichWithHttpRequest!(activity, Request("x-wiring", "v"));

		Assert.Equal(1, userRequestCalls);
		Assert.Null(activity.GetTagItem("http.request.header.x-wiring"));

		// The response direction was not assigned by the user, so EDOT's delegate remains installed.
		Assert.NotNull(options.EnrichWithHttpResponse);
	}

	[Fact]
	public void ScanningDisabled_LaterUserAssignment_ThatChains_PreservesCapture()
	{
		var userCalls = 0;

		using var harness = Build(Capture(true), null, services => Manual(services, o =>
		{
			var prior = o.EnrichWithHttpRequest;
			o.EnrichWithHttpRequest = (a, r) =>
			{
				prior?.Invoke(a, r);
				userCalls++;
			};
		}));

		var activity = NewActivity();
		harness.Options.EnrichWithHttpRequest!(activity, Request("x-wiring", "v"));

		Assert.Equal(1, userCalls);
		Assert.Equal(["v"], Assert.IsType<string[]>(activity.GetTagItem("http.request.header.x-wiring")));
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(false, true)]
	[InlineData(true, false)]
	[InlineData(true, true)]
	public void ScanningEnabledOrManuallyRegistered_DoesNotWrapDelegatesTwice(bool manualRegistration, bool manualBeforeEdot)
	{
		var priorCalls = 0;

		using var harness = Build(Capture(false),
			services =>
			{
				services.Configure<AspNetTraceInstrumentationOptions>(o => o.EnrichWithHttpRequest = (_, _) => priorCalls++);
				if (manualRegistration && manualBeforeEdot)
					Manual(services);
			},
			manualRegistration && !manualBeforeEdot ? services => Manual(services) : null);

		var activity = NewActivity();
		harness.Options.EnrichWithHttpRequest!(activity, Request("x-wiring", "v"));

		Assert.Equal(1, priorCalls);
		Assert.Equal(1, harness.Installed);
		Assert.Equal(["v"], Assert.IsType<string[]>(activity.GetTagItem("http.request.header.x-wiring")));
	}

	[Fact]
	public void OpAmpEnabled_WithEmptyLists_InstallsDormantDelegates_ThatCaptureAfterSettingsSwap()
	{
		// OpAMP needs a service name, which is only configurable through the environment or resource attributes.
		const string serviceNameVariable = "OTEL_SERVICE_NAME";
		var previous = Environment.GetEnvironmentVariable(serviceNameVariable);
		Environment.SetEnvironmentVariable(serviceNameVariable, "nuget-wiring-tests");

		using var restore = new Restore(() => Environment.SetEnvironmentVariable(serviceNameVariable, previous));
		using var harness = Build(new ElasticOpenTelemetryOptions
		{
			SkipInstrumentationAssemblyScanning = true,
			OpAmpClientOptions = new() { Endpoint = "http://localhost:1/v1/opamp" }
		}, services => Manual(services));

		var options = harness.Options;
		Assert.NotNull(options.EnrichWithHttpRequest);
		Assert.NotNull(options.EnrichWithHttpResponse);

		var dormant = NewActivity();
		options.EnrichWithHttpRequest!(dormant, Request("x-live", "v"));
		Assert.Null(dormant.GetTagItem("http.request.header.x-live"));

		harness.Components.TraceSettings.TryPublish(TraceRuntimeSettings.Empty.WithHttpServerCapture(HttpServerCaptureSettings.Create(["x-live"], null)));

		var live = NewActivity();
		options.EnrichWithHttpRequest!(live, Request("x-live", "v"));
		Assert.Equal(["v"], Assert.IsType<string[]>(live.GetTagItem("http.request.header.x-live")));
		Assert.Equal(1, harness.Installed);
	}

	[Fact]
	public void ScanningDisabled_WithoutManualRegistration_DoesNotRegisterInstrumentationOrResolveOptions()
	{
		using var harness = Build(Capture(true));

		Assert.False(harness.InstrumentationRegistered);
		Assert.Equal(0, harness.Installed);
	}

	[Fact]
	public void ScanningDisabled_ExplicitOptionsResolution_ConfiguresOptionsButDoesNotActivateInstrumentation()
	{
		using var harness = Build(Capture(true));

		var options = harness.Options;

		Assert.NotNull(options.EnrichWithHttpRequest);
		Assert.Equal(1, harness.Installed);
		Assert.False(harness.InstrumentationRegistered);
	}

	[Fact]
	public void ChainingFailure_IsLoggedAndNotThrown()
	{
		using var harness = Build(Capture(true));

		var exception = Record.Exception(() => AspNetInstrumentation.ChainAspNetHttpCaptureEnrichers(new ThrowingOptions(), harness.Components));

		Assert.Null(exception);
		Assert.Single(harness.Logger.WithEventId(246));
	}

	private sealed class Restore(Action restore) : IDisposable
	{
		public void Dispose() => restore();
	}

	private sealed class ThrowingOptions
	{
		public Action<Activity, HttpRequestBase>? EnrichWithHttpRequest
		{
			get => null;
			set => throw new InvalidOperationException("setter failure");
		}

		public Action<Activity, HttpResponseBase>? EnrichWithHttpResponse { get; set; }
	}

	private sealed class FakeRequest(NameValueCollection headers, string? contentType = null) : HttpRequestBase
	{
		public override NameValueCollection Headers => headers;

		public override string? ContentType { get => contentType; set => throw new NotSupportedException(); }

		public override int ContentLength => 0;
	}

	private sealed class FakeResponse(NameValueCollection headers) : HttpResponseBase
	{
		public override NameValueCollection Headers => headers;
	}
}
