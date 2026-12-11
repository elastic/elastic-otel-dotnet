// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.IntegrationTests.Helpers;

namespace Elastic.OpenTelemetry.IntegrationTests;

/// <summary>
/// Integration tests that verify the redistributable zip distribution path
/// with auto-instrumentation via the CoreCLR profiler.
/// The test app has no Elastic references — the profiler injects EDOT at runtime.
/// On net10.0+, OpAmp assemblies load via <c>AssemblyLoadContext</c> isolation.
/// </summary>
/// <remarks>
/// Parameterized by TFM so a dep-version regression (e.g. pinning Microsoft.Extensions.*
/// to a higher major than the host's shared framework supplies) surfaces as an
/// asymmetric failure across TFMs rather than going unnoticed on the one we happen to test.
/// </remarks>
[Collection("Redistributable")]
public class AutoInstrDistributionTests
{
	private readonly RedistributableFixture _fixture;

	public AutoInstrDistributionTests(RedistributableFixture fixture) => _fixture = fixture;

	private void AssertFixtureReady() =>
		Assert.True(_fixture.IsReady,
			$"Redistributable fixture failed to initialize — test cannot run.\n{_fixture.InitializationError}");

	private string GetAppPath(string tfm) => tfm switch
	{
		"net10.0" => _fixture.Net10AppPath,
		"net11.0" => _fixture.Net11AppPath,
		_ => throw new ArgumentOutOfRangeException(nameof(tfm), tfm, "No published app for this TFM.")
	};

	[Theory(Timeout = 90_000)]
	[InlineData("net10.0", "", true)]
	[InlineData("net11.0", "", true)]
	[InlineData("net10.0", "OTEL_DOTNET_AUTO_TRACES_ELASTICTRANSPORT_INSTRUMENTATION_ENABLED=false", false)]
	[InlineData("net11.0", "OTEL_DOTNET_AUTO_TRACES_ELASTICTRANSPORT_INSTRUMENTATION_ENABLED=false", false)]
	[InlineData("net10.0", "OTEL_DOTNET_AUTO_INSTRUMENTATION_ENABLED=false", false)]
	[InlineData("net11.0", "OTEL_DOTNET_AUTO_INSTRUMENTATION_ENABLED=false", false)]
	[InlineData("net10.0", "OTEL_DOTNET_AUTO_TRACES_INSTRUMENTATION_ENABLED=false", false)]
	[InlineData("net11.0", "OTEL_DOTNET_AUTO_TRACES_INSTRUMENTATION_ENABLED=false", false)]
	[InlineData("net10.0", "OTEL_DOTNET_AUTO_INSTRUMENTATION_ENABLED=false;OTEL_DOTNET_AUTO_TRACES_ELASTICTRANSPORT_INSTRUMENTATION_ENABLED=true", true)]
	[InlineData("net11.0", "OTEL_DOTNET_AUTO_INSTRUMENTATION_ENABLED=false;OTEL_DOTNET_AUTO_TRACES_ELASTICTRANSPORT_INSTRUMENTATION_ENABLED=true", true)]
	[InlineData("net10.0", "OTEL_DOTNET_AUTO_TRACES_INSTRUMENTATION_ENABLED=false;OTEL_DOTNET_AUTO_TRACES_ELASTICTRANSPORT_INSTRUMENTATION_ENABLED=true", true)]
	[InlineData("net11.0", "OTEL_DOTNET_AUTO_TRACES_INSTRUMENTATION_ENABLED=false;OTEL_DOTNET_AUTO_TRACES_ELASTICTRANSPORT_INSTRUMENTATION_ENABLED=true", true)]
	public async Task AutoInstr_ElasticTransport_FollowsUpstreamEnvironmentConfiguration(string tfm, string variables, bool observed)
	{
		AssertFixtureReady();
		var environment = ProfilerEnvironment.ForCoreCLR(_fixture.InstallationDirectory);
		environment["OTEL_TRACES_EXPORTER"] = "console";
		environment["OTEL_METRICS_EXPORTER"] = "none";
		environment["OTEL_LOGS_EXPORTER"] = "none";
		foreach (var variable in variables.Split(';', StringSplitOptions.RemoveEmptyEntries))
		{
			var pair = variable.Split('=', 2);
			environment[pair[0]] = pair[1];
		}

		await AssertTransportSpans(_fixture.WebApps[tfm], environment, observed);
	}

