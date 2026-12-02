// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

extern alias AutoInstrumentation;

using System.Collections.Specialized;
using System.Diagnostics;
using System.Web;
using OpenTelemetry.Instrumentation.AspNet;
using Xunit;
using AutoInstrumentationPlugin = AutoInstrumentation::Elastic.OpenTelemetry.AutoInstrumentationPlugin;

namespace Elastic.OpenTelemetry.NetFramework.Tests;

// The capture variables are set only while the plugin is created, and other tests in this assembly read the
// environment, so these tests must not run alongside them.
[CollectionDefinition(nameof(AutoInstrumentationPluginCollection), DisableParallelization = true)]
public sealed class AutoInstrumentationPluginCollection;

/// <summary>
/// The zero-code install on .NET Framework. The auto-instrumentation assigns its own enrichers and then calls the
/// plugin's <see cref="AspNetTraceInstrumentationOptions"/> hook. The plugin reads its configuration from the
/// environment once, in its static constructor.
/// </summary>
[Collection(nameof(AutoInstrumentationPluginCollection))]
public class AutoInstrumentationPluginTests
{
	private const string RequestHeadersVariable = "ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS";
	private const string ResponseHeadersVariable = "ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_RESPONSE_HEADERS";

	private static readonly AutoInstrumentationPlugin Plugin = CreatePlugin();

	private static AutoInstrumentationPlugin CreatePlugin()
	{
		var previousRequest = Environment.GetEnvironmentVariable(RequestHeadersVariable);
		var previousResponse = Environment.GetEnvironmentVariable(ResponseHeadersVariable);
		Environment.SetEnvironmentVariable(RequestHeadersVariable, "x-zero-code, x-zero-code-multi");
		Environment.SetEnvironmentVariable(ResponseHeadersVariable, "x-zero-code-response");

		try
		{
			return new AutoInstrumentationPlugin();
		}
		finally
		{
			Environment.SetEnvironmentVariable(RequestHeadersVariable, previousRequest);
			Environment.SetEnvironmentVariable(ResponseHeadersVariable, previousResponse);
		}
	}

	private static Activity NewActivity() => new("test") { IsAllDataRequested = true };

	private static FakeRequest Request(params (string Name, string Value)[] headers)
	{
		var collection = new NameValueCollection(StringComparer.OrdinalIgnoreCase);
		foreach (var (name, value) in headers)
			collection.Add(name, value);
		return new FakeRequest(collection);
	}

	private static string[] TagArray(Activity activity, string key) => Assert.IsType<string[]>(activity.GetTagItem(key));

	[Fact]
	public void ConfigureTracesOptions_InstallsEnrichers_ThatCaptureTheHeadersConfiguredInTheEnvironment()
	{
		var options = new AspNetTraceInstrumentationOptions();

		Plugin.ConfigureTracesOptions(options);

		Assert.NotNull(options.EnrichWithHttpRequest);
		Assert.NotNull(options.EnrichWithHttpResponse);

		var activity = NewActivity();
		options.EnrichWithHttpRequest!(activity, Request(("X-Zero-Code", "v"), ("X-Zero-Code-Multi", "1"), ("X-Zero-Code-Multi", "2"), ("X-Other", "o")));

		Assert.Equal(["v"], TagArray(activity, "http.request.header.x-zero-code"));
		Assert.Equal(["1", "2"], TagArray(activity, "http.request.header.x-zero-code-multi"));
		Assert.Null(activity.GetTagItem("http.request.header.x-other"));
	}

	[Fact]
	public void ConfigureTracesOptions_ChainsTheEnrichersAssignedBeforeIt_AndTheyRunFirst()
	{
		var calls = new List<string>();
		var options = new AspNetTraceInstrumentationOptions
		{
			EnrichWithHttpRequest = (activity, _) =>
			{
				calls.Add("upstream-request");
				activity.SetTag("http.request.header.x-zero-code", "upstream");
			},
			EnrichWithHttpResponse = (_, _) => calls.Add("upstream-response")
		};

		Plugin.ConfigureTracesOptions(options);

		var activity = NewActivity();
		options.EnrichWithHttpRequest!(activity, Request(("X-Zero-Code", "edot"), ("X-Zero-Code-Multi", "m")));
		options.EnrichWithHttpResponse!(activity, new FakeResponse(new NameValueCollection { { "X-Zero-Code-Response", "r" } }));

		Assert.Equal(["upstream-request", "upstream-response"], calls);
		Assert.Equal("upstream", activity.GetTagItem("http.request.header.x-zero-code"));
		Assert.Equal(["m"], TagArray(activity, "http.request.header.x-zero-code-multi"));
	}

	private sealed class FakeRequest(NameValueCollection headers) : HttpRequestBase
	{
		public override NameValueCollection Headers => headers;
	}

	private sealed class FakeResponse(NameValueCollection headers) : HttpResponseBase
	{
		public override NameValueCollection Headers => headers;
	}
}
