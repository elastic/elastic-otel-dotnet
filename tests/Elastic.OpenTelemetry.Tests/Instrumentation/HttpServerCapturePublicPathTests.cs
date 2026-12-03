// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Diagnostics;
using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Core;
using OpenTelemetry;
using OpenTelemetry.Trace;

namespace Elastic.OpenTelemetry.Tests.Instrumentation;

/// <summary>
/// Exercises header capture through the public NuGet registration path, including the enclosing locks.
/// </summary>
[Collection("CompositeLoggerSingleton")]
public class HttpServerCapturePublicPathTests
{
	private static ElasticOpenTelemetryOptions CaptureOptions() => new()
	{
		SkipOtlpExporter = true,
		HttpServer = new() { CaptureRequestHeaders = ["x-probe"] }
	};

	[Fact]
	public async Task ConcurrentListenerDiscoveryAndProviderConfiguration_DoNotDeadlock()
	{
		var existingComponents = SnapshotSharedComponents();
		try
		{
			await ConfigureProvidersDuringListenerDiscovery();
		}
		finally
		{
			// Host-less providers do not own the shared components, so dispose the ones this test created. Otherwise their
			// live capture policy would leak into later tests' conflict checks.
			foreach (var components in SnapshotSharedComponents().Except(existingComponents))
				components.Dispose();
		}
	}

	private static ElasticOpenTelemetryComponents[] SnapshotSharedComponents()
	{
		using (ElasticOpenTelemetry.Lock.EnterScope())
			return [.. ElasticOpenTelemetry.SharedComponents];
	}

	private static async Task ConfigureProvidersDuringListenerDiscovery()
	{
		using var probe = new DiagnosticListener("EDOT.DeadlockProbe");
		using var holdingListenerLock = new ManualResetEventSlim();
		TracerProvider? other = null;

		// Runs while the runtime holds its global listener lock (during replay of existing listeners), then configures
		// another provider, which needs the EDOT configuration lock.
		var discovery = Task.Run(() =>
		{
			using var subscription = DiagnosticListener.AllListeners.Subscribe(new CallbackObserver(listener =>
			{
				if (listener.Name != "EDOT.DeadlockProbe")
					return;

				holdingListenerLock.Set();
				Thread.Sleep(500); // Give the other thread time to enter provider configuration and its subscription.
				other = Sdk.CreateTracerProviderBuilder().WithElasticDefaults(CaptureOptions()).Build();
			}));
		});

		var configuration = Task.Run(() =>
		{
			holdingListenerLock.Wait();
			using var provider = Sdk.CreateTracerProviderBuilder().WithElasticDefaults(CaptureOptions()).Build();
		});

		var completed = Task.WhenAll(discovery, configuration);
		Assert.Same(completed, await Task.WhenAny(completed, Task.Delay(TimeSpan.FromSeconds(30))));
		await completed;

		other?.Dispose();
	}

	private sealed class CallbackObserver(Action<DiagnosticListener> onNext) : IObserver<DiagnosticListener>
	{
		public void OnNext(DiagnosticListener value) => onNext(value);
		public void OnError(Exception error) { }
		public void OnCompleted() { }
	}
}
