// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.IntegrationTests.Helpers;
using Xunit;
using Xunit.Abstractions;

namespace Elastic.OpenTelemetry.AotCompatibility.Tests;

/// <summary>
/// Packs Elastic.OpenTelemetry into a local feed once for the test class.
/// </summary>
public sealed class PackedElasticOpenTelemetryFixture : IAsyncLifetime
{
	private readonly LocalNuGetFeed _feed = new();

	internal string PackageVersion { get; private set; } = string.Empty;

	internal string NuGetConfigDirectory { get; } = Path.Combine(Path.GetTempPath(), $"edot-aot-nuget-config-{Guid.NewGuid():N}");

	internal string NuGetConfigPath => Path.Combine(NuGetConfigDirectory, "nuget.config");

	internal string PackagesPath => _feed.PackagesPath;

	public async Task InitializeAsync()
	{
		await _feed.PackProjectAsync(Path.Combine(TestPaths.SolutionRoot, "src", "Elastic.OpenTelemetry", "Elastic.OpenTelemetry.csproj")).ConfigureAwait(false);

		PackageVersion = _feed.GetPackageVersion("Elastic.OpenTelemetry")
			?? throw new InvalidOperationException($"No Elastic.OpenTelemetry package was packed into '{_feed.FeedPath}'.");

		Directory.CreateDirectory(NuGetConfigDirectory);
		_feed.WriteNuGetConfig(NuGetConfigDirectory);
	}

	public Task DisposeAsync()
	{
		_feed.Dispose();
		TestPaths.TryDeleteDirectory(NuGetConfigDirectory);
		return Task.CompletedTask;
	}
}

/// <summary>
/// A non-web console application consuming the packed package, published trimmed and as native AOT with HTTP header
/// capture configured. Registration and disposal must work, and no ASP.NET Core assembly may be loaded or required.
/// </summary>
public class NuGetConsumerAotTests(PackedElasticOpenTelemetryFixture fixture, ITestOutputHelper output) : IClassFixture<PackedElasticOpenTelemetryFixture>
{
	private const string ProjectName = "NuGetConsumer.Aot.Net10";

	[Trait("Category", "AotCompatibility")]
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task PackedConsumer_WithHeaderCaptureConfigured_LoadsNoAspNetCoreAssemblies(bool nativeAot)
	{
		var scratch = Path.Combine(Path.GetTempPath(), $"edot-aot-consumer-{(nativeAot ? "aot" : "trimmed")}-{Guid.NewGuid():N}");
		var publishDirectory = Path.Combine(scratch, "publish");
		var logDirectory = Path.Combine(scratch, "logs");
		Directory.CreateDirectory(logDirectory);

		try
		{
			await PublishAsync(ProjectName, "net10.0", scratch, nativeAot ? PublishMode.NativeAot : PublishMode.Trimmed);
			Assert.Empty(Directory.GetFiles(publishDirectory, "Microsoft.AspNetCore*.dll", SearchOption.AllDirectories));

			await using var app = ProcessRunner.Start(
				Path.Combine(publishDirectory, ProjectName + TestPaths.ExecutableExtension),
				publishDirectory,
				new Dictionary<string, string>
				{
					["ELASTIC_OTEL_SKIP_OTLP_EXPORTER"] = "true",
					["ELASTIC_OTEL_LOG_TARGETS"] = "file",
					["OTEL_DOTNET_AUTO_LOG_DIRECTORY"] = logDirectory,
					["OTEL_LOG_LEVEL"] = "debug",
					["ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS"] = "X-Request-Id,Accept",
					["ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_RESPONSE_HEADERS"] = "Content-Type",
				},
				output);

			await app.WaitForExitAsync(TimeSpan.FromMinutes(2));

			Assert.Equal(0, app.ExitCode);
			Assert.Contains("APP_COMPLETE", app.Output);
			Assert.Contains("ASPNETCORE_ASSEMBLIES=0", app.Output);
			Assert.DoesNotContain("FileNotFoundException", app.Output);
			Assert.DoesNotContain("FileLoadException", app.Output);

			var log = string.Join("\n", Directory.GetFiles(logDirectory, "*.log", SearchOption.AllDirectories).Select(File.ReadAllText));
			output.WriteLine(log);

			Assert.Contains("EventId: 230, EventName: HttpServerCaptureConfigured", log);
			Assert.Contains("Request headers: [x-request-id, accept]", log);
			Assert.DoesNotContain("EventId: 231,", log);
			Assert.DoesNotContain("EventId: 238,", log);
			Assert.DoesNotContain("Assembly loaded: Microsoft.AspNetCore", log);
		}
		finally
		{
			TestPaths.TryDeleteDirectory(scratch);
		}
	}

