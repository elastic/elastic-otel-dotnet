// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

namespace Elastic.OpenTelemetry.Instrumentation;

/// <summary>
/// The framework family of the compiled library asset, not the executing runtime.
/// </summary>
internal enum TargetFrameworkFamily
{
	Net,
	NetFramework,
	NetStandard
}
