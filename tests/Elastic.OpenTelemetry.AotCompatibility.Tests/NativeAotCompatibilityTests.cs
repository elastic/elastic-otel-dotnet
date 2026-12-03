// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Xunit;
using Xunit.Abstractions;

namespace Elastic.OpenTelemetry.AotCompatibility.Tests
{
	public class NativeAotCompatibilityTests(ITestOutputHelper output)
	{
		private readonly ITestOutputHelper _output = output;

		private static string ExampleDirectory => Path.Combine(TestPaths.SolutionRoot, "examples", "Example.AspNetCore.WebApiAot");

		[Trait("Category", "AotCompatibility")]
		[Fact]
		public async Task CanPublishAotApp_AndCapturesConfiguredHttpHeaders() =>
			await PublishAndVerifyHeaderCaptureAsync(nativeAot: true);

		[Trait("Category", "AotCompatibility")]
		[Fact]
		public async Task CanPublishTrimmedApp_AndCapturesConfiguredHttpHeaders() =>
			await PublishAndVerifyHeaderCaptureAsync(nativeAot: false);

		private async Task PublishAndVerifyHeaderCaptureAsync(bool nativeAot)
		{
			var publishDirectory = Path.Combine(Path.GetTempPath(), $"edot-aot-example-{(nativeAot ? "aot" : "trimmed")}-{Guid.NewGuid():N}");

			try
			{
				var publishArguments = nativeAot
					? $"publish -c Release -r {TestPaths.RuntimeIdentifier} -o \"{publishDirectory}\""
					// A global PublishTrimmed property would also apply to the referenced library's netstandard builds, so the
					// example switches modes through its own property.
					: $"publish -c Release -r {TestPaths.RuntimeIdentifier} -o \"{publishDirectory}\" -p:ExamplePublishTrimmedOnly=true";

				var publish = await ProcessRunner.RunDotnetAsync(publishArguments, ExampleDirectory, _output);

				Assert.Equal(0, publish.ExitCode);
				ProcessRunner.AssertNoTrimOrAotWarnings(publish.Output);

				var port = GetFreePort();
				var executable = Path.Combine(publishDirectory, "Example.AspNetCore.WebApiAot" + TestPaths.ExecutableExtension);

				await using var app = ProcessRunner.Start(executable, publishDirectory, new Dictionary<string, string>
				{
					["ASPNETCORE_URLS"] = $"http://127.0.0.1:{port}",
					["EXAMPLE_CONSOLE_EXPORTER"] = "true",
					["ELASTIC_OTEL_SKIP_OTLP_EXPORTER"] = "true",
					["ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS"] = "X-Request-Id",
					["ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_RESPONSE_HEADERS"] = "Content-Type",
				}, _output);

				using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
				await WaitUntilListeningAsync(client, app);

				using var request = new HttpRequestMessage(HttpMethod.Get, "/todos/1");
				request.Headers.TryAddWithoutValidation("X-Request-Id", "aot-capture-id");
				using var response = await client.SendAsync(request);
				response.EnsureSuccessStatusCode();

				// The readiness probe also produces a server span, so assert on the record for the captured request only.
				var stdout = await app.WaitForOutputAsync(
					o => ServerSpanRecord(o, "/todos/1")?.Contains("http.response.header.content-type", StringComparison.Ordinal) == true,
					TimeSpan.FromSeconds(30));
				var record = ServerSpanRecord(stdout, "/todos/1")!;

				AssertTag(record, "http.request.header.x-request-id", "aot-capture-id");
				AssertTag(record, "http.response.header.content-type", "application/json; charset=utf-8");
			}
			finally
			{
				TestPaths.TryDeleteDirectory(publishDirectory);
			}
		}

		/// <summary>
		/// Returns the console exporter record (from one <c>Activity.TraceId:</c> line to the next) for the server span
		/// with the given <c>url.path</c>, or <c>null</c> when it has not been written yet.
		/// </summary>
		internal static string? ServerSpanRecord(string stdout, string path) =>
			stdout.Split("Activity.TraceId:")
				.Skip(1)
				.Select(r => r.Split('\n').Select(l => l.Trim()).ToArray())
				.Where(lines => lines.Any(l => l.StartsWith("Activity.Kind:", StringComparison.Ordinal) && l.EndsWith("Server", StringComparison.Ordinal))
					&& lines.Contains($"url.path: {path}"))
				.Select(lines => string.Join("\n", lines))
				.FirstOrDefault();

		/// <summary>
		/// The SDK console exporter prints string-array tags as a JSON-style array, for example
		/// <c>    http.request.header.x-request-id: ["value"]</c>.
		/// </summary>
		internal static void AssertTag(string stdout, string key, string value)
		{
			var line = stdout.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(key + ":", StringComparison.Ordinal));
			Assert.True(line is not null, $"No '{key}' tag in output:\n{stdout}");
			Assert.Equal($"{key}: [\"{value}\"]", line);
		}

		private static int GetFreePort()
		{
			using var listener = new TcpListener(IPAddress.Loopback, 0);
			listener.Start();
			return ((IPEndPoint)listener.LocalEndpoint).Port;
		}

		private static async Task WaitUntilListeningAsync(HttpClient client, RunningProcess app)
		{
			var deadline = DateTime.UtcNow.AddSeconds(30);

			while (DateTime.UtcNow < deadline)
			{
				if (app.HasExited)
					throw new InvalidOperationException($"The application exited early.\n{app.Output}");

				try
				{
					using var response = await client.GetAsync("/todos");
					return;
				}
				catch (HttpRequestException)
				{
					await Task.Delay(200);
				}
			}

			throw new TimeoutException($"The application did not start listening.\n{app.Output}");
		}
	}

	internal static class TestPaths
	{
		/// <summary>
		/// The repository root, found by walking up from the test output to the directory containing the solution.
		/// </summary>
		internal static string SolutionRoot
		{
			get
			{
				var directory = AppContext.BaseDirectory;

				while (directory is not null)
				{
					if (File.Exists(Path.Combine(directory, "Elastic.OpenTelemetry.slnx")))
						return directory;

					directory = Directory.GetParent(directory)?.FullName;
				}

				throw new InvalidOperationException($"Could not find the solution root from '{AppContext.BaseDirectory}'.");
			}
		}

		internal static string RuntimeIdentifier => RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "win-x64" : "linux-x64";

		internal static string ExecutableExtension => RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? ".exe" : string.Empty;

		internal static void TryDeleteDirectory(string directory)
		{
			try
			{
				if (Directory.Exists(directory))
					Directory.Delete(directory, recursive: true);
			}
			catch
			{
				// Best-effort cleanup.
			}
		}
	}
}
