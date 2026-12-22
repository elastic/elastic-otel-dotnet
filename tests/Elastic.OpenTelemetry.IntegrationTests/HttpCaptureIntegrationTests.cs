// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.IntegrationTests.Helpers;

namespace Elastic.OpenTelemetry.IntegrationTests;

/// <summary>
/// Parses spans written by the OpenTelemetry console exporter, which formats tags with the SDK tag-writer rules
/// (string arrays as JSON-style arrays, other objects via ToString) — the same conversion the OTLP exporter uses.
/// </summary>
internal static class ConsoleExporterOutput
{
	/// <summary>
	/// Returns the tags of the single exported Server span whose <c>url.path</c> is <paramref name="path"/>.
	/// </summary>
	internal static IReadOnlyDictionary<string, string> ServerSpanTags(string stdout, string path) =>
		ServerSpan(stdout, path).Tags;

	/// <summary>
	/// Returns the trace ID and tags of the single exported Server span whose <c>url.path</c> is <paramref name="path"/>.
	/// </summary>
	internal static (string TraceId, IReadOnlyDictionary<string, string> Tags) ServerSpan(string stdout, string path)
	{
		var records = stdout.Split("Activity.TraceId:", StringSplitOptions.RemoveEmptyEntries)
			.Select(ParseRecord)
			.Where(r => r.Kind == "Server" && r.Tags.TryGetValue("url.path", out var p) && p == path)
			.ToArray();

		Assert.True(records.Length == 1, $"Expected exactly one Server span for '{path}', found {records.Length}.\n{stdout}");
		return (records[0].TraceId, records[0].Tags);
	}

	private static (string TraceId, string? Kind, Dictionary<string, string> Tags) ParseRecord(string record)
	{
		// Each record starts with the trace ID, the value of the "Activity.TraceId:" line the output was split on.
		var lines = record.Split('\n');
		var traceId = lines[0].Trim();

		string? kind = null;
		var tags = new Dictionary<string, string>(StringComparer.Ordinal);
		var inTags = false;

		foreach (var rawLine in lines)
		{
			var line = rawLine.TrimEnd('\r');

			if (line.StartsWith("Activity.Kind:", StringComparison.Ordinal))
			{
				kind = line["Activity.Kind:".Length..].Trim();
				continue;
			}

			if (line.StartsWith("Activity.Tags:", StringComparison.Ordinal))
			{
				inTags = true;
				continue;
			}

			if (!inTags)
				continue;

			// Tag lines are indented; the first unindented line ends the tag section.
			if (line.Length == 0 || !char.IsWhiteSpace(line[0]))
			{
				inTags = false;
				continue;
			}

			var trimmed = line.Trim();
			var separator = trimmed.IndexOf(": ", StringComparison.Ordinal);
			if (separator > 0)
				tags[trimmed[..separator]] = trimmed[(separator + 2)..];
		}

		return (traceId, kind, tags);
	}
}

