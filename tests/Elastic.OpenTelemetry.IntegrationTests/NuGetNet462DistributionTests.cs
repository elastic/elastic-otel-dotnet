// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.IntegrationTests.Helpers;

namespace Elastic.OpenTelemetry.IntegrationTests;

/// <summary>
/// Integration tests that verify the NuGet package distribution path on .NET Framework (net462)
/// using the manual OpenTelemetry SDK builder APIs
/// (<c>Sdk.CreateTracerProviderBuilder().WithElasticDefaults()</c>).
/// </summary>
/// <remarks>
/// <para>
/// These tests run the <c>NuGetConsumer.Net462</c> test app, which has NO dependency on
/// <c>Microsoft.Extensions.Hosting</c>. It uses the manual builder APIs
/// (<c>Sdk.CreateTracerProviderBuilder().WithElasticDefaults()</c> and
/// <c>Sdk.CreateMeterProviderBuilder().WithElasticDefaults()</c>) — the realistic consumption
/// pattern for legacy .NET Framework applications that don't use DI or the Generic Host.
/// </para>
/// <para>
/// Why manual builders instead of hosting? Most legacy net462 apps don't use the Generic Host.
/// While <c>Host.CreateApplicationBuilder</c> IS available on net462 (via the
/// <c>Microsoft.Extensions.Hosting</c> NuGet package targeting netstandard2.0), it's not
/// representative of real-world usage. The hosting/DI path (<c>AddElasticOpenTelemetry</c>)
/// is already tested on a modern runtime by <see cref="NuGetDistributionTests"/> (net10.0).
/// </para>
/// <para>Windows only — .NET Framework does not run on Linux.</para>
/// </remarks>
[Collection("NuGetPackage")]
public class NuGetNet462DistributionTests
{
	private readonly NuGetPackageFixture _fixture;

	public NuGetNet462DistributionTests(NuGetPackageFixture fixture) => _fixture = fixture;

	private void AssertFixtureReady() =>
		Assert.True(_fixture.Net462IsReady,
			$"NuGet net462 fixture failed to initialize — test cannot run.\n{_fixture.Net462InitializationError}");

	[WindowsOnlyFact(Timeout = 30_000)]
	public async Task NuGet_Net462_OpAmpWorks()
	{
		AssertFixtureReady();

		await using var server = new OpAmpTestServer.OpAmpTestServer("""{"log_level":"debug"}""");
		await server.StartAsync();

		var envVars = new Dictionary<string, string>
		{
			["ELASTIC_OTEL_OPAMP_ENDPOINT"] = server.Endpoint,
			["OTEL_SERVICE_NAME"] = "nuget-net462-opamp-test",
		};

		await using var runner = new TestAppRunner(_fixture.Net462AppPath, envVars);
		await runner.RunToCompletionAsync();

		runner.AssertExitCodeZero();
		Assert.Contains("APP_COMPLETE", runner.StandardOutput);
		Assert.NotNull(runner.EdotLogFilePath);

		var analyzer = new EdotLogAnalyzer(runner.EdotLogFilePath);
		analyzer.AssertNoErrors();
		// No ALC on .NET Framework — confirms direct path
		analyzer.AssertDoesNotContainEventId(102, "net462 should not use ALC isolation");
		analyzer.AssertContainsEventId(101, "InitializingCentralConfig");
		analyzer.AssertContainsEventId(106, "OpAmpClientCreated");
		analyzer.AssertContainsEventId(107, "OpAmpClientStarted");
		Assert.True(server.RequestCount >= 1, "Server should have received at least one request.");
	}

	[WindowsOnlyFact(Timeout = 30_000)]
	public async Task NuGet_Net462_CentralConfigReceived()
	{
		AssertFixtureReady();

		await using var server = new OpAmpTestServer.OpAmpTestServer("""{"log_level":"debug"}""");
		await server.StartAsync();

		var envVars = new Dictionary<string, string>
		{
			["ELASTIC_OTEL_OPAMP_ENDPOINT"] = server.Endpoint,
			["OTEL_SERVICE_NAME"] = "nuget-net462-config-test",
		};

		await using var runner = new TestAppRunner(_fixture.Net462AppPath, envVars);
		await runner.RunToCompletionAsync();

		runner.AssertExitCodeZero();
		Assert.NotNull(runner.EdotLogFilePath);

		var analyzer = new EdotLogAnalyzer(runner.EdotLogFilePath);
		analyzer.AssertNoErrors();
		analyzer.AssertContainsEventId(131, "ReceivedInitialCentralConfig");
		analyzer.AssertContainsEventId(200, "ReceivedRemoteConfig");
		analyzer.AssertContainsEventId(205, "ExtractedLogLevel");
	}

	[WindowsOnlyFact(Timeout = 30_000)]
	public async Task NuGet_Net462_NoOpAmpServer_GracefulFallback()
	{
		AssertFixtureReady();

		var envVars = new Dictionary<string, string>
		{
			["ELASTIC_OTEL_OPAMP_ENDPOINT"] = "http://127.0.0.1:1",
			["OTEL_SERVICE_NAME"] = "nuget-net462-fallback-test",
		};

		await using var runner = new TestAppRunner(_fixture.Net462AppPath, envVars);
		await runner.RunToCompletionAsync();

		runner.AssertExitCodeZero();
		Assert.Contains("APP_COMPLETE", runner.StandardOutput);
		Assert.NotNull(runner.EdotLogFilePath);

		var analyzer = new EdotLogAnalyzer(runner.EdotLogFilePath);
		// Allow EDOT's creation-failed error and upstream OpAmp client heartbeat errors
		// (no EDOT EventId — comes from OpenTelemetry.OpAmp.Client library on net462)
		analyzer.AssertNoErrors(
			allowedErrorEventIds: [116],
			allowedMessageSubstrings: ["Failed to send heartbeat"]);
		analyzer.AssertDoesNotContainEventId(131, "Should not receive initial config from unreachable server");
	}

