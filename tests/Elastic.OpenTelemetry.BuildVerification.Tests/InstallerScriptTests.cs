// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Elastic.OpenTelemetry.BuildVerification.Tests.Helpers;
using Xunit.Abstractions;

namespace Elastic.OpenTelemetry.BuildVerification.Tests;

/// <summary>
/// Packaging rewrites the upstream installer scripts for EDOT. These checks verify that the scripts install this
/// release, from this repository, using files this release publishes. Each script downloads its default release from
/// <c>releases/download/{version}/</c>, so the default must be the tag of the EDOT release the script ships in. EDOT
/// tags carry no 'v' prefix, unlike upstream's, and the script's own version check must accept that format.
/// </summary>
public class InstallerScriptTests(ITestOutputHelper output)
{
	private const string PowerShellModule = "Elastic.OpenTelemetry.DotNet.psm1";
	private const string BashInstaller = "elastic-dotnet-auto-install.sh";
	private const string PluginAssembly = "Elastic.OpenTelemetry.AutoInstrumentation.dll";

	[Theory]
	[InlineData(PowerShellModule, @"\$version = ""(?<value>[^""]*)""", @"\$semanticVersionPattern = '(?<value>[^']*)'")]
	[InlineData(BashInstaller, @"VERSION=""(?<value>[^""]*)""", @"grep -Eq '(?<value>[^']*)'")]
	public void InstallerScript_DefaultsToReleaseTagOfItsDistribution(string script, string defaultVersionExpression, string versionCheckExpression)
	{
		var distributionDirectory = DistributionDirectory();
		var contents = ReadScript(distributionDirectory, script);
		var defaultVersion = SingleValue(contents, defaultVersionExpression);
		var versionCheck = SingleValue(contents, versionCheckExpression);
		var releaseTag = VersionOfNetAssembly(distributionDirectory, PluginAssembly);

		output.WriteLine($"{script}: default version '{defaultVersion}', release tag '{releaseTag}', version check '{versionCheck}'.");

		Assert.Equal(releaseTag, defaultVersion);
		Assert.Matches(versionCheck, releaseTag);
	}

	/// <summary>
	/// <c>Update-OpenTelemetryCore</c> compares the newest release tag with the installed version, which the module
	/// reads from an assembly in the install's <c>net</c> folder. That assembly must carry the EDOT release version.
	/// Upstream's <c>OpenTelemetry.AutoInstrumentation.dll</c> carries upstream's version, which the module must not use.
	/// </summary>
	[Fact]
	public void PowerShellModule_ReportsInstalledVersionAsReleaseTag()
	{
		var distributionDirectory = DistributionDirectory();
		var contents = ReadScript(distributionDirectory, PowerShellModule);
		var installVersionAssembly = SingleValue(contents, @"Get-AssemblyDllFileVersion '(?<value>[^']*)'");
		var installedVersion = VersionOfNetAssembly(distributionDirectory, installVersionAssembly);
		var releaseTag = VersionOfNetAssembly(distributionDirectory, PluginAssembly);

		output.WriteLine($"Installed version read from '{installVersionAssembly}': '{installedVersion}', release tag '{releaseTag}'.");

		Assert.Equal(releaseTag, installedVersion);
	}

	/// <summary>
	/// Packaging only rewrites the upstream references it knows about. A reference upstream adds in a new form would
	/// survive and send users to upstream's releases.
	/// </summary>
	[Theory]
	[InlineData(PowerShellModule)]
	[InlineData(BashInstaller)]
	public void InstallerScript_HasNoUpstreamReferences(string script)
	{
		var contents = ReadScript(DistributionDirectory(), script);

		Assert.DoesNotContain("open-telemetry/", contents, StringComparison.OrdinalIgnoreCase);
		Assert.DoesNotContain("opentelemetry-dotnet-instrumentation", contents, StringComparison.OrdinalIgnoreCase);
		Assert.DoesNotContain("OpenTelemetry.DotNet.Auto", contents, StringComparison.OrdinalIgnoreCase);
	}

