// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

// NuGet consumer test app for .NET Framework 4.6.2
// =================================================
// This app exercises the manual OpenTelemetry SDK builder APIs on net462:
//   Sdk.CreateTracerProviderBuilder().WithElasticDefaults()
//   Sdk.CreateMeterProviderBuilder().WithElasticDefaults()
//
// This is the realistic consumption pattern for legacy .NET Framework apps
// that do not use the Generic Host or dependency injection. Most net462
// applications in the wild would wire up OpenTelemetry this way.
//
// NOTE: We intentionally do NOT use Host.CreateApplicationBuilder here.
// While that API is available on net462 (via the Microsoft.Extensions.Hosting
// NuGet package targeting netstandard2.0), it's not representative of how
// most legacy apps work. The hosting/DI path (AddElasticOpenTelemetry) is
// already tested by the NuGetConsumer.Net10 app on a modern runtime.
//
// Built at test time against a local NuGet feed containing freshly packed .nupkg files.
// Configures EDOT via env vars (OpAmp endpoint, log targets, etc.).
//
// NUGET_CONSUMER_SCENARIO selects what the app does:
//   (unset)                 Builds the providers, waits for OpAmp, then disposes them.
//   process-exit            Leaves the providers to a ProcessExit handler that logs, as the zero-code agent does.
//   process-exit-starved    The same, with the thread pool starved while the process exits.
//   process-exit-backlog    The same, with a burst of entries logged just before the process exits.

using System;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Threading;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace NuGetConsumer.Net462
{
	internal static class Program
	{
		private static int Main()
		{
			try
			{
				switch (Environment.GetEnvironmentVariable("NUGET_CONSUMER_SCENARIO"))
				{
					case "process-exit":
						RunProcessExit(starveThreadPool: false, logBurst: false);
						break;
					case "process-exit-starved":
						RunProcessExit(starveThreadPool: true, logBurst: false);
						break;
					case "process-exit-backlog":
						RunProcessExit(starveThreadPool: false, logBurst: true);
						break;
					default:
						RunDefault();
						break;
				}

				Console.WriteLine("APP_COMPLETE");
				return 0;
			}
			catch (Exception ex)
			{
				Console.Error.WriteLine($"APP_FAILED: {ex}");
				return 1;
			}
		}

		private static void RunDefault()
		{
			// Manual builder APIs — no hosting, no DI.
			// This is the typical pattern for legacy .NET Framework applications.
			using var tracerProvider = Sdk.CreateTracerProviderBuilder()
				.WithElasticDefaults()
				.Build();

			using var meterProvider = Sdk.CreateMeterProviderBuilder()
				.WithElasticDefaults()
				.Build();

			// Allow time for EDOT to initialize and OpAmp client to connect + receive config.
			// OpAmp start timeout is 2000ms; this gives ample buffer.
			Thread.Sleep(5000);
		}

		// Reproduces the zero-code shutdown: EDOT's file logger subscribes to ProcessExit when the provider is built, and the
		// handler that disposes the provider subscribes after it, so runs after it. On .NET Framework, all ProcessExit
		// handlers share a budget of about 2 seconds; a later handler that does not complete has been cut off.
		private static void RunProcessExit(bool starveThreadPool, bool logBurst)
		{
			var tracerProvider = Sdk.CreateTracerProviderBuilder()
				.WithElasticDefaults()
				.Build();

			var exitStopwatch = new Stopwatch();

			AppDomain.CurrentDomain.ProcessExit += (_, _) =>
			{
				tracerProvider.Dispose();

				// The runtime disables existing event sources before ProcessExit handlers run, but EDOT still forwards events
				// from one first created now, as the OTLP exporter's can be when the final export fails.
				for (var i = 0; i < ProcessExitEventSource.EntryCount; i++)
					ProcessExitEventSource.Log.AfterExit(i);

				Console.WriteLine($"LATER_HANDLER_COMPLETE elapsed_ms={exitStopwatch.ElapsedMilliseconds}");
			};

			if (starveThreadPool)
				StarveThreadPool();

			// Leaves EDOT's log writer behind, so entries are still queued when the process exits.
			if (logBurst)
			{
				for (var i = 0; i < BurstEventSource.EntryCount; i++)
					BurstEventSource.Log.Burst(i);
			}

			exitStopwatch.Start();
		}

		// Occupies every thread pool worker until the process ends, so nothing EDOT queues to the thread pool can run.
		private static void StarveThreadPool()
		{
			ThreadPool.GetMaxThreads(out _, out var maxCompletionPortThreads);
			ThreadPool.GetMinThreads(out _, out var minCompletionPortThreads);

			var workerCount = Environment.ProcessorCount;

			if (!ThreadPool.SetMinThreads(workerCount, minCompletionPortThreads) || !ThreadPool.SetMaxThreads(workerCount, maxCompletionPortThreads))
				throw new InvalidOperationException($"Could not limit the thread pool to {workerCount} worker threads.");

			var started = new CountdownEvent(workerCount);
			var neverSet = new ManualResetEventSlim();

			for (var i = 0; i < workerCount; i++)
			{
				ThreadPool.QueueUserWorkItem(_ =>
				{
					started.Signal();
					neverSet.Wait();
				});
			}

			if (!started.Wait(TimeSpan.FromSeconds(10)))
				throw new InvalidOperationException("The thread pool workers did not all start.");
		}
	}

	[EventSource(Name = "OpenTelemetry-NuGetConsumer-Burst")]
	internal sealed class BurstEventSource : EventSource
	{
		// Enough that EDOT's log writer is still behind when the process exits, and that writing them all takes longer
		// than the exit budget unless EDOT bounds its wait.
		public const int EntryCount = 200_000;

		public static readonly BurstEventSource Log = new();

		[Event(1, Level = EventLevel.Informational, Message = "[burst-{0}]")]
		public void Burst(int index) => WriteEvent(1, index);
	}

	[EventSource(Name = "OpenTelemetry-NuGetConsumer-ProcessExit")]
	internal sealed class ProcessExitEventSource : EventSource
	{
		public const int EntryCount = 20;

		public static readonly ProcessExitEventSource Log = new();

		// Without a static constructor the runtime may create the event source before its first use, at exit.
		static ProcessExitEventSource() { }

		[Event(1, Level = EventLevel.Informational, Message = "[after-exit-{0}]")]
		public void AfterExit(int index) => WriteEvent(1, index);
	}
}
