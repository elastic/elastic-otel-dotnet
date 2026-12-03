// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Collections.Concurrent;
using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Core;
using Elastic.OpenTelemetry.Diagnostics;
using Elastic.OpenTelemetry.Instrumentation.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using OpenTelemetry;

namespace Elastic.OpenTelemetry.Tests.Instrumentation;

/// <summary>
/// A thread-safe logger recording level, event ID, formatted message and exception.
/// </summary>
internal sealed class CapturingLogger : ILogger
{
	private readonly ConcurrentQueue<(LogLevel Level, EventId EventId, string Message, Exception? Exception)> _entries = new();

	public IReadOnlyList<(LogLevel Level, EventId EventId, string Message, Exception? Exception)> Entries => [.. _entries];

	public IEnumerable<(LogLevel Level, EventId EventId, string Message, Exception? Exception)> WithEventId(int id) =>
		Entries.Where(e => e.EventId.Id == id);

	public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

	public bool IsEnabled(LogLevel logLevel) => true;

	public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
		_entries.Enqueue((logLevel, eventId, formatter(state, exception), exception));
}

internal static class HttpCaptureTestSupport
{
	internal static ElasticOpenTelemetryComponents CreateComponents(ElasticOpenTelemetryOptions options)
	{
		var compositeOptions = new CompositeElasticOpenTelemetryOptions(options);
		var logger = new CompositeLogger(compositeOptions);
		var eventListener = new LoggingEventListener(logger, compositeOptions);
		return new ElasticOpenTelemetryComponents(logger, eventListener, compositeOptions);
	}

	internal static ElasticOpenTelemetryComponents CreateComponents(string[]? requestHeaders, string[]? responseHeaders = null) =>
		CreateComponents(new ElasticOpenTelemetryOptions
		{
			HttpServer = new() { CaptureRequestHeaders = requestHeaders, CaptureResponseHeaders = responseHeaders }
		});

	internal static TraceRuntimeSettings Capture(string[]? requestHeaders, string[]? responseHeaders = null) =>
		TraceRuntimeSettings.Empty.WithHttpServerCapture(HttpServerCaptureSettings.Create(requestHeaders, responseHeaders));

	internal static HttpServerCaptureRegistration Registration(string[]? requestHeaders, string[]? responseHeaders = null) =>
		new(new SettingsHolder<TraceRuntimeSettings>(Capture(requestHeaders, responseHeaders)));

	internal static string[] TagArray(Activity activity, string key) =>
		Assert.IsType<string[]>(activity.GetTagItem(key));
}

/// <summary>
/// An exporter target whose writes (from the exporting thread) and snapshots (from the polling test thread) share one lock.
/// </summary>
internal sealed class SynchronizedActivityCollection : ICollection<Activity>
{
	private readonly List<Activity> _items = [];
	private readonly Lock _lock = new();

	public int Count { get { using (_lock.EnterScope()) return _items.Count; } }
	public bool IsReadOnly => false;

	public void Add(Activity item) { using (_lock.EnterScope()) _items.Add(item); }
	public void Clear() { using (_lock.EnterScope()) _items.Clear(); }
	public bool Contains(Activity item) { using (_lock.EnterScope()) return _items.Contains(item); }
	public void CopyTo(Activity[] array, int arrayIndex) { using (_lock.EnterScope()) _items.CopyTo(array, arrayIndex); }
	public bool Remove(Activity item) { using (_lock.EnterScope()) return _items.Remove(item); }

	public Activity[] Snapshot() { using (_lock.EnterScope()) return [.. _items]; }

	public IEnumerator<Activity> GetEnumerator() => ((IEnumerable<Activity>)Snapshot()).GetEnumerator();
	System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// A real ASP.NET Core host on <see cref="TestServer"/> with EDOT and an in-memory exporter.
/// Disposing it also disposes the EDOT components, removing their hosting subscriptions.
/// </summary>
internal sealed class CaptureTestHost : IAsyncDisposable
{
	private CaptureTestHost(WebApplication app, SynchronizedActivityCollection exported)
	{
		App = app;
		Exported = exported;
		Client = app.GetTestClient();
		Components = app.Services.GetRequiredService<ElasticOpenTelemetryComponents>();
	}

	internal WebApplication App { get; }
	internal HttpClient Client { get; }
	internal SynchronizedActivityCollection Exported { get; }
	internal ElasticOpenTelemetryComponents Components { get; }

	internal static async Task<CaptureTestHost> StartAsync(
		HttpServerOptions httpServer,
		ILogger logger,
		Action<WebApplication> configureApp,
		Action<TracerProviderBuilder>? configureTracing = null)
	{
		var exported = new SynchronizedActivityCollection();

		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseTestServer();
		builder.Logging.ClearProviders();

		builder.Services
			.AddElasticOpenTelemetry(new ElasticOpenTelemetryOptions
			{
				SkipOtlpExporter = true,
				AdditionalLogger = logger,
				HttpServer = httpServer
			})
			.WithTracing(t =>
			{
				t.AddInMemoryExporter(exported);
				configureTracing?.Invoke(t);
			});

		var app = builder.Build();
		configureApp(app);
		await app.StartAsync();

		return new CaptureTestHost(app, exported);
	}

	/// <summary>
	/// Waits for the exported server Activity for <paramref name="path"/>. The in-memory exporter runs when hosting
	/// stops the Activity, which can be after the client has received the response.
	/// </summary>
	internal async Task<Activity> WaitForServerActivityAsync(string path)
	{
		var deadline = DateTime.UtcNow.AddSeconds(10);

		while (DateTime.UtcNow < deadline)
		{
			var snapshot = Exported.Snapshot();

			var match = snapshot.FirstOrDefault(a => a.Kind == ActivityKind.Server && (string?)a.GetTagItem("url.path") == path);
			if (match is not null)
				return match;

			await Task.Delay(20);
		}

		throw new TimeoutException($"No server activity was exported for '{path}'.");
	}

	public async ValueTask DisposeAsync()
	{
		Client.Dispose();
		await App.StopAsync();
		await App.DisposeAsync();
		Components.Dispose();
	}
}
