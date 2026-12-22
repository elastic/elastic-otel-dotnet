// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Configuration;

namespace Elastic.OpenTelemetry.Instrumentation.Http;

/// <summary>
/// Normalises configured media type patterns. Every configuration source uses this, so the same input produces the
/// same list and the same diagnostics regardless of where it came from.
/// </summary>
internal static class MediaTypePatternNormalizer
{
	private const string MultipartPrefix = "multipart/";

	private static readonly char[] Wildcards = ['*', '?'];

	/// <summary>
	/// Lower-cases the ASCII letters of each pattern and removes duplicates, keeping the first-seen order. Patterns that
	/// can never match a captured media type are removed and reported; removing them does not change what is captured.
	/// </summary>
	/// <param name="entries">Parsed entries: trimmed and non-empty.</param>
	/// <param name="settingKey">The setting key named in diagnostics.</param>
	/// <param name="source">The source named in diagnostics.</param>
	/// <param name="diagnostics">Receives one diagnostic per removed pattern; may be <c>null</c>.</param>
	/// <returns>A new array owned by the caller; empty when no pattern remains.</returns>
	internal static string[] Normalize(
		string[] entries,
		string settingKey,
		ConfigSource source,
		ICollection<ConfigParsingDiagnostic>? diagnostics)
	{
		List<string>? patterns = null;
		HashSet<string>? seen = null;

		foreach (var entry in entries)
		{
			if (FindProblem(entry) is { } problem)
			{
				diagnostics?.Add(new(problem, settingKey, source, entry));
				continue;
			}

			var pattern = ToLowerAscii(entry);

			seen ??= [with(StringComparer.Ordinal)];
			if (seen.Add(pattern))
				(patterns ??= []).Add(pattern);
		}

		return patterns?.ToArray() ?? [];
	}

	private static ConfigParsingDiagnosticKind? FindProblem(string entry)
	{
		if (entry.IndexOf(';') >= 0)
			return ConfigParsingDiagnosticKind.MediaTypePatternHasParameters;

		var hasSlashOrWildcard = false;
		foreach (var c in entry)
		{
			// Media types are ASCII tokens, so no pattern containing anything else can match one.
			if (c <= ' ' || c >= '\u007F')
				return ConfigParsingDiagnosticKind.MediaTypePatternInvalidCharacter;

			if (c is '/' or '*' or '?')
				hasSlashOrWildcard = true;
		}

		if (!hasSlashOrWildcard)
			return ConfigParsingDiagnosticKind.MediaTypePatternCannotMatch;

		return MatchesOnlyMultipart(entry) ? ConfigParsingDiagnosticKind.MediaTypePatternMultipart : null;
	}

	// A pattern whose literal text before its first wildcard starts with "multipart/" can only match multipart media
	// types, which are never captured.
	private static bool MatchesOnlyMultipart(string pattern)
	{
		var wildcard = pattern.IndexOfAny(Wildcards);
		var literalLength = wildcard < 0 ? pattern.Length : wildcard;

		return literalLength >= MultipartPrefix.Length &&
			string.Compare(pattern, 0, MultipartPrefix, 0, MultipartPrefix.Length, StringComparison.OrdinalIgnoreCase) == 0;
	}

	private static string ToLowerAscii(string value)
	{
		var index = 0;
		while (index < value.Length && value[index] is not (>= 'A' and <= 'Z'))
			index++;

		if (index == value.Length)
			return value;

		var chars = value.ToCharArray();
		for (var i = index; i < chars.Length; i++)
		{
			if (chars[i] is >= 'A' and <= 'Z')
				chars[i] = (char)(chars[i] | 0x20);
		}

		return new string(chars);
	}
}
