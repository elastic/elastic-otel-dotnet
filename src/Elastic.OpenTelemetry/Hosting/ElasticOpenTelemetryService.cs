// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Core;
using Elastic.OpenTelemetry.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Elastic.OpenTelemetry.Hosting;

/// <summary>
/// Connects shared components to the host's logging and shutdown lifecycle.
/// </summary>
internal sealed class ElasticOpenTelemetryService : IHostedLifecycleService
{
	private ElasticOpenTelemetryComponents? _components;
	private ILogger? _hostLogger;
	private readonly IServiceProvider _serviceProvider;

	public ElasticOpenTelemetryService(IServiceProvider serviceProvider)
	{
		if (BootstrapLogger.IsEnabled)
			BootstrapLogger.Log($"{nameof(ElasticOpenTelemetryService)}: Created via ctor.");

		_serviceProvider = serviceProvider;
	}

	public Task StartingAsync(CancellationToken cancellationToken)
	{
		var loggerFactory = _serviceProvider.GetService<ILoggerFactory>();
		var logger = loggerFactory?.CreateElasticLogger() ?? NullLogger.Instance;

		if (BootstrapLogger.IsEnabled)
			BootstrapLogger.Log($"{nameof(StartingAsync)}: Invoked.");

		_hostLogger = logger;
		_components = _serviceProvider.GetService<ElasticOpenTelemetryComponents>();
		_components?.SetAdditionalLogger(logger, ElasticOpenTelemetry.ActivationMethod);

		return Task.CompletedTask;
	}

	public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

	public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

	public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

	public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

	public async Task StoppedAsync(CancellationToken cancellationToken)
	{
		// Release this host only once; another host or an untracked use may still need the components.
		var components = Interlocked.Exchange(ref _components, null);
		if (components is not null)
			await components.ReleaseHostedUseAsync(_hostLogger).ConfigureAwait(false);
	}
}
