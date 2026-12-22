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
		public async Task CanPublishAotApp_AndCapturesConfiguredHttpHeadersAndRequestBody() =>
			await PublishAndVerifyHttpCaptureAsync(nativeAot: true);

		[Trait("Category", "AotCompatibility")]
		[Fact]
		public async Task CanPublishTrimmedApp_AndCapturesConfiguredHttpHeadersAndRequestBody() =>
			await PublishAndVerifyHttpCaptureAsync(nativeAot: false);

		private async Task PublishAndVerifyHttpCaptureAsync(bool nativeAot)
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

				var executable = Path.Combine(publishDirectory, "Example.AspNetCore.WebApiAot" + TestPaths.ExecutableExtension);

				await RunAndVerifyHttpCaptureAsync(executable, publishDirectory, replaceActivity: false);
				await RunAndVerifyHttpCaptureAsync(executable, publishDirectory, replaceActivity: true);
			}
			finally
			{
				TestPaths.TryDeleteDirectory(publishDirectory);
			}
		}

		// With replaceActivity, each request carries a W3C parent and the contrib ASP.NET Core instrumentation replaces the
		// hosting span with a new root. The example builds its tracer provider while the host starts, so the hosting observer
		// runs after contrib's, and only the enrichers EDOT chains onto the contrib options can capture the response headers
		// and the body onto the new root.
		private async Task RunAndVerifyHttpCaptureAsync(string executable, string publishDirectory, bool replaceActivity)
		{
			const string traceId = "0af7651916cd43dd8448eb211c80319c";
			const string spanId = "b7ad6b7169203331";

			var port = GetFreePort();

			await using var app = ProcessRunner.Start(executable, publishDirectory, new Dictionary<string, string>
			{
				["ASPNETCORE_URLS"] = $"http://127.0.0.1:{port}",
				["EXAMPLE_CONSOLE_EXPORTER"] = "true",
				["ELASTIC_OTEL_SKIP_OTLP_EXPORTER"] = "true",
				["ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_REQUEST_HEADERS"] = "X-Request-Id",
				["ELASTIC_OTEL_INSTRUMENTATION_HTTP_SERVER_CAPTURE_RESPONSE_HEADERS"] = "Content-Type",
				["ELASTIC_OTEL_CAPTURE_BODY_ENABLED"] = "true",
				["OTEL_DOTNET_EXPERIMENTAL_ASPNETCORE_ENABLE_NEW_ROOT_SPAN"] = replaceActivity ? "true" : "false",
			}, _output);

			using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
			await WaitUntilListeningAsync(client, app);

			void AddParent(HttpRequestMessage message)
			{
				if (replaceActivity)
					message.Headers.TryAddWithoutValidation("traceparent", $"00-{traceId}-{spanId}-01");
			}

			// With a new root the request's parent is exported as a link; without one the span is the parent's child.
			void AssertSpanShape(string record)
			{
				if (replaceActivity)
				{
					Assert.Contains($"{traceId} {spanId}", record);

					// A record starts with its trace ID.
					Assert.NotEqual(traceId, record.Split('\n')[0]);
				}
			}

			using var request = new HttpRequestMessage(HttpMethod.Get, "/todos/1");
			request.Headers.TryAddWithoutValidation("X-Request-Id", "aot-capture-id");
			AddParent(request);
			using var response = await client.SendAsync(request);
			response.EnsureSuccessStatusCode();

			// The readiness probe also produces a server span, so assert on the record for the captured request only.
			var stdout = await app.WaitForOutputAsync(
				o => ServerSpanRecord(o, "/todos/1")?.Contains("http.response.header.content-type", StringComparison.Ordinal) == true,
				TimeSpan.FromSeconds(30));
			var record = ServerSpanRecord(stdout, "/todos/1")!;

			AssertTag(record, "http.request.header.x-request-id", "aot-capture-id");
			AssertTag(record, "http.response.header.content-type", "application/json; charset=utf-8");
			AssertSpanShape(record);

			// Request body capture binds to ASP.NET Core by name too; the body is read by source-generated JSON binding.
			const string body = "{\"id\":6,\"title\":\"Capture the body\"}";
			using var post = new HttpRequestMessage(HttpMethod.Post, "/todos/") { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
			AddParent(post);
			using var created = await client.SendAsync(post);
			Assert.Equal(HttpStatusCode.Created, created.StatusCode);

			var bodyStdout = await app.WaitForOutputAsync(
				o => ServerSpanRecord(o, "/todos/", "POST")?.Contains("http.request.body.content", StringComparison.Ordinal) == true,
				TimeSpan.FromSeconds(30));
			var bodyRecord = ServerSpanRecord(bodyStdout, "/todos/", "POST")!;

			var bodyLine = bodyRecord.Split('\n').FirstOrDefault(l => l.StartsWith("http.request.body.content:", StringComparison.Ordinal));
			Assert.Equal($"http.request.body.content: {body}", bodyLine);
			AssertSpanShape(bodyRecord);
		}

		/// <summary>
		/// Returns the console exporter record (from one <c>Activity.TraceId:</c> line to the next) for the server span
		/// with the given <c>url.path</c>, or <c>null</c> when it has not been written yet.
		/// </summary>
		internal static string? ServerSpanRecord(string stdout, string path, string? method = null) =>
			stdout.Split("Activity.TraceId:")
				.Skip(1)
				.Select(r => r.Split('\n').Select(l => l.Trim()).ToArray())
				.Where(lines => lines.Any(l => l.StartsWith("Activity.Kind:", StringComparison.Ordinal) && l.EndsWith("Server", StringComparison.Ordinal))
					&& lines.Contains($"url.path: {path}")
					&& (method is null || lines.Contains($"http.request.method: {method}")))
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