/// <summary>
/// HTTP header and request body capture through the packed Elastic.OpenTelemetry NuGet package.
/// </summary>
[Collection("NuGetPackage")]
public class NuGetHttpCaptureTests(NuGetPackageFixture fixture)
{
	[Theory(Timeout = 60_000)]
	[InlineData("net10.0")]
	[InlineData("net11.0")]
	public async Task NuGet_WebApp_CapturesConfiguredHeadersAndRequestBody(string targetFramework)
	{
		Assert.True(fixture.WebAppsReady, $"Web consumer not available.\n{fixture.WebAppsInitializationError}");

		var envVars = new Dictionary<string, string>
		{
			["ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS"] = "X-Request-Id",
			["ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_RESPONSE_HEADERS"] = "X-Response-Id",
			["ELASTIC_OTEL_CAPTURE_BODY_ENABLED"] = "true",
		};

		await using var runner = new TestAppRunner(fixture.WebApps[targetFramework], envVars);
		await runner.RunToCompletionAsync();

		runner.AssertExitCodeZero();
		Assert.Contains("APP_COMPLETE", runner.StandardOutput);

		var tags = ConsoleExporterOutput.ServerSpanTags(runner.StandardOutput, "/headers");
		Assert.Equal("[\"request-id\"]", tags["http.request.header.x-request-id"]);
		Assert.Equal("[\"response-id\"]", tags["http.response.header.x-response-id"]);

		var bodyTags = ConsoleExporterOutput.ServerSpanTags(runner.StandardOutput, "/body");
		Assert.Equal("{\"name\":\"edot\"}", bodyTags["http.request.body.content"]);

		Assert.NotNull(runner.EdotLogFilePath);
		var analyzer = new EdotLogAnalyzer(runner.EdotLogFilePath);
		analyzer.AssertNoErrors();
		analyzer.AssertContainsEventId(230, "HttpServerCaptureConfigured");
		analyzer.AssertContainsEventId(250, "HttpServerBodyCaptureConfigured");
		analyzer.AssertContainsEventId(231, "HttpServerCaptureAttached");
		analyzer.AssertDoesNotContainEventId(238, "HttpServerCaptureHandlerFailed");
	}

	[Theory(Timeout = 60_000)]
	[InlineData("net10.0")]
	[InlineData("net11.0")]
	public async Task NuGet_ConsoleApp_RegistersWithoutLoadingAspNetCore(string targetFramework)
	{
		Assert.True(fixture.IsReady, $"NuGet fixture failed to initialize.\n{fixture.InitializationError}");

		var envVars = new Dictionary<string, string>
		{
			["ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS"] = "X-Request-Id",
			["ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_RESPONSE_HEADERS"] = "X-Response-Id",
		};

		var appPath = targetFramework switch
		{
			"net10.0" => fixture.Net10AppPath,
			"net11.0" => fixture.Net11AppPath,
			_ => throw new ArgumentOutOfRangeException(nameof(targetFramework))
		};
		await using var runner = new TestAppRunner(appPath, envVars);
		await runner.RunToCompletionAsync();

		runner.AssertExitCodeZero();
		Assert.Contains("APP_COMPLETE", runner.StandardOutput);
		Assert.NotNull(runner.EdotLogFilePath);

		var analyzer = new EdotLogAnalyzer(runner.EdotLogFilePath);
		analyzer.AssertNoErrors();
		analyzer.AssertContainsEventId(230, "HttpServerCaptureConfigured");
		analyzer.AssertDoesNotContainEventId(231, "No ASP.NET Core hosting listener exists in a console application");
		analyzer.AssertContainsMessage("Assembly loaded: Elastic.OpenTelemetry", "the assembly-load log must be active for the next assertion to be meaningful");
		Assert.DoesNotContain(analyzer.Entries, e => e.Message.Contains("Assembly loaded: Microsoft.AspNetCore", StringComparison.Ordinal));
	}
}

/// <summary>
/// HTTP header and request body capture through the profiler install (redistributable zip), including overlap with the upstream
/// auto-instrumentation's own header capture.
/// </summary>
[Collection("Redistributable")]
public class AutoInstrHttpCaptureTests(RedistributableFixture fixture)
{
	private void AssertFixtureReady() =>
		Assert.True(fixture.IsReady, $"Redistributable fixture failed to initialize.\n{fixture.InitializationError}");

