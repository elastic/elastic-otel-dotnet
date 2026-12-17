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

	// A null entry with a completion is a flush marker; with neither, it is the stop marker.
	private readonly ConcurrentQueue<(string? LogEntry, TaskCompletionSource<bool>? Completion)> _logQueue = new();
	private readonly SemaphoreSlim _logSemaphore = new(0);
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
		{
			_logSemaphore.Dispose();
			return;
		}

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

			// Flush the header before handing ownership of the stream to the writer.
			_streamWriter.AutoFlush = true;

			// Entries are written by a background task, so a short-lived process (for example a native AOT console app) can
			// exit with entries still queued. Nothing else is guaranteed to dispose this logger before exit, so wait for
			// queued and subsequent entries to be written, within a shared shutdown budget.
			_processExitHandler = OnProcessExit;
			AppDomain.CurrentDomain.ProcessExit += _processExitHandler;

			// Start last: from here on, only this dedicated thread writes to or disposes the stream.
			// It does not depend on the thread pool, including while later ProcessExit handlers log.
			WritingTask = Task.Factory.StartNew(WriteQueuedEntries, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
		}
		catch (Exception ex)
		{
			UnsubscribeProcessExit();
			_fileLoggingEnabled = false;
			_logSemaphore.Dispose();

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

			return;
		}

		try
		{
			if (options.AdditionalLogger is not null)
				options.AdditionalLogger.LogInformation("File logging for EDOT .NET enabled. Logs are being written to '{LogFilePath}'.", LogFilePath);
			else
				Console.Out.WriteLine($"File logging for EDOT .NET enabled. Logs are being written to '{LogFilePath}'.");
		}
		catch (Exception ex)
		{
			// Reporting must not turn successful initialization into an abandoned writer.
			BootstrapLogger.Log($"{nameof(FileLogger)}: [ERROR] Failed to announce file logging: {ex.Message}.");
		}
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

		if (ExitTimeRemaining > TimeSpan.Zero)
		{
			// Only the writing task touches the stream. A queued marker also waits for an entry already dequeued
			// by that task, without allowing a stalled write to block the process-exit thread indefinitely.
			// Complete synchronously: on .NET Framework, asynchronous continuations would queue to the thread pool,
			// so a starved pool would hold this thread for the whole time remaining.
			var completion = new TaskCompletionSource<bool>();
			_logQueue.Enqueue((null, completion));
			SignalWritingTask();
			// Concurrent disposal can stop the writer before it reaches this flush marker.
			WaitWhileExiting(Task.WhenAny(completion.Task, WritingTask));
		}
		else
		{
			SignalWritingTask();
		}
	}

	private TimeSpan ExitTimeRemaining => TimeSpan.FromTicks(Math.Max(0, Interlocked.Read(ref _exitTimeRemainingTicks)));

	private void WaitWhileExiting(Task task)
	{
		var timeRemaining = ExitTimeRemaining;
		if (timeRemaining <= TimeSpan.Zero)
			return;

		var stopwatch = Stopwatch.StartNew();
		try
		{
			task.Wait(timeRemaining);
		}
		finally
		{
			Interlocked.Add(ref _exitTimeRemainingTicks, -stopwatch.Elapsed.Ticks);
		}
	}

	private void UnsubscribeProcessExit()
	{
		var handler = Interlocked.Exchange(ref _processExitHandler, null);
		if (handler is not null)
			AppDomain.CurrentDomain.ProcessExit -= handler;
	}

	private void WriteQueuedEntries()
	{
		try
		{
			while (true)
			{
				_logSemaphore.Wait();

				if (!DrainQueue())
					return;
			}
		}
		finally
		{
			// Cleanup can also block on I/O. Keep it on the writer, inside the caller's bounded wait.
			DisposeResources();
		}
	}

	// Returns false at the stop marker or after a write failure.
	private bool DrainQueue()
	{
		while (_logQueue.TryDequeue(out var entry))
		{
			try
			{
				if (entry.LogEntry is not null)
					_streamWriter.WriteLine(entry.LogEntry);
				else if (entry.Completion is not null)
					entry.Completion.TrySetResult(true);
				else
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
			if (_exiting)
				WaitWhileExiting(WritingTask);
			else
				WritingTask.Wait(_disposeTimeout);
		}
		catch (Exception ex)
		{
			// Not expected, as the writing task handles its own failures, but disposal must not throw.
			BootstrapLogger.Log($"{nameof(FileLogger)}: [ERROR] The writing task failed: {ex.GetBaseException().Message}.");
		}
	}

	public async ValueTask DisposeAsync()
	{
		if (!BeginDispose())
			return;

		try
		{
			// Exit waits must not need a thread-pool continuation on .NET Framework.
			if (_exiting)
				WaitWhileExiting(WritingTask);
			else
				await WritingTask.WaitAsync(_disposeTimeout).ConfigureAwait(false);
		}
		catch (TimeoutException)
		{
			// The writer still owns cleanup after the caller stops waiting.
		}
		catch (Exception ex)
		{
			// Not expected, as the writing task handles its own failures, but disposal must not throw.
			BootstrapLogger.Log($"{nameof(FileLogger)}: [ERROR] The writing task failed: {ex.Message}.");
		}
	}

	// Returns false if already disposed. The stop marker follows all entries already queued.
	private bool BeginDispose()
	{
		if (Interlocked.Exchange(ref _disposed, 1) != 0)
			return false;

		UnsubscribeProcessExit();

		if (!WritingTask.IsCompleted)
		{
			_logQueue.Enqueue((null, null));
			SignalWritingTask();
		}

		return true;
	}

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
			UnsubscribeProcessExit();
			_logSemaphore.Dispose();
		}
	}
}
