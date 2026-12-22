// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

namespace Elastic.OpenTelemetry.Configuration;

/// <summary>
/// Compares string lists entry by entry, in order, with ordinal string comparison. <c>null</c> equals only <c>null</c>,
/// so "not set" and an explicit empty list stay distinct.
/// </summary>
internal sealed class OrdinalStringListComparer : IEqualityComparer<string[]?>
{
	internal static readonly OrdinalStringListComparer Instance = new();

	private OrdinalStringListComparer() { }

	/// <inheritdoc />
	public bool Equals(string[]? x, string[]? y)
	{
		if (ReferenceEquals(x, y))
			return true;

		if (x is null || y is null || x.Length != y.Length)
			return false;

		for (var i = 0; i < x.Length; i++)
		{
			if (!string.Equals(x[i], y[i], StringComparison.Ordinal))
				return false;
		}

		return true;
	}

	/// <inheritdoc />
	public int GetHashCode(string[]? obj)
	{
		if (obj is null)
			return 0;

		unchecked
		{
			var hash = 17;
			foreach (var entry in obj)
				hash = (hash * 31) + StringComparer.Ordinal.GetHashCode(entry);

			// Keeps an explicit empty list distinct from null.
			return (hash * 31) + obj.Length + 1;
		}
	}
}