	/// <summary>
	/// Release verification checks downloads against this repository's release workflow, so the workflow the scripts
	/// name must exist here.
	/// </summary>
	[Theory]
	[InlineData(PowerShellModule, @"\$ReleaseRepository = ""(?<value>[^""]*)""", @"\$ReleaseWorkflow = ""\$ReleaseRepository/(?<value>[^""]*)""")]
	[InlineData(BashInstaller, @"RELEASE_REPOSITORY=""(?<value>[^""]*)""", @"RELEASE_WORKFLOW=""\$RELEASE_REPOSITORY/(?<value>[^""]*)""")]
	public void InstallerScript_VerifiesAgainstThisRepositorysReleaseWorkflow(string script, string repositoryExpression, string workflowExpression)
	{
		var contents = ReadScript(DistributionDirectory(), script);
		var repository = SingleValue(contents, repositoryExpression);
		var workflow = SingleValue(contents, workflowExpression);

		Assert.Equal("elastic/elastic-otel-dotnet", repository);
		Assert.True(File.Exists(Path.Combine(DotNetHelper.SolutionRoot, workflow)), $"{script} verifies against '{workflow}', which does not exist.");
	}

	/// <summary>
	/// The Bash installer downloads <c>elastic-dotnet-instrumentation-{os}.zip</c>, adding <c>-{architecture}</c> on
	/// Linux, for each operating system and architecture it accepts. Every one of those archives must be published.
	/// </summary>
	[Fact]
	public void BashInstaller_RequestsOnlyPublishedArchives()
	{
		var distributionDirectory = DistributionDirectory();
		var contents = ReadScript(distributionDirectory, BashInstaller);

		Assert.Contains("ARCHIVE=\"elastic-dotnet-instrumentation-$OS_TYPE.zip\"", contents);
		Assert.Contains("ARCHIVE=\"elastic-dotnet-instrumentation-$OS_TYPE-$ARCHITECTURE.zip\"", contents);

		var operatingSystems = AcceptedValues(contents, "OS_TYPE");
		var architectures = AcceptedValues(contents, "ARCHITECTURE");
		var archives = operatingSystems.SelectMany(os => os.Contains("linux")
			? architectures.Select(architecture => $"elastic-dotnet-instrumentation-{os}-{architecture}.zip")
			: new[] { $"elastic-dotnet-instrumentation-{os}.zip" });

		var missing = archives.Where(archive => !File.Exists(Path.Combine(distributionDirectory, archive))).ToArray();

		output.WriteLine($"Operating systems: {string.Join(", ", operatingSystems)}; architectures: {string.Join(", ", architectures)}.");

		Assert.True(missing.Length == 0, $"{BashInstaller} can request archives that are not published: {string.Join(", ", missing)}");
	}

	/// <summary>
	/// The PowerShell module downloads the Windows archive to install and itself to update. Both must be published.
	/// </summary>
	[Theory]
	[InlineData(@"\$archive = ""(?<value>[^""]*)""")]
	[InlineData(@"\$module = ""(?<value>[^""]*)""")]
	public void PowerShellModule_RequestsOnlyPublishedFiles(string fileExpression)
	{
		var distributionDirectory = DistributionDirectory();
		var file = SingleValue(ReadScript(distributionDirectory, PowerShellModule), fileExpression);

		Assert.True(File.Exists(Path.Combine(distributionDirectory, file)), $"{PowerShellModule} downloads '{file}', which is not published.");
	}

	/// <summary>
	/// The PowerShell module sets the environment for IIS and Windows services, which must load the EDOT plugin.
	/// </summary>
	[Fact]
	public void PowerShellModule_RegistersPlugin()
	{
		var contents = ReadScript(DistributionDirectory(), PowerShellModule);

		var plugins = SingleValue(contents, @"""OTEL_DOTNET_AUTO_PLUGINS""\s*=\s*""(?<value>[^""]*)""");

		Assert.Equal("Elastic.OpenTelemetry.AutoInstrumentationPlugin, Elastic.OpenTelemetry.AutoInstrumentation", plugins);
	}

