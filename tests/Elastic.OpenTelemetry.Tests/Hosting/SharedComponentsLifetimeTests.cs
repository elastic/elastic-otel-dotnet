// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Core;
using Elastic.OpenTelemetry.Hosting;
using Elastic.OpenTelemetry.Tests.Instrumentation;
using OpenTelemetry;

namespace Elastic.OpenTelemetry.Tests.Hosting;

/// <summary>
/// Verifies that shared components remain live while another hosted or untracked use requires them.
/// </summary>
[Collection("CompositeLoggerSingleton")]
public class SharedComponentsLifetimeTests
{
	// AdditionalLogger participates in options equality, isolating each test's components while allowing sharing within it.
	private static ElasticOpenTelemetryOptions CreateOptions(ILogger logger) => new()
	{
		AdditionalLogger = logger,
		SkipOtlpExporter = true,
		SkipInstrumentationAssemblyScanning = true
	};

	private static IHost BuildHost(ElasticOpenTelemetryOptions options)
	{
		var builder = Host.CreateEmptyApplicationBuilder(new());
		builder.Services.AddElasticOpenTelemetry(options).WithTracing();
		return builder.Build();
	}

	private static bool IsShared(ElasticOpenTelemetryComponents components)
	{
		using (ElasticOpenTelemetry.Lock.EnterScope())
			return ElasticOpenTelemetry.SharedComponents.Contains(components);
	}

	[Fact]
	public async Task SingleHost_DisposesComponents_WhenItStops()
	{
		using var host = BuildHost(CreateOptions(new CapturingLogger()));
		var components = host.Services.GetRequiredService<ElasticOpenTelemetryComponents>();

		await host.StartAsync();
		await host.StopAsync();

		Assert.True(components.IsDisposed);
		Assert.False(IsShared(components));
	}

	[Fact]
	public async Task TwoHosts_DisposeSharedComponents_OnlyWhenTheLastStops()
	{
		var options = CreateOptions(new CapturingLogger());

		using var first = BuildHost(options);
		using var second = BuildHost(options);

		var components = first.Services.GetRequiredService<ElasticOpenTelemetryComponents>();
		Assert.Same(components, second.Services.GetRequiredService<ElasticOpenTelemetryComponents>());

		await first.StartAsync();
		await second.StartAsync();

		await first.StopAsync();

		Assert.False(components.IsDisposed);
		Assert.True(IsShared(components));

		await second.StopAsync();

		Assert.True(components.IsDisposed);
		Assert.False(IsShared(components));
	}

	[Fact]
	public async Task HostAndProviderWithoutHost_StoppingTheHost_DoesNotDisposeSharedComponents()
	{
		var options = CreateOptions(new CapturingLogger());

		using var host = BuildHost(options);
		using var components = host.Services.GetRequiredService<ElasticOpenTelemetryComponents>();

		await host.StartAsync();

		using var tracerProvider = Sdk.CreateTracerProviderBuilder()
			.WithElasticDefaults(options)
			.Build();

		Assert.True(ElasticOpenTelemetry.TryGetExistingComponents(new(options), null, out var hostlessComponents));
		Assert.Same(components, hostlessComponents);

		await host.StopAsync();

		// This provider has no tracked stop signal, so stopping the host must leave its components alive.
		Assert.False(components.IsDisposed);
		Assert.True(IsShared(components));
	}

	[Fact]
	public async Task ProviderWithoutHostFirst_ThenHost_StoppingTheHost_DoesNotDisposeSharedComponents()
	{
		var options = CreateOptions(new CapturingLogger());

		using var tracerProvider = Sdk.CreateTracerProviderBuilder()
			.WithElasticDefaults(options)
			.Build();

		using var host = BuildHost(options);
		using var components = host.Services.GetRequiredService<ElasticOpenTelemetryComponents>();

		Assert.True(ElasticOpenTelemetry.TryGetExistingComponents(new(options), null, out var hostlessComponents));
		Assert.Same(components, hostlessComponents);

		await host.StartAsync();
		await host.StopAsync();

		Assert.False(components.IsDisposed);
		Assert.True(IsShared(components));
	}

	[Fact]
	public async Task RepeatedRegistrationOnOneServiceCollection_CountsAsOneHostRegistration()
	{
		var options = CreateOptions(new CapturingLogger());

		var builder = Host.CreateEmptyApplicationBuilder(new());
		builder.Services.AddElasticOpenTelemetry(options).WithTracing();
		builder.Services.AddElasticOpenTelemetry(options).WithMetrics();
		using var host = builder.Build();

		var components = host.Services.GetRequiredService<ElasticOpenTelemetryComponents>();

		await host.StartAsync();
		await host.StopAsync();

		Assert.True(components.IsDisposed);
	}

	[Fact]
	public async Task HostStoppedTwice_ReleasesItsUseOnce()
	{
		var options = CreateOptions(new CapturingLogger());

		using var first = BuildHost(options);
		using var second = BuildHost(options);
		var components = first.Services.GetRequiredService<ElasticOpenTelemetryComponents>();

		await first.StartAsync();
		await second.StartAsync();

		var firstService = first.Services.GetServices<IHostedService>().OfType<ElasticOpenTelemetryService>().Single();
		await firstService.StoppedAsync(CancellationToken.None);
		await firstService.StoppedAsync(CancellationToken.None);

		Assert.False(components.IsDisposed);

		await second.StopAsync();

		Assert.True(components.IsDisposed);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task StoppingHost_DetachesOnlyItsOwnLogger_WhenSharedComponentsStayLive(bool stopLoggerOwningHostFirst)
	{
		// No AdditionalLogger in the options, so the host's own logger is attached when it starts. A capture header
		// unique to this test keeps its components apart from those of other tests.
		var options = new ElasticOpenTelemetryOptions
		{
			SkipOtlpExporter = true,
			SkipInstrumentationAssemblyScanning = true,
			HttpServer = new() { CaptureRequestHeaders = [$"x-lifetime-{Guid.NewGuid():N}"] }
		};

		using var first = BuildHost(options);
		using var second = BuildHost(options);
		using var components = first.Services.GetRequiredService<ElasticOpenTelemetryComponents>();

		await first.StartAsync();
		await second.StartAsync();
		Assert.True(components.Logger.HasAdditionalLogger);

		var stoppingHost = stopLoggerOwningHostFirst ? first : second;
		var remainingHost = stopLoggerOwningHostFirst ? second : first;

		await stoppingHost.StopAsync();

		Assert.False(components.IsDisposed);
		Assert.Equal(!stopLoggerOwningHostFirst, components.Logger.HasAdditionalLogger);

		await remainingHost.StopAsync();

		Assert.True(components.IsDisposed);
	}

	[Fact]
	public async Task StoppingHost_KeepsAnAdditionalLoggerFromOptions()
	{
		var optionsLogger = new CapturingLogger();
		var options = CreateOptions(optionsLogger);

		using var host = BuildHost(options);
		using var tracerProvider = Sdk.CreateTracerProviderBuilder()
			.WithElasticDefaults(options)
			.Build();

		using var components = host.Services.GetRequiredService<ElasticOpenTelemetryComponents>();

		await host.StartAsync();
		await host.StopAsync();

		Assert.False(components.IsDisposed);
		Assert.True(components.Logger.HasAdditionalLogger);
	}
}
