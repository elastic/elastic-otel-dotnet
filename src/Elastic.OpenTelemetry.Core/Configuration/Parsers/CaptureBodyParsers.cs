// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Instrumentation.Http;

namespace Elastic.OpenTelemetry.Configuration.Parsers;

/// <summary>
/// Parses the <c>capture_body</c> options. Every source treats an absent, empty or whitespace-only value as not set,
/// and an invalid scalar as not set with a warning, so a lower-precedence source or the default applies.
/// </summary>
internal static class CaptureBodyParsers
{
	/// <summary>
	/// Parses <c>enabled</c>: <c>true</c> or <c>false</c>, case-insensitively.
	/// </summary>
	internal static bool? ParseEnabled(string? text, string settingKey, ConfigSource source, ICollection<ConfigParsingDiagnostic>? diagnostics)
	{
		if (ListValueParser.IsNotSet(text))
			return null;

		var value = ListValueParser.Trim(text!);

		if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase))
			return true;

		if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase))
			return false;

		diagnostics?.Add(new(ConfigParsingDiagnosticKind.InvalidCaptureBodyEnabled, settingKey, source, text!));
		return null;
	}

	/// <summary>
	/// Parses <c>max_size</c>: a decimal integer of 1 or more. An integer above <see cref="int.MaxValue"/> is valid and
	/// is limited to <see cref="int.MaxValue"/>.
	/// </summary>
	internal static int? ParseMaxSize(string? text, string settingKey, ConfigSource source, ICollection<ConfigParsingDiagnostic>? diagnostics)
	{
		if (ListValueParser.IsNotSet(text))
			return null;

		if (TryParsePositiveInteger(ListValueParser.Trim(text!), out var maxSize))
			return maxSize;

		diagnostics?.Add(new(ConfigParsingDiagnosticKind.InvalidCaptureBodyMaxSize, settingKey, source, text!));
		return null;
	}

	/// <summary>
	/// Validates <c>max_size</c> supplied through options.
	/// </summary>
	internal static int? ValidateMaxSize(int? maxSize, string settingKey, ICollection<ConfigParsingDiagnostic>? diagnostics)
	{
		if (maxSize is null or >= 1)
			return maxSize;

		diagnostics?.Add(new(ConfigParsingDiagnosticKind.InvalidCaptureBodyMaxSize, settingKey, ConfigSource.Options,
			maxSize.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
		return null;
	}

	/// <summary>
	/// Parses <c>scopes</c> from a comma-separated value. Any string is a valid scope pattern.
	/// </summary>
	internal static string[]? ParseScopes(string? text) => ListValueParser.ParseCommaSeparated(text);

	/// <summary>
	/// Parses <c>http_media_types</c> from a comma-separated value and normalises the patterns.
	/// </summary>
	internal static string[]? ParseHttpMediaTypes(string? text, string settingKey, ConfigSource source, ICollection<ConfigParsingDiagnostic>? diagnostics) =>
		ListValueParser.ParseCommaSeparated(text) is { } entries
			? MediaTypePatternNormalizer.Normalize(entries, settingKey, source, diagnostics)
			: null;

	private static bool TryParsePositiveInteger(string value, out int result)
	{
		result = 0;

		var start = value.Length > 0 && value[0] == '+' ? 1 : 0;
		if (start == value.Length)
			return false;

		var significantDigits = 0;
		long parsed = 0;

		for (var i = start; i < value.Length; i++)
		{
			var c = value[i];
			if (c is < '0' or > '9')
				return false;

			if (significantDigits == 0 && c == '0')
				continue;

			// Eleven significant digits already exceed int.MaxValue; keep validating but stop accumulating.
			if (++significantDigits <= 11)
				parsed = (parsed * 10) + (c - '0');
		}

		if (parsed < 1)
			return false;

		result = parsed > int.MaxValue ? int.MaxValue : (int)parsed;
		return true;
	}
}
