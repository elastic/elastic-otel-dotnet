// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Diagnostics.CodeAnalysis;

namespace Elastic.OpenTelemetry.Core;

/// <summary>
/// A contrib registration method that assembly scanning calls when its assembly is part of the application.
/// </summary>
internal readonly struct InstrumentationAssemblyInfo
{
	public readonly required string Name { get; init; }

	/// <summary>
	/// The assembly-qualified name of the type that declares <see cref="InstrumentationMethod"/>.
	/// </summary>
	/// <remarks>
	/// Given as a constant, the trimmer and the Native AOT compiler resolve the type and keep its public methods, so
	/// scanning finds the registration method in a trimmed application that references the contrib package but does
	/// not call it.
	/// </remarks>
	[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)]
	public readonly required string TypeName { get; init; }

	public readonly required string InstrumentationMethod { get; init; }

	/// <summary>
	/// The namespace-qualified type name part of <see cref="TypeName"/>, for diagnostics.
	/// </summary>
	public string FullyQualifiedType => TypeName.IndexOf(',') is var index and >= 0 ? TypeName.Substring(0, index).Trim() : TypeName;

	/// <summary>
	/// The assembly name part of <see cref="TypeName"/>, for diagnostics.
	/// </summary>
	public string AssemblyName => TypeName.IndexOf(',') is var index and >= 0 ? TypeName.Substring(index + 1).Trim() : string.Empty;
}
