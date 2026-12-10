// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace Elastic.OpenTelemetry.Diagnostics;

/// <summary>
/// Detects modern .NET runtimes that are past end of life. Detection uses the runtime that is
/// executing, not the target framework this assembly was built for.
/// </summary>
internal static class EndOfLifeRuntime
{
	/// <summary>Lowest major version of modern .NET that EDOT .NET supports.</summary>
	internal const int MinimumSupportedDotNetMajor = 10;

	/// <summary>
	/// Registry <c>Release</c> value for .NET Framework 4.6.2. The 4.6.1 values are 394254 and 394271.
	/// </summary>
	private const int MinimumNetFrameworkRelease = 394802;

	/// <summary>
	/// First mscorlib build that ships with .NET Framework 4.6.2. Best-effort fallback only: 4.6.1 builds are
	/// 4.6.1080 to 4.6.1087 and 4.6.2 builds start at 4.6.1586.
	/// </summary>
	private const int MinimumNetFrameworkMscorlibBuild = 1586;

	private const string NetFrameworkPrefix = ".NET Framework";
	private const string NetCorePrefix = ".NET Core";
	private const string NetPrefix = ".NET ";

	/// <summary>
	/// Logs a warning when the current runtime is past end of life. This is deliberately separate from the
	/// preamble so that the warning is still emitted when the log level hides informational messages.
	/// </summary>
	internal static void LogWarningIfEndOfLife(ILogger logger)
	{
		try
		{
			var description = RuntimeInformation.FrameworkDescription;
			var reason = GetEndOfLifeReason(description, GetNetFrameworkRelease(), GetMscorlibVersion(), out var approximate);

			if (reason is null)
				return;

			if (approximate)
				logger.LogEndOfLifeRuntimeApproximate(description);
			else
				logger.LogEndOfLifeRuntime(description, reason, MinimumSupportedDotNetMajor);
		}
		catch
		{
			// Never let a diagnostic check affect application start-up.
		}
	}

	/// <summary>
	/// Returns a short reason when the runtime is end of life, or <c>null</c> when it is supported or unknown.
	/// </summary>
	/// <param name="frameworkDescription">Value of <see cref="RuntimeInformation.FrameworkDescription" />.</param>
	/// <param name="netFrameworkRelease">Registry <c>Release</c> value, used only for .NET Framework 4.6.x and earlier.</param>
	/// <param name="mscorlibVersion">mscorlib file version, a fallback when the registry value is unavailable.</param>
	/// <param name="approximate"><c>true</c> when the result came from the mscorlib fallback.</param>
	internal static string? GetEndOfLifeReason(string? frameworkDescription, int? netFrameworkRelease, string? mscorlibVersion,
		out bool approximate)
	{
		approximate = false;

		if (string.IsNullOrWhiteSpace(frameworkDescription))
			return null;

		if (frameworkDescription!.StartsWith(NetFrameworkPrefix, StringComparison.OrdinalIgnoreCase))
		{
			return GetNetFrameworkReason(frameworkDescription.Substring(NetFrameworkPrefix.Length), netFrameworkRelease,
				mscorlibVersion, out approximate);
		}

		// Check ".NET Core" first as ".NET " is a prefix of it.
		if (frameworkDescription.StartsWith(NetCorePrefix, StringComparison.OrdinalIgnoreCase))
			return "an older .NET Core version";

		if (frameworkDescription.StartsWith(NetPrefix, StringComparison.OrdinalIgnoreCase)
			&& TryParseMajor(frameworkDescription.Substring(NetPrefix.Length), out var major))
		{
			return major < MinimumSupportedDotNetMajor ? $".NET {major}" : null;
		}

		return null;
	}

	private static string? GetNetFrameworkReason(string versionText, int? release, string? mscorlibVersion, out bool approximate)
	{
		approximate = false;

		if (!Version.TryParse(versionText.Trim(), out var version))
			return null;

		// 4.7.1 and later report the product version, such as 4.8.9300.0.
		if (version.Major == 4 && version.Minor >= 7)
			return null;

		// Earlier releases report the CLR version (4.0.30319.x) for all of 4.0 to 4.7, so use the registry value.
		if (release.HasValue)
			return release.Value < MinimumNetFrameworkRelease ? ".NET Framework before 4.6.2" : null;

		if (!Version.TryParse(mscorlibVersion, out var mscorlib) || mscorlib.Major != 4)
			return null;

		if (mscorlib.Minor < 6 || (mscorlib.Minor == 6 && mscorlib.Build < MinimumNetFrameworkMscorlibBuild))
		{
			approximate = true;
			return ".NET Framework before 4.6.2";
		}

		return null;
	}

	// The registry is read by reflection because the netstandard builds have no reference to it. Modern .NET
	// builds are never loaded on .NET Framework, so they skip the probes (and the trim analyzer warnings).
	private static int? GetNetFrameworkRelease()
	{
#if NET
		return null;
#else
		if (!RuntimeInformation.FrameworkDescription.StartsWith(NetFrameworkPrefix, StringComparison.OrdinalIgnoreCase))
			return null;

		try
		{
			var registryType = Type.GetType("Microsoft.Win32.Registry, mscorlib");
			var localMachine = registryType?.GetField("LocalMachine")?.GetValue(null);

			var key = localMachine?.GetType().GetMethod("OpenSubKey", [typeof(string)])
				?.Invoke(localMachine, [@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full"]);

			if (key is null)
				return null;

			try
			{
				return key.GetType().GetMethod("GetValue", [typeof(string)])?.Invoke(key, ["Release"]) as int?;
			}
			finally
			{
				(key as IDisposable)?.Dispose();
			}
		}
		catch
		{
			return null;
		}
#endif
	}

	private static string? GetMscorlibVersion()
	{
		if (!RuntimeInformation.FrameworkDescription.StartsWith(NetFrameworkPrefix, StringComparison.OrdinalIgnoreCase))
			return null;

		try
		{
			return typeof(object).Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
		}
		catch
		{
			return null;
		}
	}

	private static bool TryParseMajor(string text, out int major)
	{
		// Text looks like "8.0.11" or "10.0.0-preview.1.25080.5".
		var end = 0;
		while (end < text.Length && char.IsDigit(text[end]))
			end++;

		return int.TryParse(text.Substring(0, end), out major);
	}
}
