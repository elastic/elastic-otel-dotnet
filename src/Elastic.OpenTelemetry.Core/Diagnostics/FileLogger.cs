// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Elastic.OpenTelemetry.Configuration;
using Microsoft.Extensions.Logging;

namespace Elastic.OpenTelemetry.Diagnostics;

internal sealed class FileLogger : IDisposable, IAsyncDisposable, ILogger
{
	internal static readonly string FileNamePrefix = "edot-dotnet-";
	internal static readonly string FileNameSuffix;

	static FileLogger()
	{
		var process = Process.GetCurrentProcess();

		if (process is null)
		{
			FileNameSuffix = $"unknown-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmssfffZ}.log";
			return;
		}

		FileNameSuffix = $"{process.Id}-{process.ProcessName}-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmssfffZ}.log";
	}

	private static readonly TimeSpan DefaultDisposeTimeout = TimeSpan.FromSeconds(5);

	// How long writes made once the process is exiting may take in total. On .NET Framework, all ProcessExit handlers
	// share a budget of about 2 seconds, and the handlers that run after ours include the final telemetry flush.
	private static readonly TimeSpan ExitTimeLimit = TimeSpan.FromMilliseconds(500);

	private readonly ConcurrentQueue<(string? LogEntry, TaskCompletionSource<bool>? Completion)> _logQueue = new();
	private readonly SemaphoreSlim _logSemaphore = new(0);
	private readonly CancellationTokenSource _cancellationTokenSource = new();
	private readonly StreamWriter _streamWriter;
	private readonly LoggerExternalScopeProvider _scopeProvider;
	private readonly CompositeElasticOpenTelemetryOptions _options;
	private readonly TimeSpan _disposeTimeout;
	private readonly bool _fileLoggingEnabled;

	private int _disposed;
	private volatile bool _writingFailed;
	private volatile bool _exiting;
	private long _exitTimeRemainingTicks = ExitTimeLimit.Ticks;
	private EventHandler? _processExitHandler;

	internal Guid InstanceId { get; } = Guid.NewGuid();

	public bool FileLoggingEnabled => _fileLoggingEnabled;

	public FileLogger(CompositeElasticOpenTelemetryOptions options)
		: this(options, DefaultDisposeTimeout, null)
	{
	}

