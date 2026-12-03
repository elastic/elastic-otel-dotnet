// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Diagnostics;
using System.Text;
using Elastic.OpenTelemetry.IntegrationTests.Helpers;
using Xunit;
using Xunit.Abstractions;

namespace Elastic.OpenTelemetry.AotCompatibility.Tests;

internal static class ProcessRunner
{
	internal sealed record Result(int ExitCode, string Output);

	internal static async Task<Result> RunDotnetAsync(string arguments, string workingDirectory, ITestOutputHelper output)
	{
		arguments += " " + BinaryLog.Argument("aot-compatibility");
		// Build servers and reused MSBuild nodes inherit the output pipes and keep them open after dotnet exits.
		var environment = new Dictionary<string, string>
		{
			["MSBUILDDISABLENODEREUSE"] = "1",
			["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0",
			["UseSharedCompilation"] = "false",
		};

		await using var process = Start("dotnet", workingDirectory, environment, output, arguments);
		await process.WaitForExitAsync(TimeSpan.FromMinutes(15));
		return new Result(process.ExitCode, process.Output);
	}

	internal static RunningProcess Start(
		string fileName,
		string workingDirectory,
		Dictionary<string, string> environment,
		ITestOutputHelper output,
		string arguments = "")
	{
		var startInfo = new ProcessStartInfo
		{
			FileName = fileName,
			Arguments = arguments,
			WorkingDirectory = workingDirectory,
			RedirectStandardError = true,
			RedirectStandardOutput = true,
			UseShellExecute = false,
			CreateNoWindow = true
		};

		foreach (var (key, value) in environment)
			startInfo.Environment[key] = value;

		return new RunningProcess(startInfo, output);
	}

	/// <summary>
	/// Fails when publish output contains a trim (IL2xxx) or AOT (IL3xxx) analysis warning.
	/// </summary>
	internal static void AssertNoTrimOrAotWarnings(string publishOutput)
	{
		var warnings = publishOutput
			.Split('\n')
			.Where(l => l.Contains("warning IL2", StringComparison.Ordinal) || l.Contains("warning IL3", StringComparison.Ordinal))
			.Distinct()
			.ToArray();

		Assert.True(warnings.Length == 0, $"Publish produced trim or AOT warnings:\n{string.Join("\n", warnings)}");
	}
}

internal sealed class RunningProcess : IAsyncDisposable
{
	private readonly Process _process;
	private readonly ITestOutputHelper _output;
	private readonly StringBuilder _buffer = new();
	private readonly object _lock = new();

	internal RunningProcess(ProcessStartInfo startInfo, ITestOutputHelper output)
	{
		_output = output;
		_process = new Process { StartInfo = startInfo };
		_process.OutputDataReceived += (_, e) => Append(e.Data);
		_process.ErrorDataReceived += (_, e) => Append(e.Data is null ? null : "[stderr] " + e.Data);
		_process.Start();
		_process.BeginOutputReadLine();
		_process.BeginErrorReadLine();
	}

	internal string Output
	{
		get
		{
			lock (_lock)
				return _buffer.ToString();
		}
	}

	internal bool HasExited => _process.HasExited;

	internal int ExitCode => _process.ExitCode;

	internal async Task WaitForExitAsync(TimeSpan timeout)
	{
		// Wait on the process itself rather than for end-of-output, which a surviving child process can hold open.
		var exited = await Task.Run(() => _process.WaitForExit((int)timeout.TotalMilliseconds));
		if (!exited)
			throw new TimeoutException($"Process did not exit within {timeout}.{Environment.NewLine}{Output}");

		// Drain both redirected streams to EOF, with a bound for inherited pipes.
		using var drainTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		await _process.WaitForExitAsync(drainTimeout.Token).ConfigureAwait(false);
	}

	internal async Task<string> WaitForOutputAsync(Func<string, bool> condition, TimeSpan timeout)
	{
		var deadline = DateTime.UtcNow + timeout;

		while (DateTime.UtcNow < deadline)
		{
			var current = Output;
			if (condition(current))
				return current;

			if (_process.HasExited)
				break;

			await Task.Delay(100);
		}

		throw new TimeoutException($"Expected output was not produced.\n{Output}");
	}

	private void Append(string? line)
	{
		if (line is null)
			return;

		lock (_lock)
			_buffer.AppendLine(line);

		try
		{
			_output.WriteLine(line);
		}
		catch
		{
			// The test may have completed.
		}
	}

	public ValueTask DisposeAsync()
	{
		try
		{
			if (!_process.HasExited)
				_process.Kill(entireProcessTree: true);
		}
		catch
		{
			// Best effort.
		}

		_process.Dispose();
		return ValueTask.CompletedTask;
	}
}