	[WindowsOnlyFact(Timeout = 180_000)]
	public async Task AutoInstr_NetFramework_ElasticTransport_FollowsUpstreamEnvironmentConfiguration()
	{
		AssertFixtureReady();
		foreach (var (variables, observed) in new[]
		{
			("", true),
			("OTEL_DOTNET_AUTO_TRACES_ELASTICTRANSPORT_INSTRUMENTATION_ENABLED=false", false),
			("OTEL_DOTNET_AUTO_INSTRUMENTATION_ENABLED=false", false),
			("OTEL_DOTNET_AUTO_TRACES_INSTRUMENTATION_ENABLED=false", false),
			("OTEL_DOTNET_AUTO_INSTRUMENTATION_ENABLED=false;OTEL_DOTNET_AUTO_TRACES_ELASTICTRANSPORT_INSTRUMENTATION_ENABLED=true", true),
			("OTEL_DOTNET_AUTO_TRACES_INSTRUMENTATION_ENABLED=false;OTEL_DOTNET_AUTO_TRACES_ELASTICTRANSPORT_INSTRUMENTATION_ENABLED=true", true)
		})
		{
			var environment = ProfilerEnvironment.ForNetFramework(_fixture.InstallationDirectory);
			environment["OTEL_TRACES_EXPORTER"] = "console";
			environment["OTEL_METRICS_EXPORTER"] = "none";
			environment["OTEL_LOGS_EXPORTER"] = "none";
			foreach (var variable in variables.Split(';', StringSplitOptions.RemoveEmptyEntries))
			{
				var pair = variable.Split('=', 2);
				environment[pair[0]] = pair[1];
			}

			await AssertTransportSpans(_fixture.Net462AppPath!, environment, observed).ConfigureAwait(false);
		}
	}

	[Theory(Timeout = 90_000)]
	[InlineData("net10.0", false)]
	[InlineData("net11.0", false)]
	[InlineData("net10.0", true)]
	[InlineData("net11.0", true)]
	public async Task AutoInstr_ElasticTransport_FollowsYamlInsteadOfEnvironment(string tfm, bool observed)
	{
		AssertFixtureReady();
		var configurationPath = Path.Combine(Path.GetTempPath(), $"edot-transport-{Guid.NewGuid():N}.yaml");
		var yaml = $$"""
			file_format: "1.0"
			tracer_provider:
			  processors:
			    - simple:
			        exporter:
			          console: {}
			plugins/development:
			  plugins:
			    - Elastic.OpenTelemetry.AutoInstrumentationPlugin, Elastic.OpenTelemetry.AutoInstrumentation
			instrumentation/development:
			  dotnet:
			    traces: {{(observed ? "{ elastictransport: {} }" : "{}")}}
			""";

		try
		{
			await File.WriteAllTextAsync(configurationPath, yaml);
			var environment = ProfilerEnvironment.ForCoreCLR(_fixture.InstallationDirectory);
			environment["OTEL_EXPERIMENTAL_FILE_BASED_CONFIGURATION_ENABLED"] = "true";
			environment["OTEL_CONFIG_FILE"] = configurationPath;
			environment["OTEL_DOTNET_AUTO_INSTRUMENTATION_ENABLED"] = "false";
			environment["OTEL_DOTNET_AUTO_TRACES_ELASTICTRANSPORT_INSTRUMENTATION_ENABLED"] = observed ? "false" : "true";

			await AssertTransportSpans(_fixture.WebApps[tfm], environment, observed);
		}
		finally
		{
			File.Delete(configurationPath);
		}
	}

	private static async Task AssertTransportSpans(string appPath, Dictionary<string, string> environment, bool observed)
	{
		await using var runner = new TestAppRunner(appPath, environment);
		await runner.RunToCompletionAsync().ConfigureAwait(false);
		runner.AssertExitCodeZero();
		Assert.Contains("APP_COMPLETE", runner.StandardOutput);

		var spans = runner.StandardOutput.Split('\n').Count(line =>
			line.StartsWith("Activity.DisplayName:", StringComparison.Ordinal) && line.Split(':', 2)[1].Trim() == "transport-switch");
		Assert.True(spans == (observed ? 1 : 0), $"Expected {(observed ? 1 : 0)} transport spans, found {spans}.\n{runner.GetDiagnosticSummary()}");
		if (observed)
			Assert.Contains("telemetry.distro.name: elastic", runner.StandardOutput);

		Assert.NotNull(runner.EdotLogFilePath);
		var analyzer = new EdotLogAnalyzer(runner.EdotLogFilePath);
		analyzer.AssertNoErrors();
		analyzer.AssertContainsMessage("Configuring Elastic Distribution of OpenTelemetry .NET defaults for tracing auto-instrumentation.",
			"EDOT must be loaded even when upstream disables the transport source");
	}