	/// <summary>
	/// Headers and the request body are captured on trimmed and native AOT web applications, on the hosting span and on
	/// the new root span the contrib ASP.NET Core instrumentation creates in its place. Capture binds to ASP.NET Core by
	/// name on both paths: the hosting events and the enrichers EDOT chains onto the contrib options. The application
	/// registers the contrib instrumentation itself, so the hosting observer runs after contrib's, and only the enrichers
	/// can capture the response headers and the body onto a replacement.
	/// </summary>
	[Trait("Category", "AotCompatibility")]
	[Theory]
	[InlineData(true, "net10.0", false)]
	[InlineData(true, "net10.0", true)]
	[InlineData(false, "net10.0", false)]
	[InlineData(false, "net10.0", true)]
	[InlineData(true, "net11.0", false)]
	[InlineData(true, "net11.0", true)]
	[InlineData(false, "net11.0", false)]
	[InlineData(false, "net11.0", true)]
	public async Task PackedWebConsumer_CapturesHeadersAndRequestBody_WhenTrimmedOrNativeAot(bool nativeAot, string targetFramework, bool replaceActivity)
	{
		const string projectName = "NuGetConsumer.WebApi.Net10";
		var scratch = Path.Combine(Path.GetTempPath(), $"edot-web-consumer-{targetFramework}-{Guid.NewGuid():N}");
		try
		{
			await PublishAsync(projectName, targetFramework, scratch, nativeAot ? PublishMode.NativeAot : PublishMode.Trimmed);
			var executable = Path.Combine(scratch, "publish", projectName + TestPaths.ExecutableExtension);

			var stdout = await RunWebConsumerAsync(executable, replaceActivity, new()
			{
				["ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS"] = "X-Request-Id",
				["ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_RESPONSE_HEADERS"] = "X-Response-Id",
				["ELASTIC_OTEL_CAPTURE_BODY_ENABLED"] = "true",
			});

			var record = NativeAotCompatibilityTests.ServerSpanRecord(stdout, "/headers");
			Assert.NotNull(record);
			NativeAotCompatibilityTests.AssertTag(record, "http.request.header.x-request-id", "request-id");
			NativeAotCompatibilityTests.AssertTag(record, "http.response.header.x-response-id", "response-id");

			var bodyRecord = NativeAotCompatibilityTests.ServerSpanRecord(stdout, "/body");
			Assert.NotNull(bodyRecord);
			AssertBody(bodyRecord);

			if (replaceActivity)
			{
				Assert.Contains("HEADERS_HOSTING_ACTIVITY_REPLACED=True", stdout);
				Assert.Contains("BODY_HOSTING_ACTIVITY_REPLACED=True", stdout);
				Assert.Contains(ReplacedParentLink, record);
				Assert.Contains(ReplacedParentLink, bodyRecord);

				// The application's own enrichers, two entries each, still run for both requests.
				Assert.Contains("USER_REQUEST_ENRICHER_CALLS=4", stdout);
				Assert.Contains("USER_RESPONSE_ENRICHER_CALLS=4", stdout);
			}

			// The same application with only body capture configured: the enrichers are installed for the body alone.
			var bodyOnlyOutput = await RunWebConsumerAsync(executable, replaceActivity, new()
			{
				["ELASTIC_OTEL_CAPTURE_BODY_ENABLED"] = "true",
			});

			var bodyOnlyRecord = NativeAotCompatibilityTests.ServerSpanRecord(bodyOnlyOutput, "/body");
			Assert.NotNull(bodyOnlyRecord);
			AssertBody(bodyOnlyRecord);
			if (replaceActivity)
				Assert.Contains(ReplacedParentLink, bodyOnlyRecord);

			var headersOnlyRecord = NativeAotCompatibilityTests.ServerSpanRecord(bodyOnlyOutput, "/headers");
			Assert.NotNull(headersOnlyRecord);
			Assert.DoesNotContain("http.request.header.", headersOnlyRecord);
			Assert.DoesNotContain("http.response.header.", headersOnlyRecord);
		}
		finally
		{
			TestPaths.TryDeleteDirectory(scratch);
		}
	}

	// The console exporter lists the request's W3C parent as a link of contrib's new root span.
	private const string ReplacedParentLink = "0af7651916cd43dd8448eb211c80319c b7ad6b7169203331";

	private static void AssertBody(string record) =>
		Assert.Contains("http.request.body.content: {\"name\":\"edot\"}", record.Split('\n'));

