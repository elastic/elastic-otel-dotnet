// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

namespace Elastic.OpenTelemetry.Configuration.Parsers;

/// <summary>
/// Parses options whose value is a list of strings, following the cross-EDOT comma-separated list rules.
/// </summary>
/// <remarks>
/// <para>
/// A <em>comma-separated value</em> is one string holding every entry (environment variables, central configuration and
/// scalar <c>IConfiguration</c> values). A <em>list value</em> has one entry per item (an <c>IConfiguration</c> array
/// section or a list set through options) and is never split at commas.
/// </para>
/// <para>
/// Only space, tab, carriage return and line feed are trimmed. <see cref="string.Trim()"/> and
/// <see cref="string.IsNullOrWhiteSpace(string)"/> must not be used for these values, because they also remove other
/// Unicode whitespace, such as U+00A0, vertical tab and form feed, which would make the same value mean different things
/// in different EDOT SDKs.
/// </para>
/// </remarks>
internal static class ListValueParser
{
	/// <summary>
	/// The only characters removed from the start and end of a value or entry.
	/// </summary>
	internal static readonly char[] TrimCharacters = [' ', '\t', '\r', '\n'];

	/// <summary>
	/// <c>true</c> for a trim character: space, tab, carriage return or line feed.
	/// </summary>
	internal static bool IsTrimCharacter(char c) => c is ' ' or '\t' or '\r' or '\n';

	/// <summary>
	/// Removes only <see cref="TrimCharacters"/> from the start and end of <paramref name="value"/>.
	/// </summary>
	internal static string Trim(string value) => value.Trim(TrimCharacters);

	/// <summary>
	/// <c>true</c> when <paramref name="value"/> is null, empty or contains only trim characters, which means the source
	/// gives no value.
	/// </summary>
	internal static bool IsNotSet(string? value)
	{
		if (value is null)
			return true;

		foreach (var c in value)
		{
			if (!IsTrimCharacter(c))
				return false;
		}

		return true;
	}

	/// <summary>
	/// Parses a comma-separated value: <c>null</c> when it is not set; otherwise the trimmed, non-empty entries in
	/// configured order. An empty array (for example from <c>","</c>) means the value is set to an empty list.
	/// </summary>
	internal static string[]? ParseCommaSeparated(string? value) =>
		IsNotSet(value) ? null : ParseList(value!.Split(','));

	/// <summary>
	/// Parses a list value: each item is one entry, trimmed, with null and empty items removed, in configured order.
	/// Items are not split at commas. The result is a new array owned by the caller, empty when no entry remains.
	/// </summary>
	internal static string[] ParseList(IEnumerable<string?> items)
	{
		List<string>? entries = null;

		foreach (var item in items)
		{
			if (item is null)
				continue;

			var entry = Trim(item);
			if (entry.Length == 0)
				continue;

			(entries ??= []).Add(entry);
		}

		return entries?.ToArray() ?? [];
	}

	/// <summary>
	/// Formats entries as one comma-separated value, for diagnostics.
	/// </summary>
	internal static string Format(string[] entries) => string.Join(", ", entries);
}
