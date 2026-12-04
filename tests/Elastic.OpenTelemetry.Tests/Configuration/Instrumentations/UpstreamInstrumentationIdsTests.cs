// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Reflection;
using Elastic.OpenTelemetry.Configuration.Instrumentations;

namespace Elastic.OpenTelemetry.Tests.Configuration.Instrumentations;

/// <summary>
/// EDOT reads <c>OTEL_DOTNET_AUTO_{SIGNAL}_{ID}_INSTRUMENTATION_ENABLED</c> for every instrumentation ID the bundled
/// OpenTelemetry .NET automatic instrumentation knows about, so the enums must list exactly those IDs.
/// </summary>
public class UpstreamInstrumentationIdsTests
{
	// IMPORTANT: These lists must be updated whenever the OpenTelemetry.AutoInstrumentation version in
	// Directory.Packages.props changes. Source (v1.20.0):
	// https://github.com/open-telemetry/opentelemetry-dotnet-instrumentation/blob/v1.20.0/docs/config.md
	// See the "Traces instrumentations", "Metrics instrumentations" and "Logs instrumentations" tables.
	private static readonly string[] UpstreamTraceIds =
	[
		"ADONET", "ASPNET", "ASPNETCORE", "AZURE", "ELASTICSEARCH", "ELASTICTRANSPORT", "ENTITYFRAMEWORKCORE", "GRAPHQL",
		"GRPCNETCLIENT", "HTTPCLIENT", "KAFKA", "MASSTRANSIT", "MONGODB", "MYSQLCONNECTOR", "MYSQLDATA", "NPGSQL",
		"NSERVICEBUS", "ORACLEMDA", "QUARTZ", "RABBITMQ", "SQLCLIENT", "SQLITE", "STACKEXCHANGEREDIS", "WCFCLIENT",
		"WCFCORE", "WCFSERVICE"
	];

	private static readonly string[] UpstreamMetricIds =
	[
		"ASPNET", "ASPNETCORE", "HTTPCLIENT", "NETRUNTIME", "NPGSQL", "NSERVICEBUS", "PROCESS", "QUARTZ", "SQLCLIENT"
	];

	private static readonly string[] UpstreamLogIds = ["ILOGGER", "LOG4NET", "NLOG"];

	private const string ReviewedAutoInstrumentationVersion = "1.20.0";

	[Fact]
	public void AutoInstrumentationVersion_IsTheReviewedVersion()
	{
		var actual = typeof(UpstreamInstrumentationIdsTests).Assembly
			.GetCustomAttributes<AssemblyMetadataAttribute>()
			.Single(a => a.Key == "AutoInstrumentationVersion").Value;

		Assert.True(ReviewedAutoInstrumentationVersion == actual,
			$"OpenTelemetry.AutoInstrumentation in Directory.Packages.props is {actual} but the ID lists in this file were reviewed " +
			$"against {ReviewedAutoInstrumentationVersion}. Compare them with the upstream docs/config.md for the new version, update the " +
			"lists and the enums, then update ReviewedAutoInstrumentationVersion.");
	}

	[Fact]
	public void TraceInstrumentation_MatchesUpstreamIds() =>
		Assert.Equal(Sorted(UpstreamTraceIds), Sorted(TraceInstrumentationExtensions.GetValues().Select(i => i.ToStringFast())));

	[Fact]
	public void MetricInstrumentation_MatchesUpstreamIds() =>
		Assert.Equal(Sorted(UpstreamMetricIds), Sorted(MetricInstrumentationExtensions.GetValues().Select(i => i.ToStringFast())));

	[Fact]
	public void LogInstrumentation_MatchesUpstreamIds() =>
		Assert.Equal(Sorted(UpstreamLogIds), Sorted(LogInstrumentationExtensions.GetValues().Select(i => i.ToStringFast())));

	// The environment variable name is built with ToUpperInvariant() on the enum name, so that is what is compared.
	private static string[] Sorted(IEnumerable<string> ids) =>
		[.. ids.Select(id => id.ToUpperInvariant()).OrderBy(id => id, StringComparer.Ordinal)];
}