	[Theory(Timeout = 90_000)]
	[InlineData("net10.0")]
	[InlineData("net11.0")]
	public async Task AutoInstr_WebApp_CapturesConfiguredHeadersAndRequestBody(string targetFramework)
	{
		AssertFixtureReady();

		var envVars = ProfilerEnvironment.ForCoreCLR(fixture.InstallationDirectory);
		envVars["OTEL_TRACES_EXPORTER"] = "console";
		envVars["OTEL_SERVICE_NAME"] = "autoinstr-http-capture";
		envVars["ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS"] = "X-Request-Id,X-Elastic-Only";
		envVars["ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_RESPONSE_HEADERS"] = "X-Response-Id";
		envVars["ELASTIC_OTEL_CAPTURE_BODY_ENABLED"] = "true";

		await using var runner = new TestAppRunner(fixture.WebApps[targetFramework], envVars);
		await runner.RunToCompletionAsync();

		runner.AssertExitCodeZero();
		Assert.Contains("APP_COMPLETE", runner.StandardOutput);

		var (traceId, tags) = ConsoleExporterOutput.ServerSpan(runner.StandardOutput, "/headers");

		// With the default propagators the contrib instrumentation keeps the hosting Activity, a child of the W3C parent.
		Assert.Equal(W3CTraceId, traceId);
		Assert.Equal("[\"request-id\"]", tags["http.request.header.x-request-id"]);
		Assert.Equal("[\"e1\",\"e2\"]", tags["http.request.header.x-elastic-only"]);
		Assert.Equal("[\"response-id\"]", tags["http.response.header.x-response-id"]);

		var bodyTags = ConsoleExporterOutput.ServerSpanTags(runner.StandardOutput, "/body");
		Assert.Equal("{\"name\":\"edot\"}", bodyTags["http.request.body.content"]);

		Assert.NotNull(runner.EdotLogFilePath);
		var analyzer = new EdotLogAnalyzer(runner.EdotLogFilePath);
		analyzer.AssertNoErrors();
		analyzer.AssertContainsEventId(230, "HttpServerCaptureConfigured");
		analyzer.AssertContainsEventId(250, "HttpServerBodyCaptureConfigured");
		analyzer.AssertContainsEventId(231, "HttpServerCaptureAttached");
		analyzer.AssertDoesNotContainEventId(238, "HttpServerCaptureHandlerFailed");
	}

	/// <summary>
	/// Headers configured through both the Elastic and the upstream settings: upstream owns the shared keys and their
	/// exported shapes (a scalar for one value, a comma-joined scalar for several on ASP.NET Core); the Elastic-only key
	/// keeps EDOT's string array.
	/// </summary>
	[Theory(Timeout = 90_000)]
	[InlineData("net10.0")]
	[InlineData("net11.0")]
	public async Task AutoInstr_WebApp_OverlapWithUpstreamCapture_UpstreamOwnsSharedKeys(string targetFramework)
	{
		AssertFixtureReady();

		var envVars = ProfilerEnvironment.ForCoreCLR(fixture.InstallationDirectory);
		envVars["OTEL_TRACES_EXPORTER"] = "console";
		envVars["OTEL_SERVICE_NAME"] = "autoinstr-http-capture-overlap";
		envVars["OTEL_DOTNET_AUTO_TRACES_ASPNETCORE_INSTRUMENTATION_CAPTURE_REQUEST_HEADERS"] = "X-Shared-Single,X-Shared-Multi";
		envVars["OTEL_DOTNET_AUTO_TRACES_ASPNETCORE_INSTRUMENTATION_CAPTURE_RESPONSE_HEADERS"] = "X-Shared-Response";
		envVars["ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS"] = "X-Shared-Single,X-Shared-Multi,X-Elastic-Only";
		envVars["ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_RESPONSE_HEADERS"] = "X-Shared-Response";

		await using var runner = new TestAppRunner(fixture.WebApps[targetFramework], envVars);
		await runner.RunToCompletionAsync();

		runner.AssertExitCodeZero();

		var tags = ConsoleExporterOutput.ServerSpanTags(runner.StandardOutput, "/headers");
		Assert.Equal("s", tags["http.request.header.x-shared-single"]);
		Assert.Equal("m1,m2", tags["http.request.header.x-shared-multi"]);
		Assert.Equal("shared-response", tags["http.response.header.x-shared-response"]);
		Assert.Equal("[\"e1\",\"e2\"]", tags["http.request.header.x-elastic-only"]);

		Assert.NotNull(runner.EdotLogFilePath);
		new EdotLogAnalyzer(runner.EdotLogFilePath).AssertNoErrors();
	}

