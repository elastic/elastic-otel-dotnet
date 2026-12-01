// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using OpenTelemetry;
using OpenTelemetry.Metrics;

namespace Elastic.OpenTelemetry.Tests.Extensions;

/// <summary>
/// Tests <see cref="RegistrationDiagnostics{TReceiver}"/> through its own interface without bootstrapping components.
/// The behaviour of the real overloads is covered by <see cref="PublicApiNullArgumentTests"/> and
/// <see cref="PublicApiCallerInfoTests"/>.
/// </summary>
public class RegistrationDiagnosticsTests
{
	private static readonly RegistrationDiagnostics<TracerProviderBuilder> Diagnostics = new(typeof(RegistrationDiagnosticsTests));

	private static readonly IConfiguration Configuration = new ConfigurationBuilder().Build();

	[Fact]
	public void CreateBuilderOptions_NamesTheCallingMember_ItsParameters_AndTheirTypes()
	{
		const string member = $"Elastic.OpenTelemetry.Tests.Extensions.{nameof(RegistrationDiagnosticsTests)}.{nameof(CreateBuilderOptions_NamesTheCallingMember_ItsParameters_AndTheirTypes)}";

		var builder = Sdk.CreateTracerProviderBuilder();
		var options = new ElasticOpenTelemetryOptions();
		var configuration = Configuration;
		Action<MeterProviderBuilder> configure = _ => { };

		Assert.Equal($"{member}(this TracerProviderBuilder builder)",
			Diagnostics.CreateBuilderOptions<MeterProviderBuilder>(builder).CalleeName);

		Assert.Equal($"{member}(this TracerProviderBuilder builder, Action<MeterProviderBuilder> configure)",
			Diagnostics.CreateBuilderOptions(builder, configure).CalleeName);

		Assert.Equal($"{member}(this TracerProviderBuilder builder, ElasticOpenTelemetryOptions options)",
			Diagnostics.CreateBuilderOptions<MeterProviderBuilder>(builder, options).CalleeName);

		Assert.Equal($"{member}(this TracerProviderBuilder builder, ElasticOpenTelemetryOptions options, Action<MeterProviderBuilder> configure)",
			Diagnostics.CreateBuilderOptions(builder, options, configure).CalleeName);

		Assert.Equal($"{member}(this TracerProviderBuilder builder, IConfiguration configuration)",
			Diagnostics.CreateBuilderOptions<MeterProviderBuilder>(builder, configuration).CalleeName);

		Assert.Equal($"{member}(this TracerProviderBuilder builder, IConfiguration configuration, Action<MeterProviderBuilder> configure)",
			Diagnostics.CreateBuilderOptions(builder, configuration, configure).CalleeName);

		Assert.Equal($"{member}(this TracerProviderBuilder builder, IConfiguration configuration, ElasticOpenTelemetryOptions options)",
			Diagnostics.CreateBuilderOptions<MeterProviderBuilder>(builder, configuration, options).CalleeName);
	}

	[Fact]
	public void CreateBuilderOptions_ReturnsOptionsCarryingOnlyTheCallback()
	{
		var builder = Sdk.CreateTracerProviderBuilder();
		Action<TracerProviderBuilder> configure = _ => { };

		var withCallback = Diagnostics.CreateBuilderOptions(builder, new ElasticOpenTelemetryOptions(), configure);

		Assert.Same(configure, withCallback.UserProvidedConfigureBuilder);
		Assert.False(withCallback.DeferAddOtlpExporter);
		Assert.False(withCallback.SkipLogCallerInfo);

		var withoutCallback = Diagnostics.CreateBuilderOptions<TracerProviderBuilder>(builder, Configuration);

		Assert.Null(withoutCallback.UserProvidedConfigureBuilder);
		Assert.False(withoutCallback.DeferAddOtlpExporter);
		Assert.False(withoutCallback.SkipLogCallerInfo);
	}

	[Fact]
	public void EntryLine_IdentifiesTheReceiver_AndTheOptionsInstance()
	{
		var builder = Sdk.CreateTracerProviderBuilder();
		var options = new ElasticOpenTelemetryOptions();
		var hash = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(builder);

		Assert.Equal($"Callee invoked on builder with object hash '{hash}'.",
			RegistrationDiagnostics<TracerProviderBuilder>.EntryLine("Callee", builder, null));

		Assert.Equal(
			$"Callee invoked on builder with object hash '{hash}'.{Environment.NewLine}" +
			$"    Invoked with `ElasticOpenTelemetryOptions` instance '{options.InstanceId}'.",
			RegistrationDiagnostics<TracerProviderBuilder>.EntryLine("Callee", builder, options));

		Assert.Equal("Callee invoked on `IServiceCollection`.",
			RegistrationDiagnostics<IServiceCollection>.EntryLine("Callee", new ServiceCollection(), null));
	}

	[Fact]
	public void EntryLine_ToleratesNulls_SoThatDiagnosticsCanNeverBeTheReasonACallFails() => 
		Assert.Equal("Callee invoked on builder with object hash '0'.",
			RegistrationDiagnostics<TracerProviderBuilder>.EntryLine("Callee", null!, null));
}
