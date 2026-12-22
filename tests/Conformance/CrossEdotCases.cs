// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Text.Json;

namespace Elastic.OpenTelemetry.Tests.Conformance;

/// <summary>
/// Reads the cross-EDOT conformance files that the test projects copy from <c>tests/Conformance/CrossEdot</c>.
/// </summary>
internal static class CrossEdotCases
{
	internal const string BodyCaptureExamples = "http_request_body_capture_examples.json";
	internal const string WildcardPatterns = "wildcard_patterns_tests.json";
	internal const string CommaSeparatedLists = "comma_separated_lists_tests.json";

	/// <summary>
	/// The elements of the top-level <paramref name="arrayName"/> array of <paramref name="fileName"/>.
	/// </summary>
	internal static IReadOnlyList<JsonElement> Read(string fileName, string arrayName = "cases") =>
		[.. Root(fileName).GetProperty(arrayName).EnumerateArray()];

	/// <summary>
	/// The root of <paramref name="fileName"/>, independent of the parsed document.
	/// </summary>
	internal static JsonElement Root(string fileName)
	{
		var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Conformance", "CrossEdot", fileName);
		using var document = JsonDocument.Parse(File.ReadAllText(path));
		return document.RootElement.Clone();
	}
}
