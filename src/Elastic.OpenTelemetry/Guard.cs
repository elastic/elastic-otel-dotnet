// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Elastic.OpenTelemetry;

/// <summary>
/// Argument validation for the public extension methods, written once for every target framework.
/// </summary>
internal static class Guard
{
	/// <summary>
	/// Throws an <see cref="ArgumentNullException"/> naming <paramref name="argument"/> when it is <c>null</c>.
	/// </summary>
	/// <param name="argument">The argument to validate.</param>
	/// <param name="paramName">Captured by the compiler from the expression passed as <paramref name="argument"/>.</param>
	public static void ThrowIfNull([NotNull] object? argument, [CallerArgumentExpression(nameof(argument))] string? paramName = null)
	{
		if (argument is null)
			throw new ArgumentNullException(paramName);
	}
}
