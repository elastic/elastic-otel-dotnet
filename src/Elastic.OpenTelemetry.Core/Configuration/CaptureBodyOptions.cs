// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Elastic.OpenTelemetry;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Options which control capture of the body of incoming HTTP requests as the <c>http.request.body.content</c>
/// attribute of ASP.NET Core and ASP.NET (.NET Framework) server spans.
/// </summary>
/// <remarks>
/// <para>
/// Capture is off by default. When enabled, the body is captured as text with no redaction of any kind, so enabling it
/// for endpoints that receive credentials or personal data exports that data.
/// </para>
/// <para>
/// A property left <see langword="null"/> is not set and a lower-precedence source, or the default, applies.
/// </para>
/// </remarks>
public class CaptureBodyOptions
{
	/// <summary>
	/// Whether request bodies are captured. Defaults to <see langword="false"/>.
	/// </summary>
	public bool? Enabled { get; init; }

	/// <summary>
	/// Wildcard patterns that select what is captured. A body is captured only when <see cref="Enabled"/> is
	/// <see langword="true"/> and a pattern matches its scope. Defaults to <c>http.server.request</c>, the only scope
	/// currently supported; an empty list captures nothing.
	/// </summary>
	/// <remarks>
	/// <c>*</c> matches any run of characters and <c>?</c> matches one character; matching is case-sensitive and covers
	/// the whole scope name.
	/// </remarks>
	public IReadOnlyList<string>? Scopes { get; init; }

	/// <summary>
	/// The maximum number of bytes captured from a request body, before conversion to text. Defaults to <c>1024</c>.
	/// A value below <c>1</c> is ignored with a warning, and the next source or the default applies.
	/// </summary>
	public int? MaxSize { get; init; }

	/// <summary>
	/// Wildcard patterns matched against the media type of the request (the <c>Content-Type</c> value before any
	/// parameters). A body is captured as text only when a pattern matches. Matching is case-insensitive.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Defaults to <c>text/*</c>, <c>*/json</c>, <c>*+json</c>, <c>*/xml</c>, <c>*+xml</c>, <c>*/yaml</c> and
	/// <c>*+yaml</c>. Form data (<c>application/x-www-form-urlencoded</c>) is not captured unless a pattern matches it,
	/// and is then captured as raw text without redaction. Multipart bodies are never captured.
	/// </para>
	/// <para>
	/// A pattern that can never match a media type, for example one that contains parameters (<c>;</c>) or whitespace,
	/// is ignored with a warning.
	/// </para>
	/// </remarks>
	public IReadOnlyList<string>? HttpMediaTypes { get; init; }
}