	private async Task<string> RunWebConsumerAsync(string executable, bool replaceActivity, Dictionary<string, string> captureSettings)
	{
		var environment = new Dictionary<string, string>(captureSettings)
		{
			["ELASTIC_OTEL_SKIP_OTLP_EXPORTER"] = "true",
			["EDOT_TEST_HTTP_CAPTURE_REPLACEMENT"] = replaceActivity ? "true" : "false",
			["OTEL_DOTNET_EXPERIMENTAL_ASPNETCORE_ENABLE_NEW_ROOT_SPAN"] = replaceActivity ? "true" : "false",
		};

		await using var app = ProcessRunner.Start(executable, Path.GetDirectoryName(executable)!, environment, output);

		await app.WaitForExitAsync(TimeSpan.FromMinutes(2));
		Assert.True(app.ExitCode == 0, app.Output);
		Assert.Contains("APP_COMPLETE", app.Output);
		return app.Output;
	}

	// Assembly scanning registers contrib instrumentation the application references, so trimming the application must
	// not change what is registered. Native AOT does not scan, and is not covered here.
	[Trait("Category", "AotCompatibility")]
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task PackedConsumer_RegistersReferencedContribInstrumentation_WhetherOrNotTrimmed(bool trimmed)
	{
		var scratch = Path.Combine(Path.GetTempPath(), $"edot-scanning-consumer-{(trimmed ? "trimmed" : "untrimmed")}-{Guid.NewGuid():N}");
		var publishDirectory = Path.Combine(scratch, "publish");
		var logDirectory = Path.Combine(scratch, "logs");
		Directory.CreateDirectory(logDirectory);

		try
		{
			await PublishAsync(ProjectName, "net10.0", scratch, trimmed ? PublishMode.Trimmed : PublishMode.Untrimmed);

			await using var app = ProcessRunner.Start(
				Path.Combine(publishDirectory, ProjectName + TestPaths.ExecutableExtension),
				publishDirectory,
				new Dictionary<string, string>
				{
					["ELASTIC_OTEL_SKIP_OTLP_EXPORTER"] = "true",
					["ELASTIC_OTEL_LOG_TARGETS"] = "file",
					["OTEL_DOTNET_AUTO_LOG_DIRECTORY"] = logDirectory,
					["OTEL_LOG_LEVEL"] = "debug",
				},
				output);

			await app.WaitForExitAsync(TimeSpan.FromMinutes(2));

			Assert.Equal(0, app.ExitCode);
			Assert.Contains("APP_COMPLETE", app.Output);

			var log = string.Join("\n", Directory.GetFiles(logDirectory, "*.log", SearchOption.AllDirectories).Select(File.ReadAllText));
			output.WriteLine(log);

			Assert.Contains("Added contrib instrumentation 'SqlClient'", log);
			Assert.DoesNotContain("EventId: 36,", log);
		}
		finally
		{
			TestPaths.TryDeleteDirectory(scratch);
		}
	}

	public enum PublishMode
	{
		Untrimmed,
		Trimmed,
		NativeAot
	}

	private async Task PublishAsync(string projectName, string targetFramework, string scratch, PublishMode mode)
	{
		var project = Path.Combine(TestPaths.SolutionRoot, "test-applications", projectName, $"{projectName}.csproj");
		var isolatedPaths =
			$"\"-p:BaseOutputPath={Path.Combine(scratch, "bin").Replace('\\', '/')}/\" " +
			$"\"-p:BaseIntermediateOutputPath={Path.Combine(scratch, "obj").Replace('\\', '/')}/\"";
		var common = $"-r {TestPaths.RuntimeIdentifier} -p:TargetFramework={targetFramework} {isolatedPaths} -p:ElasticOtelVersion={fixture.PackageVersion}";
		var publishMode = mode switch
		{
			PublishMode.NativeAot => "-p:PublishAot=true",
			PublishMode.Trimmed => "-p:PublishTrimmed=true -p:SelfContained=true",
			_ => "-p:SelfContained=false"
		};

		var restore = await ProcessRunner.RunDotnetAsync(
			$"restore \"{project}\" --configfile \"{fixture.NuGetConfigPath}\" --packages \"{fixture.PackagesPath}\" {common} {publishMode}",
			TestPaths.SolutionRoot, output).ConfigureAwait(false);
		Assert.True(restore.ExitCode == 0, restore.Output);

		var publish = await ProcessRunner.RunDotnetAsync(
			$"publish \"{project}\" --no-restore -c Release -o \"{Path.Combine(scratch, "publish")}\" {common} {publishMode}",
			TestPaths.SolutionRoot, output).ConfigureAwait(false);
		Assert.True(publish.ExitCode == 0, publish.Output);
		ProcessRunner.AssertNoTrimOrAotWarnings(publish.Output);
	}
}
