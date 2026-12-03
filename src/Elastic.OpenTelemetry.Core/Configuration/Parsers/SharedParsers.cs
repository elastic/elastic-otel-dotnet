// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Diagnostics;
using Elastic.OpenTelemetry.Instrumentation.Http;
using Microsoft.Extensions.Logging;
using static System.StringComparison;
using static System.StringSplitOptions;

namespace Elastic.OpenTelemetry.Configuration.Parsers;

internal static class SharedParsers
{
	internal static LogLevel? LogLevelParser(string? s) =>
		!string.IsNullOrEmpty(s) ? LogLevelHelpers.ToLogLevel(s!) : null;

	internal static LogTargets? LogTargetsParser(string? s)
	{
		if (string.IsNullOrWhiteSpace(s))
			return null;

		var logTargets = LogTargets.None;
		var found = false;

		foreach (var target in s!.Split([';', ','], RemoveEmptyEntries))
			if (IsSet(target, "stdout"))
				logTargets |= LogTargets.StdOut;
			else if (IsSet(target, "file"))
				logTargets |= LogTargets.File;
			else if (IsSet(target, "none"))
				logTargets |= LogTargets.None;
		return !found ? null : logTargets;

		bool IsSet(string k, string v)
		{
			var b = k.Trim().Equals(v, InvariantCultureIgnoreCase);
			if (b)
				found = true;
			return b;
		}
	}

	internal static string? StringParser(string? s) => !string.IsNullOrEmpty(s) ? s : null;

	/// <summary>
	/// Parses a comma-separated list of HTTP header names. A null or empty value, or one containing only the
	/// <see cref="ListValueParser"/> trim characters, is not set and returns <c>null</c>; any other value returns a
	/// normalised, owned array, which is empty for input such as <c>","</c> (an explicit empty list).
	/// </summary>
	internal static string[]? HeaderNameListParser(
		string? headerNames,
		string settingKey,
		ConfigSource source,
		ICollection<ConfigParsingDiagnostic>? diagnostics) =>
		HeaderNameNormalizer.NormalizeCommaSeparated(headerNames, settingKey, source, diagnostics);

	internal static bool? BoolParser(string? s) =>
		s switch
		{
			"1" => true,
			"0" => false,
			_ => bool.TryParse(s, out var boolValue) ? boolValue : null
		};
}