	/// <summary>
	/// The EDOT installers are upstream's scripts with text rewritten, so an upstream change to a script can change how
	/// they behave in ways the checks above do not see. Upstream 1.17.0, for example, began requiring the GitHub CLI and
	/// a v-prefixed version. Each upstream script is recorded as reviewed; an upstream change fails here until someone
	/// reviews it. The hash ignores the upstream version embedded in each script, so a version bump alone does not fail.
	/// </summary>
	[Theory]
	[InlineData("otel-dotnet-auto-install.sh", "d5f6487b8b220fba0b864db0d06c7d5bcd06f3703d7d247eefae2ddaa2ab1c8d")]
	[InlineData("OpenTelemetry.DotNet.Auto.psm1", "727513b22f7d9b153239678f773761c1d485dd33fea46d7ad862c99680c2b165")]
	public void UpstreamInstallerScript_IsUnchangedSinceLastReview(string script, string reviewedHash)
	{
		const string lastReviewedVersion = "1.20.0";
		var upstreamVersion = XDocument.Load(Path.Combine(DotNetHelper.SolutionRoot, "Directory.Packages.props"))
			.Descendants("PackageVersion")
			.Single(e => (string?)e.Attribute("Include") == "OpenTelemetry.AutoInstrumentation")
			.Attribute("Version")!.Value;
		var path = Path.Combine(DotNetHelper.SolutionRoot, ".artifacts", "otel-distribution", upstreamVersion, script);
		Assert.True(File.Exists(path), $"'{path}' was not found. Run './build.sh redistribute' first.");

		var contents = File.ReadAllText(path).ReplaceLineEndings("\n").Replace($"v{upstreamVersion}", "v{version}");
		var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(contents)));

		Assert.True(hash == reviewedHash,
			$"Upstream's {script} changed between {lastReviewedVersion}, when it was last reviewed, and {upstreamVersion}. " +
			$"Review the upstream change (https://github.com/open-telemetry/opentelemetry-dotnet-instrumentation/compare/v{lastReviewedVersion}...v{upstreamVersion}) " +
			"for anything that changes how the EDOT installers behave: version or tag handling, new requirements or defaults, " +
			"and download names or URLs. Update Packaging.fs and these tests as needed, then record " +
			$"'{hash}' as the reviewed hash and {upstreamVersion} as the last reviewed version.");
	}

	private static string DistributionDirectory() =>
		Environment.GetEnvironmentVariable("EDOT_TEST_DISTRIBUTION_DIRECTORY")
			?? Path.Combine(DotNetHelper.SolutionRoot, ".artifacts", "elastic-distribution");

	private static string ReadScript(string distributionDirectory, string script)
	{
		var path = Path.Combine(distributionDirectory, script);
		Assert.True(File.Exists(path), $"'{path}' was not found. Run './build.sh redistribute' first.");
		return File.ReadAllText(path);
	}

	private static string SingleValue(string contents, string expression) =>
		Assert.Single(Regex.Matches(contents, expression)).Groups["value"].Value;

	/// <summary>
	/// The values a Bash <c>case "$VARIABLE" in</c> block accepts, from its first pattern, for example
	/// <c>"x64"|"arm64")</c>.
	/// </summary>
	private static string[] AcceptedValues(string contents, string variable) =>
		[.. SingleValue(contents, $@"case ""\${variable}"" in\s+(?<value>[^)\r\n]+)\)")
			.Split('|')
			.Select(value => value.Trim().Trim('"'))];

	/// <summary>
	/// The product version, without build metadata, of an assembly in the <c>net</c> folder of the Windows
	/// distribution. For the EDOT plugin this is the tag of the release the distribution belongs to.
	/// </summary>
	private static string VersionOfNetAssembly(string distributionDirectory, string assembly)
	{
		var zip = Path.Combine(distributionDirectory, "elastic-dotnet-instrumentation-windows.zip");
		Assert.True(File.Exists(zip), $"'{zip}' was not found. Run './build.sh redistribute' first.");

		var extracted = Path.Combine(Path.GetTempPath(), $"edot-installer-{Guid.NewGuid():N}-{assembly}");

		try
		{
			using (var archive = ZipFile.OpenRead(zip))
			{
				var entry = archive.GetEntry($"net/{assembly}");
				Assert.True(entry is not null, $"'{zip}' has no net/{assembly}.");
				entry.ExtractToFile(extracted);
			}

			var productVersion = FileVersionInfo.GetVersionInfo(extracted).ProductVersion;
			Assert.False(string.IsNullOrEmpty(productVersion), $"net/{assembly} in '{zip}' has no product version.");

			return productVersion.Split('+')[0];
		}
		finally
		{
			File.Delete(extracted);
		}
	}
}
