// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Core;

namespace Elastic.OpenTelemetry.Instrumentation;

/// <summary>
/// A registration or diagnostic action in an ordered instrumentation plan.
/// </summary>
/// <param name="Kind">The action to apply.</param>
/// <param name="Name">
/// The activity source or meter that the step adds, or the native instrumentation that <paramref name="ContribAssembly"/> replaces.
/// </param>
/// <param name="ContribAssembly">The file name of the contrib instrumentation assembly that the step reports.</param>
/// <param name="Catalogue">The contrib instrumentation to register with assembly scanning.</param>
internal readonly record struct InstrumentationStep(
	InstrumentationStepKind Kind,
	string? Name = null,
	string? ContribAssembly = null,
	InstrumentationAssemblyInfo[]? Catalogue = null);