	// Written by the app's ProcessExit handler, which subscribes after EDOT's file logger, once it has logged its entries.
	private const string LaterHandlerCompleteMarker = "LATER_HANDLER_COMPLETE";

	// Matches ProcessExitEventSource.EntryCount in the NuGetConsumer.Net462 app.
	private const int AfterExitEntryCount = 20;

	/// <summary>
	/// The zero-code agent disposes the providers, and makes the final export, in a ProcessExit handler that runs after
	/// EDOT's file logger's. Entries logged from it, in a real .NET Framework process exit, must reach the EDOT log.
	/// </summary>
	[WindowsOnlyFact(Timeout = 30_000)]
	public async Task NuGet_Net462_ProcessExit_WritesEntriesLoggedByLaterHandlers()
	{
		AssertFixtureReady();

		await using var runner = await RunProcessExitScenarioAsync("process-exit");

		AssertAfterExitEntriesWritten(runner);
	}

	// On .NET Framework, all ProcessExit handlers share a budget of about 2 seconds. A handler that runs past it ends the
	// process before the later handlers run, so the zero-code agent's final export is lost. The process still exits with 0.

	/// <summary>
	/// A burst of entries logged just before exit leaves EDOT's log writer behind. EDOT's handler must not spend the
	/// budget writing them all.
	/// </summary>
	[WindowsOnlyFact(Timeout = 30_000)]
	public async Task NuGet_Net462_ProcessExit_WithLogBacklog_LeavesLaterHandlersTheExitBudget()
	{
		AssertFixtureReady();

		await using var runner = await RunProcessExitScenarioAsync("process-exit-backlog");

		AssertLaterHandlerCompletedWithinBudget(runner);
	}

	/// <summary>
	/// With the thread pool starved, EDOT's handler must neither spend the budget waiting for its log writer nor lose the
	/// entries later handlers log.
	/// </summary>
	[WindowsOnlyFact(Timeout = 30_000)]
	public async Task NuGet_Net462_ProcessExit_WhenThreadPoolIsStarved_LeavesLaterHandlersTheExitBudget()
	{
		AssertFixtureReady();

		await using var runner = await RunProcessExitScenarioAsync("process-exit-starved");

		AssertLaterHandlerCompletedWithinBudget(runner);
		AssertAfterExitEntriesWritten(runner);
	}

	private static void AssertAfterExitEntriesWritten(TestAppRunner runner)
	{
		Assert.NotNull(runner.EdotLogFilePath);

		var analyzer = new EdotLogAnalyzer(runner.EdotLogFilePath);
		analyzer.AssertNoErrors();

		var positions = Enumerable.Range(0, AfterExitEntryCount)
			.Select(i => analyzer.IndexOfMessage($"[after-exit-{i}]"))
			.ToList();

		Assert.True(!positions.Contains(-1),
			$"Expected every entry logged after EDOT's ProcessExit handler in the EDOT log.\n{runner.GetDiagnosticSummary()}");
		Assert.Equal(positions.Order(), positions);
	}

	private static void AssertLaterHandlerCompletedWithinBudget(TestAppRunner runner)
	{
		var elapsed = ParseLaterHandlerElapsed(runner);
		Assert.True(elapsed < TimeSpan.FromSeconds(1.5),
			$"Expected the later ProcessExit handler to complete well within the exit budget, but it took {elapsed.TotalMilliseconds:F0}ms.\n" +
			runner.GetDiagnosticSummary());
	}

	private async Task<TestAppRunner> RunProcessExitScenarioAsync(string scenario)
	{
		var envVars = new Dictionary<string, string>
		{
			["NUGET_CONSUMER_SCENARIO"] = scenario,
			["OTEL_SERVICE_NAME"] = $"nuget-net462-{scenario}-test",
		};

		var runner = new TestAppRunner(_fixture.Net462AppPath, envVars);

		try
		{
			await runner.RunToCompletionAsync();

			runner.AssertExitCodeZero();
			Assert.Contains("APP_COMPLETE", runner.StandardOutput);
			Assert.True(runner.StandardOutput.Contains(LaterHandlerCompleteMarker, StringComparison.Ordinal),
				$"The ProcessExit handler subscribed after EDOT's did not complete; the process was ended before it ran.\n" +
				runner.GetDiagnosticSummary());

			return runner;
		}
		catch
		{
			await runner.DisposeAsync();
			throw;
		}
	}

	private static TimeSpan ParseLaterHandlerElapsed(TestAppRunner runner)
	{
		var line = runner.StandardOutput
			.Split('\n')
			.Single(l => l.Contains(LaterHandlerCompleteMarker, StringComparison.Ordinal));

		var value = line[(line.IndexOf("elapsed_ms=", StringComparison.Ordinal) + "elapsed_ms=".Length)..].Trim();
		return TimeSpan.FromMilliseconds(long.Parse(value, System.Globalization.CultureInfo.InvariantCulture));
	}
}
