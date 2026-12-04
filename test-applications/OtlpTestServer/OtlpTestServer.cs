// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Collections.Concurrent;
using System.IO.Compression;
using Google.Protobuf;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using OtlpTestServer.Proto;

namespace OtlpTestServer;

/// <summary>
/// A lightweight OTLP/HTTP (protobuf) receiver for integration tests. It accepts exports on <c>/v1/traces</c>
/// and <c>/v1/metrics</c>, answers each with an empty success response and keeps every decoded
/// request, together with its HTTP headers, for assertions.
/// </summary>
public sealed class OtlpTestServer : IAsyncDisposable
{
	private readonly ConcurrentQueue<ReceivedRequest<ExportTraceServiceRequest>> _traces = new();
	private readonly ConcurrentQueue<ReceivedRequest<ExportMetricsServiceRequest>> _metrics = new();
	private WebApplication? _app;

	/// <summary>The base URL the server listens on, for example <c>http://127.0.0.1:54321</c>. Available after <see cref="StartAsync"/>.</summary>
	public string Endpoint => _app?.Urls.First() ?? throw new InvalidOperationException("Server not started. Call StartAsync first.");

	/// <summary>The port the server listens on. Available after <see cref="StartAsync"/>.</summary>
	public int Port => new Uri(Endpoint).Port;

	/// <summary>The trace export requests received so far, in arrival order.</summary>
	public IReadOnlyList<ReceivedRequest<ExportTraceServiceRequest>> TraceRequests => _traces.ToArray();

	/// <summary>The metric export requests received so far, in arrival order.</summary>
	public IReadOnlyList<ReceivedRequest<ExportMetricsServiceRequest>> MetricRequests => _metrics.ToArray();

	/// <summary>Starts listening on a dynamic loopback port. Idempotent.</summary>
	public async Task StartAsync(CancellationToken cancellationToken = default)
	{
		if (_app is not null)
			return;

		var builder = WebApplication.CreateSlimBuilder();
		builder.WebHost.UseUrls("http://127.0.0.1:0");
		builder.Logging.ClearProviders();

		var app = builder.Build();
		app.MapPost("/v1/traces", (HttpContext context) => HandleAsync(context, ExportTraceServiceRequest.Parser, _traces, new ExportTraceServiceResponse()));
		app.MapPost("/v1/metrics", (HttpContext context) => HandleAsync(context, ExportMetricsServiceRequest.Parser, _metrics, new ExportMetricsServiceResponse()));

		try
		{
			await app.StartAsync(cancellationToken).ConfigureAwait(false);
		}
		catch
		{
			await app.DisposeAsync().ConfigureAwait(false);
			throw;
		}

		_app = app;
	}

	/// <summary>
	/// Waits until <paramref name="condition"/> holds for this server, polling briefly. Returns whether it held before the timeout.
	/// </summary>
	public async Task<bool> WaitUntilAsync(Func<OtlpTestServer, bool> condition, TimeSpan timeout, CancellationToken cancellationToken = default)
	{
		using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		cts.CancelAfter(timeout);

		try
		{
			while (!condition(this))
				await Task.Delay(100, cts.Token).ConfigureAwait(false);

			return true;
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			return condition(this);
		}
	}

	private static async Task HandleAsync<T>(
		HttpContext context,
		MessageParser<T> parser,
		ConcurrentQueue<ReceivedRequest<T>> received,
		IMessage response) where T : IMessage<T>
	{
		using var body = new MemoryStream();
		var source = context.Request.Headers.ContentEncoding == "gzip"
			? new GZipStream(context.Request.Body, CompressionMode.Decompress)
			: context.Request.Body;

		await using (source.ConfigureAwait(false))
			await source.CopyToAsync(body).ConfigureAwait(false);

		var headers = context.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase);
		received.Enqueue(new ReceivedRequest<T>(parser.ParseFrom(body.ToArray()), headers));

		context.Response.ContentType = "application/x-protobuf";
		await context.Response.Body.WriteAsync(response.ToByteArray()).ConfigureAwait(false);
	}

	public async ValueTask DisposeAsync()
	{
		var app = Interlocked.Exchange(ref _app, null);
		if (app is not null)
			await app.DisposeAsync().ConfigureAwait(false);
	}

	/// <summary>An export request and the HTTP headers it arrived with.</summary>
	public sealed record ReceivedRequest<T>(T Message, IReadOnlyDictionary<string, string> Headers);
}