	// The W3C and B3 parents AutoInstr.WebApi.Net10 sends with its /headers request.
	private const string W3CTraceId = "0af7651916cd43dd8448eb211c80319c";
	private const string B3TraceId = "463ac35c9f6413ad48485a3953bb6124";

	/// <summary>
	/// With B3 propagation the contrib instrumentation replaces the hosting Activity with one parented on the B3 context,
	/// and exports that one (https://github.com/elastic/elastic-otel-dotnet/issues/509). EDOT must capture both
	/// directions and the request body on it, and the upstream auto-instrumentation's own header capture, an enricher EDOT's must chain after,
	/// must keep working.
	/// </summary>
	[Theory(Timeout = 90_000)]
	[InlineData("net10.0")]
	[InlineData("net11.0")]
	public async Task AutoInstr_WebApp_B3Propagation_CapturesHeadersAndRequestBodyOnTheReplacedActivity(string targetFramework)
	{
		AssertFixtureReady();

		var envVars = ProfilerEnvironment.ForCoreCLR(fixture.InstallationDirectory);
		envVars["OTEL_TRACES_EXPORTER"] = "console";
		envVars["OTEL_SERVICE_NAME"] = "autoinstr-http-capture-b3";
		envVars["OTEL_PROPAGATORS"] = "b3multi";
		envVars["OTEL_DOTNET_AUTO_TRACES_ASPNETCORE_INSTRUMENTATION_CAPTURE_REQUEST_HEADERS"] = "X-Shared-Single";
		envVars["OTEL_DOTNET_AUTO_TRACES_ASPNETCORE_INSTRUMENTATION_CAPTURE_RESPONSE_HEADERS"] = "X-Shared-Response";
		envVars["ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS"] = "X-Request-Id,X-Elastic-Only";
		envVars["ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_RESPONSE_HEADERS"] = "X-Response-Id";
		envVars["ELASTIC_OTEL_CAPTURE_BODY_ENABLED"] = "true";

		await using var runner = new TestAppRunner(fixture.WebApps[targetFramework], envVars);
		await runner.RunToCompletionAsync();

		runner.AssertExitCodeZero();
		Assert.Contains("APP_COMPLETE", runner.StandardOutput);

		var (traceId, tags) = ConsoleExporterOutput.ServerSpan(runner.StandardOutput, "/headers");

		// Premise: the exported span is contrib's replacement, parented on the B3 context.
		Assert.Equal(B3TraceId, traceId);

		Assert.Equal("s", tags["http.request.header.x-shared-single"]);
		Assert.Equal("shared-response", tags["http.response.header.x-shared-response"]);

		Assert.Equal("[\"request-id\"]", tags["http.request.header.x-request-id"]);
		Assert.Equal("[\"e1\",\"e2\"]", tags["http.request.header.x-elastic-only"]);
		Assert.Equal("[\"response-id\"]", tags["http.response.header.x-response-id"]);

		var (bodyTraceId, bodyTags) = ConsoleExporterOutput.ServerSpan(runner.StandardOutput, "/body");
		Assert.Equal(B3TraceId, bodyTraceId);
		Assert.Equal("{\"name\":\"edot\"}", bodyTags["http.request.body.content"]);

		Assert.NotNull(runner.EdotLogFilePath);
		new EdotLogAnalyzer(runner.EdotLogFilePath).AssertNoErrors();
	}