	[Theory(Timeout = 90_000)]
	[InlineData("net10.0")]
	[InlineData("net11.0")]
	public async Task AutoInstr_AlcPath_OpAmpWorks(string tfm)
	{
		AssertFixtureReady();

		await using var server = new OpAmpTestServer.OpAmpTestServer("""{"log_level":"debug"}""");
		await server.StartAsync();

		var envVars = ProfilerEnvironment.ForCoreCLR(_fixture.InstallationDirectory);
		envVars["ELASTIC_OTEL_OPAMP_ENDPOINT"] = server.Endpoint;
		envVars["OTEL_SERVICE_NAME"] = $"autoinstr-{tfm}-opamp-test";

		await using var runner = new TestAppRunner(GetAppPath(tfm), envVars);
		await runner.RunToCompletionAsync();

		runner.AssertExitCodeZero();
		Assert.Contains("APP_COMPLETE", runner.StandardOutput);
		Assert.NotNull(runner.EdotLogFilePath);

		var analyzer = new EdotLogAnalyzer(runner.EdotLogFilePath);
		analyzer.AssertNoErrors();
		// Confirms ALC path was used (net10.0+ zip distribution)
		analyzer.AssertContainsEventId(102, "UsingIsolatedLoadContext — confirms ALC path");
		// Confirms ALC loaded assemblies
		analyzer.AssertContainsEventId(150, "AssemblyResolved — confirms ALC loaded assemblies");
		analyzer.AssertContainsEventId(106, "OpAmpClientCreated");
		analyzer.AssertContainsEventId(107, "OpAmpClientStarted");
		Assert.True(server.RequestCount >= 1, "Server should have received at least one request.");
	}

	[Theory(Timeout = 90_000)]
	[InlineData("net10.0")]
	[InlineData("net11.0")]
	public async Task AutoInstr_AlcPath_CentralConfigReceived(string tfm)
	{
		AssertFixtureReady();

		await using var server = new OpAmpTestServer.OpAmpTestServer("""{"log_level":"debug"}""");
		await server.StartAsync();

		var envVars = ProfilerEnvironment.ForCoreCLR(_fixture.InstallationDirectory);
		envVars["ELASTIC_OTEL_OPAMP_ENDPOINT"] = server.Endpoint;
		envVars["OTEL_SERVICE_NAME"] = $"autoinstr-{tfm}-config-test";

		await using var runner = new TestAppRunner(GetAppPath(tfm), envVars);
		await runner.RunToCompletionAsync();

		runner.AssertExitCodeZero();
		Assert.Contains("APP_COMPLETE", runner.StandardOutput);
		Assert.NotNull(runner.EdotLogFilePath);

		var analyzer = new EdotLogAnalyzer(runner.EdotLogFilePath);
		analyzer.AssertNoErrors();
		// Confirms ALC path was used
		analyzer.AssertContainsEventId(102, "UsingIsolatedLoadContext");
		analyzer.AssertContainsEventId(131, "ReceivedInitialCentralConfig");
		analyzer.AssertContainsEventId(200, "ReceivedRemoteConfig");
		analyzer.AssertContainsEventId(205, "ExtractedLogLevel");
	}

	[WindowsOnlyFact(Timeout = 90_000)]
	public async Task AutoInstr_NetFramework_OpAmpWorks()
	{
		AssertFixtureReady();

		await using var server = new OpAmpTestServer.OpAmpTestServer("""{"log_level":"debug"}""");
		await server.StartAsync();

		var envVars = ProfilerEnvironment.ForNetFramework(_fixture.InstallationDirectory);
		envVars["ELASTIC_OTEL_OPAMP_ENDPOINT"] = server.Endpoint;
		envVars["OTEL_SERVICE_NAME"] = "autoinstr-net462-opamp-test";

		await using var runner = new TestAppRunner(_fixture.Net462AppPath, envVars);
		await runner.RunToCompletionAsync();

		runner.AssertExitCodeZero();
		Assert.Contains("APP_COMPLETE", runner.StandardOutput);
		Assert.NotNull(runner.EdotLogFilePath);

		var analyzer = new EdotLogAnalyzer(runner.EdotLogFilePath);
		analyzer.AssertNoErrors();
		// net462 uses the direct path — no ALC isolation
		analyzer.AssertDoesNotContainEventId(102, "net462 should not use ALC isolation");
		analyzer.AssertContainsEventId(101, "InitializingCentralConfig");
		analyzer.AssertContainsEventId(106, "OpAmpClientCreated");
		analyzer.AssertContainsEventId(107, "OpAmpClientStarted");
		Assert.True(server.RequestCount >= 1, "Server should have received at least one request.");
	}

