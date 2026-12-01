// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

namespace Elastic.OpenTelemetry.IntegrationTests.Helpers;

/// <summary>
/// Builds the MSBuild binary log argument for <c>dotnet</c> commands run by tests.
/// </summary>
/// <remarks>
/// Logs go under <c>.artifacts/tests/{suite}</c>, which the build's clean target empties, instead of the working
/// directory of whichever command ran (the repository root, an example folder or the test output folder).
/// </remarks>
internal static class BinaryLog
{
	private static readonly Lazy<string> SolutionRoot = new(FindSolutionRoot);

	/// <summary>
	/// A quoted <c>-bl</c> argument that writes a uniquely named log into the suite's log directory.
	/// </summary>
	internal static string Argument(string suite)
	{
		var directory = Path.Combine(SolutionRoot.Value, ".artifacts", "tests", suite);
		Directory.CreateDirectory(directory);

		// Forward slashes keep the path free of backslashes that could escape the closing quote on Windows.
		return $"\"-bl:{directory.Replace('\\', '/')}/{{}}.binlog\"";
	}

	private static string FindSolutionRoot()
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