	/// <summary>
	/// With the new-root setting the contrib instrumentation replaces the hosting Activity of a request that has a parent
	/// with a new root, and exports that one (https://github.com/elastic/elastic-otel-dotnet/issues/509). EDOT must capture
	/// both directions and the request body on it.
	/// </summary>
	[Theory(Timeout = 90_000)]
	[InlineData("net10.0")]
	[InlineData("net11.0")]
	public async Task AutoInstr_WebApp_NewRootSpan_CapturesHeadersAndRequestBodyOnTheReplacedActivity(string targetFramework)
	{
		AssertFixtureReady();

		var envVars = ProfilerEnvironment.ForCoreCLR(fixture.InstallationDirectory);
		envVars["OTEL_TRACES_EXPORTER"] = "console";
		envVars["OTEL_SERVICE_NAME"] = "autoinstr-http-capture-new-root";
		envVars["OTEL_DOTNET_EXPERIMENTAL_ASPNETCORE_ENABLE_NEW_ROOT_SPAN"] = "true";
		envVars["ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS"] = "X-Request-Id";
		envVars["ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_RESPONSE_HEADERS"] = "X-Response-Id";
		envVars["ELASTIC_OTEL_CAPTURE_BODY_ENABLED"] = "true";

		await using var runner = new TestAppRunner(fixture.WebApps[targetFramework], envVars);
		await runner.RunToCompletionAsync();

		runner.AssertExitCodeZero();
		Assert.Contains("APP_COMPLETE", runner.StandardOutput);

		var (traceId, tags) = ConsoleExporterOutput.ServerSpan(runner.StandardOutput, "/headers");

		// Premise: the exported span is contrib's new root, not a child of the request's W3C parent.
		Assert.NotEqual(W3CTraceId, traceId);

		Assert.Equal("[\"request-id\"]", tags["http.request.header.x-request-id"]);
		Assert.Equal("[\"response-id\"]", tags["http.response.header.x-response-id"]);

		var (bodyTraceId, bodyTags) = ConsoleExporterOutput.ServerSpan(runner.StandardOutput, "/body");
		Assert.NotEqual(W3CTraceId, bodyTraceId);
		Assert.Equal("{\"name\":\"edot\"}", bodyTags["http.request.body.content"]);

		Assert.NotNull(runner.EdotLogFilePath);
		new EdotLogAnalyzer(runner.EdotLogFilePath).AssertNoErrors();
	}

	[Theory(Timeout = 90_000)]
	[InlineData("net10.0")]
	[InlineData("net11.0")]
	public async Task AutoInstr_ConsoleApp_RegistersWithoutLoadingAspNetCore(string targetFramework)
	{
		AssertFixtureReady();

		var envVars = ProfilerEnvironment.ForCoreCLR(fixture.InstallationDirectory);
		envVars["OTEL_SERVICE_NAME"] = "autoinstr-http-capture-console";
		envVars["ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS"] = "X-Request-Id";
		envVars["ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_RESPONSE_HEADERS"] = "X-Response-Id";

		var appPath = targetFramework switch
		{
			"net10.0" => fixture.Net10AppPath,
			"net11.0" => fixture.Net11AppPath,
			_ => throw new ArgumentOutOfRangeException(nameof(targetFramework))
		};
		await using var runner = new TestAppRunner(appPath, envVars);
		await runner.RunToCompletionAsync();

		runner.AssertExitCodeZero();
		Assert.Contains("APP_COMPLETE", runner.StandardOutput);
		Assert.NotNull(runner.EdotLogFilePath);

		var analyzer = new EdotLogAnalyzer(runner.EdotLogFilePath);
		analyzer.AssertNoErrors();
		analyzer.AssertContainsEventId(230, "HttpServerCaptureConfigured");
		analyzer.AssertDoesNotContainEventId(231, "No ASP.NET Core hosting listener exists in a console application");
		analyzer.AssertContainsMessage("Assembly loaded: Elastic.OpenTelemetry", "the assembly-load log must be active for the next assertion to be meaningful");
		Assert.DoesNotContain(analyzer.Entries, e => e.Message.Contains("Assembly loaded: Microsoft.AspNetCore", StringComparison.Ordinal));
	}
}