	[WindowsOnlyFact(Timeout = 90_000)]
	public async Task AutoInstr_NetFramework_CentralConfigReceived()
	{
		AssertFixtureReady();

		await using var server = new OpAmpTestServer.OpAmpTestServer("""{"log_level":"debug"}""");
		await server.StartAsync();

		var envVars = ProfilerEnvironment.ForNetFramework(_fixture.InstallationDirectory);
		envVars["ELASTIC_OTEL_OPAMP_ENDPOINT"] = server.Endpoint;
		envVars["OTEL_SERVICE_NAME"] = "autoinstr-net462-config-test";

		await using var runner = new TestAppRunner(_fixture.Net462AppPath, envVars);
		await runner.RunToCompletionAsync();

		runner.AssertExitCodeZero();
		Assert.Contains("APP_COMPLETE", runner.StandardOutput);
		Assert.NotNull(runner.EdotLogFilePath);

		var analyzer = new EdotLogAnalyzer(runner.EdotLogFilePath);
		analyzer.AssertNoErrors();
		analyzer.AssertDoesNotContainEventId(102, "net462 should not use ALC isolation");
		analyzer.AssertContainsEventId(131, "ReceivedInitialCentralConfig");
		analyzer.AssertContainsEventId(200, "ReceivedRemoteConfig");
		analyzer.AssertContainsEventId(205, "ExtractedLogLevel");
	}

	[WindowsOnlyFact(Timeout = 90_000)]
	public async Task AutoInstr_NetFramework_NoOpAmpServer_GracefulFallback()
	{
		AssertFixtureReady();

		var envVars = ProfilerEnvironment.ForNetFramework(_fixture.InstallationDirectory);
		envVars["ELASTIC_OTEL_OPAMP_ENDPOINT"] = "http://127.0.0.1:1";
		envVars["OTEL_SERVICE_NAME"] = "autoinstr-net462-fallback-test";

		await using var runner = new TestAppRunner(_fixture.Net462AppPath, envVars);
		await runner.RunToCompletionAsync();

		runner.AssertExitCodeZero();
		Assert.Contains("APP_COMPLETE", runner.StandardOutput);
		Assert.NotNull(runner.EdotLogFilePath);

		var analyzer = new EdotLogAnalyzer(runner.EdotLogFilePath);
		analyzer.AssertNoErrors(
			allowedErrorEventIds: [116],
			allowedMessageSubstrings: ["Failed to send heartbeat", "Failed to send agent disconnect message"]);
		analyzer.AssertDoesNotContainEventId(131, "Should not receive initial config from unreachable server");
	}

	[Theory(Timeout = 90_000)]
	[InlineData("net10.0")]
	[InlineData("net11.0")]
	public async Task AutoInstr_AlcPath_NoOpAmpServer_GracefulFallback(string tfm)
	{
		AssertFixtureReady();

		var envVars = ProfilerEnvironment.ForCoreCLR(_fixture.InstallationDirectory);
		envVars["ELASTIC_OTEL_OPAMP_ENDPOINT"] = "http://127.0.0.1:1";
		envVars["OTEL_SERVICE_NAME"] = $"autoinstr-{tfm}-fallback-test";

		await using var runner = new TestAppRunner(GetAppPath(tfm), envVars);
		await runner.RunToCompletionAsync();

		runner.AssertExitCodeZero();
		Assert.Contains("APP_COMPLETE", runner.StandardOutput);
		Assert.NotNull(runner.EdotLogFilePath);

		var analyzer = new EdotLogAnalyzer(runner.EdotLogFilePath);
		// Allow EDOT's creation-failed error (EventId 116) and send errors from the
		// upstream OpenTelemetry.OpAmp.Client library (no EDOT EventId — logged via
		// the library's own ILogger category) that are expected when no server is reachable
		analyzer.AssertNoErrors(
			allowedErrorEventIds: [116],
			allowedMessageSubstrings: ["Failed to send heartbeat", "Failed to send agent disconnect message"]);
		// ALC path was still attempted even though OpAmp server is unreachable
		analyzer.AssertContainsEventId(102, "UsingIsolatedLoadContext — ALC path attempted");
		analyzer.AssertDoesNotContainEventId(131, "Should not receive initial config from unreachable server");
	}
}