	// Allows tests to substitute the destination stream and shorten the dispose timeout.
	internal FileLogger(CompositeElasticOpenTelemetryOptions options, TimeSpan disposeTimeout, Func<string, Stream>? createStream)
	{
		if (BootstrapLogger.IsEnabled)
		{
			BootstrapLogger.LogWithStackTrace($"{nameof(FileLogger)}: Instance '{InstanceId}' created via ctor." +
				$"{Environment.NewLine}    Invoked with `{nameof(CompositeElasticOpenTelemetryOptions)}` instance '{options.InstanceId}'.");
		}

		_scopeProvider = new LoggerExternalScopeProvider();
		_options = options;
		_disposeTimeout = disposeTimeout;

		// Making this decision here is okay for now, based on how we activate the composite logger.
		// When we need to make options dynamic from central config, we willl need to revisit this to implement a more dynamic approach
		// which will also need to create the stream etc if file logging was previously disabled.
		_fileLoggingEnabled = _options.GlobalLogEnabled && _options.LogTargets.HasFlag(LogTargets.File);

		_streamWriter = StreamWriter.Null;

		WritingTask = Task.CompletedTask;

		if (!FileLoggingEnabled)
			return;

		Stream? stream = null;

		try
		{
			// This naming resembles the naming structure for OpenTelemetry log files.
			var logFileName = $"{FileNamePrefix}{FileNameSuffix}";
			var logDirectory = options.LogDirectory;

			LogFilePath = Path.Combine(logDirectory, logFileName);

			if (!Directory.Exists(logDirectory))
				Directory.CreateDirectory(logDirectory);

			// StreamWriter.Dispose disposes underlying stream too.
			stream = createStream?.Invoke(LogFilePath) ?? new FileStream(LogFilePath, FileMode.Append, FileAccess.Write, FileShare.Read);

			_streamWriter = new StreamWriter(stream, Encoding.UTF8);

			_streamWriter.WriteLine("DateTime (UTC)                Thread  SpanId  Level         Message");
			_streamWriter.WriteLine();

			// Ensure we don't lose logs by not flushing to the file. This flushes the header, so it can fail (for example, on
			// a full disk): do it before starting the writer, which nothing would stop once file logging is disabled.
			_streamWriter.AutoFlush = true;

			// A dedicated thread rather than the thread pool, so that entries are still written when the pool is starved,
			// including while the process exits, when later ProcessExit handlers may log.
			WritingTask = Task.Factory.StartNew(WriteQueuedEntries, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

			// Entries are written by a background task, so a short-lived process (for example a native AOT console app) can
			// exit with entries still queued. Nothing else is guaranteed to dispose this logger before exit, so wait for
			// queued and subsequent entries to be written, within a shared shutdown budget.
			_processExitHandler = OnProcessExit;
			AppDomain.CurrentDomain.ProcessExit += _processExitHandler;

			if (options?.AdditionalLogger is not null)
				options?.AdditionalLogger.LogInformation("File logging for EDOT .NET enabled. Logs are being written to '{LogFilePath}'.", LogFilePath);
			else
				Console.Out.WriteLine($"File logging for EDOT .NET enabled. Logs are being written to '{LogFilePath}'.");

			return;
		}
		catch (Exception ex)
		{
			// Release the file. The stream rather than the writer, which would try again to flush what it buffers.
			try
			{
				stream?.Dispose();
			}
			catch
			{
				// Already reporting the original failure.
			}

			_streamWriter = StreamWriter.Null;

			BootstrapLogger.Log($"{nameof(FileLogger)}: [ERROR] An exception occurred while initializing the file logger: {ex.Message}.");

			if (options?.AdditionalLogger is not null)
				options?.AdditionalLogger.LogError(new EventId(530, "FileLoggingFailure"), ex, "Failed to set up file logging due to exception: {ExceptionMessage}.", ex.Message);
			else
				Console.Error.WriteLine($"Failed to set up file logging due to exception: {ex.Message}.");
		}

		// If we fall through the `try` block, consider file logging disabled.
		_fileLoggingEnabled = false;
	}

	// ProcessExit handlers run in the order they were subscribed, and ours is usually subscribed first. The handlers after
	// it, such as the one that disposes the OpenTelemetry providers and makes the final export, may still log. So rather
	// than disposing, wait for writes within a bounded budget while continuing to accept entries from later handlers.
	internal void OnProcessExit(object? sender, EventArgs e)
	{
		_exiting = true;
		FlushWhileExiting();
	}

	private void FlushWhileExiting()
	{
		if (WritingTask.IsCompleted)
			return;

		var timeRemaining = ExitTimeRemaining;

		if (timeRemaining > TimeSpan.Zero)
		{
			var stopwatch = Stopwatch.StartNew();

			// Only the writing task touches the stream. A queued marker also waits for an entry already dequeued
			// by that task, without allowing a stalled write to block the process-exit thread indefinitely.
			// Continuations run synchronously: the only one is this wait's, and on .NET Framework running it asynchronously
			// queues it to the thread pool, so a starved pool would hold this thread for the whole time remaining.
			var completion = new TaskCompletionSource<bool>();
			_logQueue.Enqueue((null, completion));
			SignalWritingTask();
			completion.Task.Wait(timeRemaining);

			Interlocked.Add(ref _exitTimeRemainingTicks, -stopwatch.Elapsed.Ticks);
		}
		else
		{
			SignalWritingTask();
		}
	}

	private TimeSpan ExitTimeRemaining => TimeSpan.FromTicks(Math.Max(0, Interlocked.Read(ref _exitTimeRemainingTicks)));

	private void UnsubscribeProcessExit()
	{
		var handler = Interlocked.Exchange(ref _processExitHandler, null);
		if (handler is not null)
			AppDomain.CurrentDomain.ProcessExit -= handler;
	}

	private void WriteQueuedEntries()
	{
		var cancellationToken = _cancellationTokenSource.Token;

		while (true)
		{
			try
			{
				_logSemaphore.Wait(cancellationToken);
			}
			catch (OperationCanceledException)
			{
				// Cancellation requested, exit the loop
				break;
			}

			// Process all queued log entries
			if (!DrainQueue())
				return;
		}

		// Flush remaining log entries before exiting. Dispose waits for this task before
		// disposing the stream, so entries queued prior to shutdown are not lost.
		DrainQueue();
	}

	// Returns false once nothing more can be written, because the stream is closed or a write failed.
	private bool DrainQueue()
	{
		while (_logQueue.TryDequeue(out var entry))
		{
			try
			{
				if (entry.LogEntry is not null)
					_streamWriter.WriteLine(entry.LogEntry);

				entry.Completion?.TrySetResult(true);
			}
			catch (ObjectDisposedException)
			{
				return false;
			}
			catch (Exception ex)
			{
				OnWriteFailed(ex);
				return false;
			}
		}

		return true;
	}

	private void OnWriteFailed(Exception ex)
	{
		// Once a write fails (e.g. disk full), stop accepting entries. Nothing will drain the queue
		// after the writing task exits, so continuing to enqueue would grow memory without bound.
		_writingFailed = true;

		while (_logQueue.TryDequeue(out var entry))
		{
			// Discard entries that can no longer be written, and release any shutdown waiters.
			entry.Completion?.TrySetResult(false);
		}

		BootstrapLogger.Log($"{nameof(FileLogger)}: [ERROR] An exception occurred while writing to the log file: {ex.Message}.");

		if (_options.AdditionalLogger is not null)
			_options.AdditionalLogger.LogError(new EventId(530, "FileLoggingFailure"), ex, "File logging disabled after failing to write to '{LogFilePath}': {ExceptionMessage}.", LogFilePath, ex.Message);
		else
			Console.Error.WriteLine($"File logging disabled after failing to write to '{LogFilePath}': {ex.Message}.");
	}

	public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
	{
		// We skip logging for any log level higher (numerically) than the configured log level
		if (!IsEnabled(logLevel) || Volatile.Read(ref _disposed) == 1)
			return;

		var logLine = LogFormatter.Format(logLevel, eventId, state, exception, formatter);

		if (exception is not null)
			logLine = $"{logLine}{Environment.NewLine}{exception}";

		_logQueue.Enqueue((logLine, null));

		// Checked after enqueueing: if the process starts exiting in between, the exit handler writes this entry.
		if (_exiting)
			FlushWhileExiting();
		else
			SignalWritingTask();
	}

	private void SignalWritingTask()
	{
		try
		{
			_logSemaphore.Release();
		}
		catch (ObjectDisposedException)
		{
			// Lost a race with Dispose; the entry is dropped.
		}
	}

	public bool IsEnabled(LogLevel logLevel) => FileLoggingEnabled && !_writingFailed && _options.LogLevel <= logLevel;

	public IDisposable BeginScope<TState>(TState state) where TState : notnull => _scopeProvider.Push(state);

	public string? LogFilePath { get; }

	public Task WritingTask { get; }

	public void Dispose()
	{
		if (!BeginDispose())
			return;

		try
		{
			// Wait for the writing task to complete with a timeout to prevent hanging
			if (!WritingTask.Wait(WritingTaskTimeout))
			{
				DisposeAfterWritingCompletes();
				return;
			}
		}
		catch (Exception ex)
		{
			// Not expected, as the writing task handles its own failures, but disposal must not throw.
			BootstrapLogger.Log($"{nameof(FileLogger)}: [ERROR] The writing task failed: {ex.GetBaseException().Message}.");
		}

		DisposeResources();
	}

	public async ValueTask DisposeAsync()
	{
		if (!BeginDispose())
			return;

		try
		{
			// Wait for the writing task to complete with a timeout to prevent hanging
			await WritingTask.WaitAsync(WritingTaskTimeout).ConfigureAwait(false);
		}
		catch (TimeoutException)
		{
			DisposeAfterWritingCompletes();
			return;
		}
		catch (Exception ex)
		{
			// Not expected, as the writing task handles its own failures, but disposal must not throw.
			BootstrapLogger.Log($"{nameof(FileLogger)}: [ERROR] The writing task failed: {ex.Message}.");
		}

		// Synchronous disposal is sufficient: AutoFlush means nothing remains buffered by this point.
		DisposeResources();
	}

	// Returns false if already disposed. Otherwise stops the writing task, which writes what is still queued as it exits.
	private bool BeginDispose()
	{
		if (Interlocked.Exchange(ref _disposed, 1) != 0)
			return false;

		UnsubscribeProcessExit();

		if (_exiting)
			FlushWhileExiting();

		_cancellationTokenSource.Cancel();
		_logSemaphore.Release();

		return true;
	}

	private TimeSpan WritingTaskTimeout => _exiting ? ExitTimeRemaining : _disposeTimeout;

	private void DisposeAfterWritingCompletes() =>
		// Schedule cleanup even if the writing task completed just as the timeout elapsed.
		_ = WritingTask.ContinueWith(_ => DisposeResources(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

	private void DisposeResources()
	{
		try
		{
			_streamWriter.Dispose();
		}
		catch (Exception ex)
		{
			BootstrapLogger.Log($"{nameof(FileLogger)}: [ERROR] An exception occurred while disposing the file logger: {ex.Message}.");
		}
		finally
		{
			_logSemaphore.Dispose();
			_cancellationTokenSource.Dispose();
		}
	}
}
