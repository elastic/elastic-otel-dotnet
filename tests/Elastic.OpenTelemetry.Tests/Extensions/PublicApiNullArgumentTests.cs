// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Diagnostics;

namespace Elastic.OpenTelemetry.Tests.Extensions;

/// <summary>
/// Pins the null-argument contract of every entry overload: an <see cref="ArgumentNullException"/> whose
/// <see cref="ArgumentException.ParamName"/> is the first null parameter, with arguments checked in declaration order.
/// </summary>
public class PublicApiNullArgumentTests
{
	[Fact]
	public void EntryOverloads_AreAllDiscovered()
	{
		var overloads = PublicApiOverloads.Default.Values;

		Assert.Equal(PublicApiOverloads.ExpectedPublicOverloads, overloads.Count(m => m.IsPublic));
		Assert.Equal(PublicApiOverloads.ExpectedInternalOverloads, overloads.Count(m => !m.IsPublic));
	}

	[Theory]
	[MemberData(nameof(PublicApiOverloads.NullArgumentCases), MemberType = typeof(PublicApiOverloads))]
	public void NullArgument_ThrowsArgumentNullException_NamingTheFirstNullParameter(
		string extensionClass, string method, string parameters, int nullIndex, bool trailingNulls)
	{
		var overload = PublicApiOverloads.Default.Find(extensionClass, method, parameters);
		var arguments = PublicApiOverloads.CreateArgumentsWithNulls(overload, nullIndex, trailingNulls);

		var exception = PublicApiOverloads.Invoke(overload, arguments);

		var argumentNullException = Assert.IsType<ArgumentNullException>(exception);
		Assert.Equal(overload.GetParameters()[nullIndex].Name, argumentNullException.ParamName);
	}

	[Fact]
	public async Task NullArguments_WithBootstrapLoggingEnabled_PreserveArgumentNullException()
	{
		const string childDirectoryVariable = "EDOT_TEST_BOOTSTRAP_NULL_ARGUMENTS_DIRECTORY";
		const string completedFileName = "completed";

		// BootstrapLogger reads its environment once, so run this contract in a fresh test host.
		if (Environment.GetEnvironmentVariable(childDirectoryVariable) is { } childDirectory)
		{
			Assert.True(BootstrapLogger.IsEnabled);

			// xUnit v2 still exposes TheoryData rows as object[] when enumerated outside a theory.
			Assert.All(PublicApiOverloads.NullArgumentCases(), row =>
				NullArgument_ThrowsArgumentNullException_NamingTheFirstNullParameter(
					(string)row[0], (string)row[1], (string)row[2], (int)row[3], (bool)row[4]));

			File.WriteAllText(Path.Combine(childDirectory, completedFileName), string.Empty);
	
			return;
		}

		var directory = Directory.CreateTempSubdirectory("edot-bootstrap-null-");
		var startInfo = new ProcessStartInfo("dotnet")
		{
			UseShellExecute = false,
			RedirectStandardOutput = true,
			RedirectStandardError = true
		};

		startInfo.ArgumentList.Add("vstest");
		startInfo.ArgumentList.Add(typeof(PublicApiNullArgumentTests).Assembly.Location);
		startInfo.ArgumentList.Add($"--TestCaseFilter:FullyQualifiedName={typeof(PublicApiNullArgumentTests).FullName}.{nameof(NullArguments_WithBootstrapLoggingEnabled_PreserveArgumentNullException)}");
		startInfo.Environment[childDirectoryVariable] = directory.FullName;
		startInfo.Environment["ELASTIC_OTEL_EXPERIMENTAL_ENABLE_BOOTSTRAP_LOGGING"] = "true";
		startInfo.Environment["OTEL_LOG_LEVEL"] = "debug";
		startInfo.Environment["OTEL_DOTNET_AUTO_LOG_DIRECTORY"] = directory.FullName;

		try
		{
			using var process = Process.Start(startInfo)!;
			var output = process.StandardOutput.ReadToEndAsync();
			var error = process.StandardError.ReadToEndAsync();

			try
			{
				await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(1));
			}
			finally
			{
				if (!process.HasExited)
				{
					process.Kill(entireProcessTree: true);
					await process.WaitForExitAsync();
				}
			}

			var standardOutput = await output;
			var standardError = await error;
			Assert.True(process.ExitCode == 0, $"Isolated bootstrap regression failed:{Environment.NewLine}{standardOutput}{Environment.NewLine}{standardError}");
			Assert.True(File.Exists(Path.Combine(directory.FullName, completedFileName)), "The isolated bootstrap regression was not executed.");
		}
		finally
		{
			directory.Delete(recursive: true);
		}
	}
}
