// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Text.RegularExpressions;
using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Core;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using Xunit.Abstractions;

namespace Elastic.OpenTelemetry.Tests.Extensions;

/// <summary>
/// Covers the "<c>{Callee} invoked by {Caller}</c>" debug log line: every entry overload reports its own
/// signature as the callee. Grouped into the singleton collection because these tests bootstrap components.
/// </summary>
[Collection("CompositeLoggerSingleton")]
public class PublicApiCallerInfoTests(ITestOutputHelper output)
{
	private const string InvokedBy = " invoked by ";

	private readonly ITestOutputHelper _output = output;

	[Theory]
	[MemberData(nameof(PublicApiOverloads.Overloads), MemberType = typeof(PublicApiOverloads))]
	public void CallerInfo_NamesTheOverload(string extensionClass, string method, string parameters)
	{
		var overload = PublicApiOverloads.Default.Find(extensionClass, method, parameters);
		var arguments = PublicApiOverloads.CreateArguments(overload);
		var logger = new TestLogger(_output);

		using var components = Prime(arguments[0]!, logger);
		var primed = logger.Messages.Count;

		Assert.Null(PublicApiOverloads.Invoke(overload, arguments));

		// Exactly one caller line per invocation, naming the overload as it is declared.
		var callerLine = Assert.Single(logger.Messages.ToArray().Skip(primed), m => m.Contains(InvokedBy));
		Assert.Matches(@$"\[Debug\]\s+{Regex.Escape(PublicApiOverloads.ExpectedCalleeName(overload))}{InvokedBy}", callerLine);
	}

	/// <summary>
	/// Applies the defaults to <paramref name="receiver"/> with options that carry <paramref name="logger"/>, so
	/// that everything logged for later calls on the same receiver can be observed.
	/// </summary>
	private static ElasticOpenTelemetryComponents Prime(object receiver, ILogger logger)
	{
		var options = new ElasticOpenTelemetryOptions { AdditionalLogger = logger, SkipOtlpExporter = true };

		_ = receiver switch
		{
			TracerProviderBuilder builder => builder.WithElasticDefaults(options),
			MeterProviderBuilder builder => builder.WithElasticDefaults(options),
			LoggerProviderBuilder builder => builder.WithElasticDefaults(options),
			IOpenTelemetryBuilder builder => builder.WithElasticDefaults(options),
			IServiceCollection services => services.AddElasticOpenTelemetry(options),
			IHostApplicationBuilder builder => (object)builder.AddElasticOpenTelemetry(options),
			_ => throw new NotSupportedException($"No priming is defined for a receiver of type '{receiver.GetType()}'.")
		};

		Assert.True(ElasticOpenTelemetry.TryGetExistingComponents(new CompositeElasticOpenTelemetryOptions(options), null, out var components));
		Assert.NotNull(components);
		return components;
	}
}
