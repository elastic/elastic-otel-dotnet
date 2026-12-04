// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

namespace Elastic.OpenTelemetry.Tests.Instrumentation;

/// <summary>
/// The event IDs that instrumentation registration logs, as defined in <c>LoggerMessages</c>.
/// </summary>
internal static class InstrumentationEventIds
{
	internal const int ContribHttpFound = 32;
	internal const int ContribRuntimeFound = 33;
	internal const int AddedViaReflection = 34;
	internal const int TypeNotFound = 35;
	internal const int MethodNotFound = 36;
	internal const int ScanningSkipped = 38;
	internal const int ResourceDetectorAddedViaReflection = 39;
	internal const int MeterAdded = 41;
	internal const int ActivitySourceAdded = 42;
	internal const int ResourceDetectorAdded = 43;
	internal const int ContribNotRegisteredOnNativeAot = 44;
	internal const int ReflectionFailed = 503;
}
