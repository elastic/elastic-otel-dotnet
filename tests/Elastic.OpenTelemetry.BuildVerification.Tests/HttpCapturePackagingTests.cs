// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Xml.Linq;
using Elastic.OpenTelemetry.BuildVerification.Tests.Helpers;
using Xunit.Abstractions;

namespace Elastic.OpenTelemetry.BuildVerification.Tests;

/// <summary>
/// HTTP capture reaches ASP.NET Core through unsafe accessors, with no reference. These checks verify that the
/// shipped artifacts carry no ASP.NET Core framework reference or ASP.NET assemblies, and that the modern .NET
/// assemblies reference no ASP.NET Core assembly.
/// </summary>
public class HttpCapturePackagingTests(ITestOutputHelper output)
{
	/// <summary>
	/// The packed nuspec must not declare a framework reference for any target framework, so consumers (including
	/// non-web and native AOT applications) never take a dependency on ASP.NET Core.
	/// </summary>
	[Fact]
	public async Task ElasticOpenTelemetryNuspec_HasNoFrameworkReferences()
	{
		var (nupkg, cleanup) = await GetPackedElasticOpenTelemetryAsync();

		try
		{
			using var archive = ZipFile.OpenRead(nupkg);
			var nuspecEntry = archive.Entries.Single(e => e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));

			using var stream = nuspecEntry.Open();
			var nuspec = XDocument.Load(stream);
			output.WriteLine(nuspec.ToString());

			var targetFrameworkGroups = nuspec.Descendants().Where(e => e.Name.LocalName == "group" && e.Parent?.Name.LocalName == "dependencies").ToArray();
			Assert.NotEmpty(targetFrameworkGroups);

			Assert.DoesNotContain(nuspec.Descendants(), e => e.Name.LocalName is "frameworkReferences" or "frameworkReference");
			Assert.DoesNotContain(
				nuspec.Descendants().Where(e => e.Name.LocalName == "dependency"),
				d => ((string?)d.Attribute("id"))?.StartsWith("Microsoft.AspNetCore", StringComparison.OrdinalIgnoreCase) == true);
		}
		finally
		{
			cleanup();
		}
	}

	/// <summary>
	/// The packed modern .NET assemblies reach ASP.NET Core by name only, so their metadata must reference no ASP.NET
	/// Core assembly. An accidental typed use of an ASP.NET Core API fails here.
	/// </summary>
	[Theory]
	[InlineData("net10.0")]
	[InlineData("net11.0")]
	public async Task ElasticOpenTelemetryModernAssemblies_HaveNoAspNetCoreAssemblyReferences(string targetFramework)
	{
		var (nupkg, cleanup) = await GetPackedElasticOpenTelemetryAsync();

		try
		{
			using var archive = ZipFile.OpenRead(nupkg);
			var entryName = $"lib/{targetFramework}/Elastic.OpenTelemetry.dll";
			var entry = archive.GetEntry(entryName);
			Assert.True(entry is not null, $"'{nupkg}' has no {entryName}.");

			using var assembly = new MemoryStream();
			using (var stream = entry.Open())
				await stream.CopyToAsync(assembly);
			assembly.Position = 0;

			using var peReader = new PEReader(assembly);
			var metadata = peReader.GetMetadataReader();
			var references = metadata.AssemblyReferences
				.Select(handle => metadata.GetString(metadata.GetAssemblyReference(handle).Name))
				.ToArray();
			output.WriteLine(string.Join(Environment.NewLine, references.Order()));

			Assert.Contains("Microsoft.Extensions.Primitives", references);
			Assert.DoesNotContain(references, name =>
				name.StartsWith("Microsoft.AspNetCore", StringComparison.OrdinalIgnoreCase)
				|| name.Equals("Microsoft.Extensions.Features", StringComparison.OrdinalIgnoreCase));
		}
		finally
		{
			cleanup();
		}
	}

	/// <summary>
	/// The redistributable zips add no ASP.NET Core or contrib ASP.NET instrumentation assembly beyond what the
	/// upstream OpenTelemetry .NET auto-instrumentation distribution already ships.
	/// </summary>
	[Fact]
	public void RedistributableZips_AddNoAspNetAssembliesBeyondUpstream()
	{
		var elasticDirectory = Environment.GetEnvironmentVariable("EDOT_TEST_DISTRIBUTION_DIRECTORY")
			?? Path.Combine(DotNetHelper.SolutionRoot, ".artifacts", "elastic-distribution");
		// The build caches each upstream release under its own version directory, so compare against the pinned one.
		var upstreamVersion = XDocument.Load(Path.Combine(DotNetHelper.SolutionRoot, "Directory.Packages.props"))
			.Descendants("PackageVersion")
			.Single(e => (string?)e.Attribute("Include") == "OpenTelemetry.AutoInstrumentation")
			.Attribute("Version")!.Value;
		var upstreamRoot = Path.Combine(DotNetHelper.SolutionRoot, ".artifacts", "otel-distribution", upstreamVersion);

		var elasticZips = Directory.Exists(elasticDirectory) ? Directory.GetFiles(elasticDirectory, "elastic-dotnet-instrumentation-*.zip") : [];
		Assert.True(elasticZips.Length > 0, $"No redistributable zips found in '{elasticDirectory}'. Run './build.sh redistribute' first.");

		foreach (var elasticZip in elasticZips)
		{
			var suffix = Path.GetFileName(elasticZip)["elastic-dotnet-instrumentation-".Length..];
			var upstreamZip = Directory.GetFiles(upstreamRoot, $"opentelemetry-dotnet-instrumentation-{suffix}", SearchOption.AllDirectories).SingleOrDefault();
			Assert.True(upstreamZip is not null, $"No upstream zip matching '{suffix}' under '{upstreamRoot}'.");

			var elastic = AspNetEntries(elasticZip);
			var upstream = AspNetEntries(upstreamZip);
			var added = elastic.Except(upstream, StringComparer.OrdinalIgnoreCase).ToArray();

			output.WriteLine($"{Path.GetFileName(elasticZip)}: {elastic.Count} ASP.NET entries, {added.Length} not in upstream.");
			Assert.True(added.Length == 0, $"{Path.GetFileName(elasticZip)} adds ASP.NET assemblies not shipped upstream: {string.Join(", ", added)}");
			Assert.DoesNotContain(elastic, e => Path.GetFileName(e).StartsWith("Microsoft.AspNetCore", StringComparison.OrdinalIgnoreCase));
		}

		static HashSet<string> AspNetEntries(string zipPath)
		{
			using var archive = ZipFile.OpenRead(zipPath);
			return archive.Entries
				.Select(e => e.FullName)
				.Where(name =>
				{
					var fileName = Path.GetFileName(name);
					return fileName.StartsWith("Microsoft.AspNetCore", StringComparison.OrdinalIgnoreCase)
						|| fileName.StartsWith("OpenTelemetry.Instrumentation.AspNet", StringComparison.OrdinalIgnoreCase);
				})
				.ToHashSet(StringComparer.OrdinalIgnoreCase);
		}
	}

	/// <summary>
	/// Uses a package already packed into <c>.artifacts/package</c> when one exists; otherwise packs the main
	/// project into a temporary directory (the build-verification job builds the redistributables, not packages).
	/// </summary>
	private async Task<(string Nupkg, Action Cleanup)> GetPackedElasticOpenTelemetryAsync()
	{
		if (Environment.GetEnvironmentVariable("EDOT_TEST_PACKAGE_DIRECTORY") is { Length: > 0 } artifactDirectory)
		{
			var package = Directory.GetFiles(artifactDirectory, "Elastic.OpenTelemetry.*.nupkg")
				.Where(f => char.IsDigit(Path.GetFileName(f)["Elastic.OpenTelemetry.".Length]))
				.Single();
			output.WriteLine($"Using release artifact '{package}'.");
			return (package, () => { }
			);
		}

		static string? FindPackage(string directory) =>
			Directory.Exists(directory)
				? Directory.GetFiles(directory, "Elastic.OpenTelemetry.*.nupkg", SearchOption.AllDirectories)
					.Where(f => !f.EndsWith(".snupkg", StringComparison.OrdinalIgnoreCase)
						&& char.IsDigit(Path.GetFileName(f)["Elastic.OpenTelemetry.".Length]))
					.OrderByDescending(File.GetLastWriteTimeUtc)
					.FirstOrDefault()
				: null;

		var existing = FindPackage(Path.Combine(DotNetHelper.SolutionRoot, ".artifacts", "package"));
		if (existing is not null)
		{
			output.WriteLine($"Using packed package '{existing}'.");
			return (existing, () => { }
			);
		}

		var packDirectory = Path.Combine(Path.GetTempPath(), $"edot-bv-nuspec-{Guid.NewGuid():N}");
		var result = await DotNetHelper.PackAsync(Path.Combine("src", "Elastic.OpenTelemetry", "Elastic.OpenTelemetry.csproj"), packDirectory);
		Assert.True(result.ExitCode == 0, $"dotnet pack failed:\n{result.Error}\n{result.Output}");

		var packed = FindPackage(packDirectory);
		Assert.NotNull(packed);
		output.WriteLine($"Packed '{packed}'.");

		return (packed, () =>
		{
			try
			{ Directory.Delete(packDirectory, recursive: true); }
			catch { /* best effort */ }
		}
		);
	}
}
