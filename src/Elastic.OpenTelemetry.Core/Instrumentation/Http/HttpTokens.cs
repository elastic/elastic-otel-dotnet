// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

namespace Elastic.OpenTelemetry.Instrumentation.Http;

/// <summary>
/// The RFC 9110 token grammar, used by header names and media types.
/// </summary>
internal static class HttpTokens
{
	/// <summary>
	/// <c>true</c> when <paramref name="value"/> is one or more token characters.
	/// </summary>
	internal static bool IsToken(ReadOnlySpan<char> value)
	{
		if (value.IsEmpty)
			return false;

		foreach (var c in value)
		{
			if (!IsTokenChar(c))
				return false;
		}

		return true;
	}

	private static bool IsTokenChar(char c) => c switch
	{
		>= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' => true,
		'!' or '#' or '$' or '%' or '&' or '\'' or '*' or '+' or '-' or '.' or '^' or '_' or '`' or '|' or '~' => true,
		_ => false
	};
}
