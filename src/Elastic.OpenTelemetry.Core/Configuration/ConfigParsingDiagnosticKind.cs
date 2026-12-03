// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

namespace Elastic.OpenTelemetry.Configuration;

/// <summary>
/// The kind of problem found while normalising a configured value.
/// </summary>
internal enum ConfigParsingDiagnosticKind
{
	/// <summary>
	/// The problem kind is unspecified.
	/// </summary>
	Unspecified = 0,

	/// <summary>
	/// The header name is invalid.
	/// </summary>
	InvalidHeaderName = 1,

	/// <summary>
	/// The entry is exactly <c>*</c>, which is reserved and removed.
	/// </summary>
	HeaderNameWildcardIgnored = 2,

	/// <summary>
	/// The header name contains <c>*</c>. It is kept and matched literally, because there is no wildcard matching.
	/// </summary>
	HeaderNameAsteriskIsLiteral = 3
}
