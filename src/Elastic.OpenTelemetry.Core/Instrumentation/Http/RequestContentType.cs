// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Text;

namespace Elastic.OpenTelemetry.Instrumentation.Http;

/// <summary>
/// The media type and <c>charset</c> of a request <c>Content-Type</c> header.
/// </summary>
internal readonly struct RequestContentType
{
	private const string MultipartPrefix = "multipart/";
	private const string CharsetParameterName = "charset";

	// HTTP optional whitespace: space and horizontal tab.
	private static readonly char[] Whitespace = [' ', '\t'];

	private static readonly char[] ParameterNameTerminators = ['=', ';'];

	private RequestContentType(string mediaType, string? charset)
	{
		MediaType = mediaType;
		Charset = charset;
	}

	/// <summary>
	/// The media type, without parameters or surrounding whitespace, in the letter case of the header.
	/// </summary>
	internal string MediaType { get; }

	/// <summary>
	/// The value of the first <c>charset</c> parameter, unquoted; <c>null</c> when there is none or it is empty.
	/// </summary>
	internal string? Charset { get; }

	/// <summary>
	/// <c>true</c> for a <c>multipart/*</c> media type.
	/// </summary>
	internal bool IsMultipart => MediaType.StartsWith(MultipartPrefix, StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// Parses a <c>Content-Type</c> header value.
	/// </summary>
	/// <remarks>
	/// The media type is the part before the first <c>;</c> and must be a <c>type/subtype</c> pair without wildcards.
	/// A malformed parameter is ignored rather than making the whole value invalid.
	/// </remarks>
	/// <returns><c>false</c> when the value is missing or its media type is invalid.</returns>
	internal static bool TryParse(string? value, out RequestContentType contentType)
	{
		contentType = default;

		if (value is null)
			return false;

		var parametersStart = value.IndexOf(';');
		var mediaType = value.AsSpan(0, parametersStart < 0 ? value.Length : parametersStart).Trim(Whitespace);
		if (!IsMediaType(mediaType))
			return false;

		var charset = parametersStart < 0 ? null : FindCharset(value, parametersStart + 1);
		contentType = new(mediaType.Length == value.Length ? value : mediaType.ToString(), charset);
		return true;
	}

	// A request declares one concrete type, so "*" (a valid token character) is rejected.
	private static bool IsMediaType(ReadOnlySpan<char> value)
	{
		var slash = value.IndexOf('/');
		return slash > 0 &&
			value.IndexOf('*') < 0 &&
			HttpTokens.IsToken(value.Slice(0, slash)) &&
			HttpTokens.IsToken(value.Slice(slash + 1));
	}

	private static string? FindCharset(string value, int index)
	{
		while (index < value.Length)
		{
			var nameEnd = value.IndexOfAny(ParameterNameTerminators, index);
			if (nameEnd < 0)
				return null;

			// A parameter without a value has nothing to read.
			if (value[nameEnd] == ';')
			{
				index = nameEnd + 1;
				continue;
			}

			var name = value.AsSpan(index, nameEnd - index).Trim(Whitespace);
			var parameterValue = ReadParameterValue(value, nameEnd + 1, out index);

			if (name.Equals(CharsetParameterName.AsSpan(), StringComparison.OrdinalIgnoreCase))
				return parameterValue.Length == 0 ? null : parameterValue;
		}

		return null;
	}

	// Reads a token or quoted-string value and sets next to the start of the following parameter. Quoted values can
	// contain ';', so they are read to their closing quote; an unterminated quoted value runs to the end of the header.
	private static string ReadParameterValue(string value, int index, out int next)
	{
		while (index < value.Length && value[index] is ' ' or '\t')
			index++;

		if (index < value.Length && value[index] == '"')
		{
			var builder = new StringBuilder();
			for (index++; index < value.Length && value[index] != '"'; index++)
			{
				if (value[index] == '\\' && index + 1 < value.Length)
					index++;

				builder.Append(value[index]);
			}

			var separator = index < value.Length ? value.IndexOf(';', index) : -1;
			next = separator < 0 ? value.Length : separator + 1;
			return builder.ToString();
		}

		var end = value.IndexOf(';', index);
		next = end < 0 ? value.Length : end + 1;
		return value.AsSpan(index, (end < 0 ? value.Length : end) - index).Trim(Whitespace).ToString();
	}
}
