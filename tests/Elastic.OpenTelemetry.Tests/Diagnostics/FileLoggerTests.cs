// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Text;
using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Diagnostics;

namespace Elastic.OpenTelemetry.Tests;

public class FileLoggerTests : IDisposable
{
	private readonly FileLogger _logger;

	public FileLoggerTests()
	{
		// Use a path with illegal characters to force FileStream creation to fail.
		// This ensures the catch block in the FileLogger constructor runs,
		// setting _fileLoggingEnabled = false.
		var options = new ElasticOpenTelemetryOptions
		{
			LogDirectory = Path.Combine(Path.GetTempPath(), "edot-test-\0-invalid"),
			LogLevel = LogLevel.Information,
			LogTargets = LogTargets.File
		};
		var compositeOptions = new CompositeElasticOpenTelemetryOptions(options);
		_logger = new FileLogger(compositeOptions);
	}

	public void Dispose() => _logger.Dispose();

	[Fact]
	public void FileLoggingEnabled_RemainsFalse_AfterInitializationFailure() => Assert.False(_logger.FileLoggingEnabled);

	[Fact]
	public void IsEnabled_RemainsFalse_AfterInitializationFailure()
	{
		// Call IsEnabled multiple times to verify re-evaluation doesn't flip it back to true
		Assert.False(_logger.IsEnabled(LogLevel.Information));
		Assert.False(_logger.IsEnabled(LogLevel.Information));
		Assert.False(_logger.IsEnabled(LogLevel.Critical));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Dispose_FlushesAllQueuedEntries(bool disposeAsync)
	{
		const int entryCount = 1000;

		var logDirectory = CreateLogDirectoryPath();

		try
		{
			var logger = new FileLogger(CreateOptions(logDirectory));
			Assert.True(logger.FileLoggingEnabled);

			for (var i = 0; i < entryCount; i++)
				logger.Log(LogLevel.Information, default, $"[entry-{i:D4}]", null, (s, _) => s);

			await DisposeLoggerAsync(logger, disposeAsync);

			var contents = File.ReadAllText(logger.LogFilePath!);

			var missing = Enumerable.Range(0, entryCount)
				.Where(i => !contents.Contains($"[entry-{i:D4}]"))
				.ToList();

			Assert.Empty(missing);
		}
		finally
		{
			DeleteDirectory(logDirectory);
		}
	}

	[Fact]
	public void ProcessExit_FlushesAllQueuedEntries()
	{
		const int entryCount = 1000;

		var logDirectory = CreateLogDirectoryPath();
		var logger = new FileLogger(CreateOptions(logDirectory));

		try
		{
			Assert.True(logger.FileLoggingEnabled);

			for (var i = 0; i < entryCount; i++)
				logger.Log(LogLevel.Information, default, $"[entry-{i:D4}]", null, (s, _) => s);

			// Simulates the process exiting without anything having disposed the logger.
			logger.OnProcessExit(null, EventArgs.Empty);

			var contents = ReadLogFile(logger);

			var missing = Enumerable.Range(0, entryCount)
				.Where(i => !contents.Contains($"[entry-{i:D4}]"))
				.ToList();

			Assert.Empty(missing);
		}
		finally
		{
			logger.Dispose();
			DeleteDirectory(logDirectory);
		}
	}

	[Fact]
	public void Log_AfterProcessExit_IsWritten()
	{
		var logDirectory = CreateLogDirectoryPath();
		var logger = new FileLogger(CreateOptions(logDirectory));

		try
		{
			Assert.True(logger.FileLoggingEnabled);

			logger.OnProcessExit(null, EventArgs.Empty);

			// Other ProcessExit handlers, such as the one that disposes the OpenTelemetry providers, run after ours and may log.
			logger.Log(LogLevel.Information, default, "[after-exit]", null, (s, _) => s);

			Assert.Contains("[after-exit]", ReadLogFile(logger));
		}
		finally
		{
			logger.Dispose();
			DeleteDirectory(logDirectory);
		}
	}

	[Fact]
	public void Log_AfterProcessExit_PreservesOrderWithQueuedEntries()
	{
		const int entryCount = 100;

		var logDirectory = CreateLogDirectoryPath();
		var logger = new FileLogger(CreateOptions(logDirectory));

		try
		{
			Assert.True(logger.FileLoggingEnabled);

			for (var i = 0; i < entryCount; i++)
				logger.Log(LogLevel.Information, default, $"[entry-{i:D4}]", null, (s, _) => s);

			logger.OnProcessExit(null, EventArgs.Empty);

			for (var i = entryCount; i < entryCount * 2; i++)
				logger.Log(LogLevel.Information, default, $"[entry-{i:D4}]", null, (s, _) => s);

			var contents = ReadLogFile(logger);

			var positions = Enumerable.Range(0, entryCount * 2)
				.Select(i => contents.IndexOf($"[entry-{i:D4}]", StringComparison.Ordinal))
				.ToList();

			Assert.DoesNotContain(-1, positions);
			Assert.Equal(positions.Order(), positions);
		}
		finally
		{
			logger.Dispose();
			DeleteDirectory(logDirectory);
		}
	}

	[Fact]
	public async Task ProcessExit_WhenLastWriteIsInFlight_WaitsForWrite()
	{
		var logDirectory = CreateLogDirectoryPath();
		using var stream = new BlockingFlushStream();
		var logger = new FileLogger(CreateOptions(logDirectory), TimeSpan.FromSeconds(30), _ => stream);
		Task? processExit = null;

		try
		{
			Assert.True(logger.FileLoggingEnabled);

			stream.BlockWrites();
			logger.Log(LogLevel.Information, default, "last entry", null, (s, _) => s);
			await stream.WriteStarted.WaitAsync(TimeSpan.FromSeconds(10));

			var processExitStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			processExit = Task.Run(() =>
			{
				processExitStarted.SetResult();
				logger.OnProcessExit(null, EventArgs.Empty);
			});
			await processExitStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

			Assert.NotSame(processExit, await Task.WhenAny(processExit, Task.Delay(100)));

			stream.AllowWrites();
			await processExit.WaitAsync(TimeSpan.FromSeconds(2));
			Assert.Contains("last entry", Encoding.UTF8.GetString(stream.ToArray()));
		}
		finally
		{
			stream.AllowWrites();
			if (processExit is not null)
				await processExit.WaitAsync(TimeSpan.FromSeconds(10));
			await logger.DisposeAsync();
			await stream.Disposed.WaitAsync(TimeSpan.FromSeconds(10));
			DeleteDirectory(logDirectory);
		}
	}

	[Fact]
	public async Task Log_AfterProcessExit_WhenWriteStalls_DoesNotBlock()
	{
		var logDirectory = CreateLogDirectoryPath();
		using var stream = new BlockingFlushStream();
		var logger = new FileLogger(CreateOptions(logDirectory), TimeSpan.FromSeconds(30), _ => stream);
		Task? log = null;

		try
		{
			Assert.True(logger.FileLoggingEnabled);

			logger.OnProcessExit(null, EventArgs.Empty);
			stream.BlockWrites();

			log = Task.Run(() => logger.Log(LogLevel.Information, default, "after exit", null, (s, _) => s));
			await stream.WriteStarted.WaitAsync(TimeSpan.FromSeconds(10));
			await log.WaitAsync(TimeSpan.FromSeconds(2));

			Assert.False(stream.Disposed.IsCompleted);
		}
		finally
		{
			stream.AllowWrites();
			if (log is not null)
				await log.WaitAsync(TimeSpan.FromSeconds(10));
			await logger.DisposeAsync();
			await stream.Disposed.WaitAsync(TimeSpan.FromSeconds(10));
			DeleteDirectory(logDirectory);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ProcessExit_WhenWriterIsStalled_SharesBudgetWithLaterLogsAndDispose(bool disposeAsync)
	{
		var logDirectory = CreateLogDirectoryPath();
		using var stream = new BlockingFlushStream();
		var logger = new FileLogger(CreateOptions(logDirectory), TimeSpan.FromSeconds(30), _ => stream);
		Task? processExit = null;

		try
		{
			Assert.True(logger.FileLoggingEnabled);

			stream.BlockWrites();
			logger.Log(LogLevel.Information, default, "stalled entry", null, (s, _) => s);
			await stream.WriteStarted.WaitAsync(TimeSpan.FromSeconds(10));

			// Queued behind the stalled write, so the exit handler has something to write.
			logger.Log(LogLevel.Information, default, "queued entry", null, (s, _) => s);

			// On .NET Framework, all ProcessExit handlers share a budget of about 2 seconds. A handler that runs past it
			// kills the process, so the handlers after ours (including the final telemetry flush) never run. Those later
			// handlers may also log, which must not block either, even when they log several entries.
			processExit = Task.Run(async () =>
			{
				logger.OnProcessExit(null, EventArgs.Empty);

				for (var i = 0; i < 5; i++)
					logger.Log(LogLevel.Information, default, $"after exit {i}", null, (s, _) => s);

				await DisposeLoggerAsync(logger, disposeAsync);
			});

			await processExit.WaitAsync(TimeSpan.FromSeconds(2));
			Assert.False(stream.Disposed.IsCompleted);

			// Entries that could not be written in time are left to the writing task, which writes them if the process lives.
			stream.AllowWrites();
			await logger.WritingTask.WaitAsync(TimeSpan.FromSeconds(10));

			var contents = Encoding.UTF8.GetString(stream.ToArray());
			Assert.Contains("queued entry", contents);
			Assert.Contains("after exit 4", contents);
		}
		finally
		{
			stream.AllowWrites();
			if (processExit is not null)
				await processExit.WaitAsync(TimeSpan.FromSeconds(10));
			await logger.DisposeAsync();
			await logger.WritingTask.WaitAsync(TimeSpan.FromSeconds(10));
			DeleteDirectory(logDirectory);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Dispose_AfterProcessExit_WritesQueuedEntriesAndCanBeRepeated(bool disposeAsync)
	{
		var logDirectory = CreateLogDirectoryPath();
		var logger = new FileLogger(CreateOptions(logDirectory));

		try
		{
			Assert.True(logger.FileLoggingEnabled);

			logger.OnProcessExit(null, EventArgs.Empty);
			logger.Log(LogLevel.Information, default, "[after-exit]", null, (s, _) => s);

			var exception = await Record.ExceptionAsync(async () =>
			{
				await DisposeLoggerAsync(logger, disposeAsync);
				await DisposeLoggerAsync(logger, disposeAsync);
				logger.Log(LogLevel.Information, default, "[after-dispose]", null, (s, _) => s);
			});

			Assert.Null(exception);

			var contents = ReadLogFile(logger);
			Assert.Contains("[after-exit]", contents);
			Assert.DoesNotContain("[after-dispose]", contents);
		}
		finally
		{
			DeleteDirectory(logDirectory);
		}
	}

	[Fact]
	public async Task Dispose_ConcurrentWithProcessExit_WritesAllEntries()
	{
		const int entryCount = 1000;

		var logDirectory = CreateLogDirectoryPath();
		var logger = new FileLogger(CreateOptions(logDirectory));

		try
		{
			Assert.True(logger.FileLoggingEnabled);

			for (var i = 0; i < entryCount; i++)
				logger.Log(LogLevel.Information, default, $"[entry-{i:D4}]", null, (s, _) => s);

			// For example, the host disposing the logger on the main thread while ProcessExit is raised.
			var exception = await Record.ExceptionAsync(() => Task.WhenAll(
				Task.Run(logger.Dispose),
				Task.Run(() => logger.OnProcessExit(null, EventArgs.Empty))));

			Assert.Null(exception);

			// If Dispose timed out waiting, the writing task may still be writing the last entries.
			await logger.WritingTask.WaitAsync(TimeSpan.FromSeconds(10));

			var contents = ReadLogFile(logger);

			var missing = Enumerable.Range(0, entryCount)
				.Where(i => !contents.Contains($"[entry-{i:D4}]"))
				.ToList();

			Assert.Empty(missing);
		}
		finally
		{
			DeleteDirectory(logDirectory);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ProcessExit_WhenDisposeHasQueuedStop_ReturnsWhenWriterCompletes(bool disposeAsync)
	{
		var logDirectory = CreateLogDirectoryPath();
		using var stream = new BlockingFlushStream();
		var logger = new FileLogger(CreateOptions(logDirectory), TimeSpan.Zero, _ => stream);
		Exception? processExitException = null;
		var processExit = new Thread(() =>
		{
			try
			{
				logger.OnProcessExit(null, EventArgs.Empty);
			}
			catch (Exception exception)
			{
				processExitException = exception;
			}
		})
		{
			IsBackground = true
		};

		try
		{
			Assert.True(logger.FileLoggingEnabled);

			stream.BlockWrites();
			logger.Log(LogLevel.Information, default, "last entry", null, (s, _) => s);
			await stream.WriteStarted.WaitAsync(TimeSpan.FromSeconds(10));

			// Queue the stop marker while the writer is blocked. An already-dispatched exit callback can still run.
			await DisposeLoggerAsync(logger, disposeAsync);
			processExit.Start();

			// Keep the writer blocked until the exit callback is waiting on its flush marker, behind the stop marker.
			Assert.True(SpinWait.SpinUntil(
				() => !processExit.IsAlive || (processExit.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0,
				TimeSpan.FromSeconds(10)));
			Assert.True(processExit.IsAlive);

			stream.AllowWrites();
			Assert.True(processExit.Join(TimeSpan.FromMilliseconds(250)),
				"ProcessExit should return when the writer finishes, without exhausting its 500 ms budget.");
			Assert.Null(processExitException);
			await logger.WritingTask.WaitAsync(TimeSpan.FromSeconds(10));
			Assert.Contains("last entry", Encoding.UTF8.GetString(stream.ToArray()));
		}
		finally
		{
			stream.AllowWrites();
			if (processExit.IsAlive)
				processExit.Join(TimeSpan.FromSeconds(10));
			await logger.DisposeAsync();
			await logger.WritingTask.WaitAsync(TimeSpan.FromSeconds(10));
			DeleteDirectory(logDirectory);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Dispose_WhenWriteTimesOut_DefersCleanupUntilWritingCompletes(bool disposeAsync)
	{
		var logDirectory = CreateLogDirectoryPath();
		using var stream = new BlockingFlushStream();
		var logger = new FileLogger(CreateOptions(logDirectory), TimeSpan.FromMilliseconds(100), _ => stream);

		try
		{
			Assert.True(logger.FileLoggingEnabled);

			stream.BlockWrites();
			logger.Log(LogLevel.Information, default, "first entry", null, (s, _) => s);
			logger.Log(LogLevel.Information, default, "second entry", null, (s, _) => s);
			await stream.WriteStarted.WaitAsync(TimeSpan.FromSeconds(10));

			// Dispose returns once the timeout elapses, but must not dispose the stream under the in-flight write.
			await DisposeLoggerAsync(logger, disposeAsync);
			Assert.False(stream.Disposed.IsCompleted);

			stream.AllowWrites();
			await stream.Disposed.WaitAsync(TimeSpan.FromSeconds(10));

			var contents = Encoding.UTF8.GetString(stream.ToArray());
			Assert.Contains("first entry", contents);
			Assert.Contains("second entry", contents);
		}
		finally
		{
			stream.AllowWrites();
			await logger.DisposeAsync();
			DeleteDirectory(logDirectory);
		}
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(true, false)]
	[InlineData(false, true)]
	[InlineData(true, true)]
	public async Task Dispose_WhenCleanupStalls_ReturnsWithinTimeout(bool disposeAsync, bool processExit)
	{
		var logDirectory = CreateLogDirectoryPath();
		using var stream = new BlockingFlushStream();
		var logger = new FileLogger(CreateOptions(logDirectory), TimeSpan.FromMilliseconds(100), _ => stream);
		Task? dispose = null;

		try
		{
			Assert.True(logger.FileLoggingEnabled);

			if (processExit)
				logger.OnProcessExit(null, EventArgs.Empty);

			// No entries are queued: the next flush is StreamWriter.Dispose, even with AutoFlush enabled.
			stream.BlockWrites();
			dispose = Task.Run(() => DisposeLoggerAsync(logger, disposeAsync));
			await stream.WriteStarted.WaitAsync(TimeSpan.FromSeconds(10));
			await dispose.WaitAsync(TimeSpan.FromSeconds(2));

			Assert.False(stream.Disposed.IsCompleted);

			stream.AllowWrites();
			await logger.WritingTask.WaitAsync(TimeSpan.FromSeconds(10));
			Assert.True(stream.Disposed.IsCompleted);
		}
		finally
		{
			stream.AllowWrites();
			if (dispose is not null)
				await dispose.WaitAsync(TimeSpan.FromSeconds(10));
			await logger.DisposeAsync();
			await logger.WritingTask.WaitAsync(TimeSpan.FromSeconds(10));
			DeleteDirectory(logDirectory);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Log_WhenWriteFails_DisablesLoggingAndDisposesCleanly(bool disposeAsync)
	{
		var logDirectory = CreateLogDirectoryPath();
		using var stream = new FailingFlushStream();
		var logger = new FileLogger(CreateOptions(logDirectory), TimeSpan.FromSeconds(10), _ => stream);

		try
		{
			Assert.True(logger.IsEnabled(LogLevel.Information));

			stream.FailWrites();
			logger.Log(LogLevel.Information, default, "entry", null, (s, _) => s);

			// The writing task handles the failure itself and exits, rather than faulting.
			await logger.WritingTask.WaitAsync(TimeSpan.FromSeconds(10));
			Assert.False(logger.IsEnabled(LogLevel.Information));

			var exception = await Record.ExceptionAsync(() => DisposeLoggerAsync(logger, disposeAsync));

			Assert.Null(exception);
			Assert.False(stream.CanWrite);
		}
		finally
		{
			await logger.DisposeAsync();
			DeleteDirectory(logDirectory);
		}
	}

	[Fact]
	public void Constructor_WhenHeaderWriteFails_DisablesLoggingAndReleasesResources()
	{
		var logDirectory = CreateLogDirectoryPath();
		using var stream = new FailingFlushStream();
		stream.FailWrites();
		var logger = new FileLogger(CreateOptions(logDirectory), TimeSpan.FromSeconds(10), _ => stream);

		try
		{
			Assert.False(logger.FileLoggingEnabled);

			// Nothing signals or stops the writer once file logging is disabled, so it must not have been started.
			Assert.True(logger.WritingTask.IsCompleted);
			Assert.False(stream.CanWrite);
		}
		finally
		{
			logger.Dispose();
			DeleteDirectory(logDirectory);
		}
	}

	[Fact]
	public async Task Constructor_WhenEnabledAnnouncementFails_KeepsLoggingAndDisposesCleanly()
	{
		var logDirectory = CreateLogDirectoryPath();
		using var stream = new MemoryStream();
		var options = CreateOptions(logDirectory);
		options.AdditionalLogger = new ThrowingAnnouncementLogger();
		var logger = new FileLogger(options, TimeSpan.FromSeconds(10), _ => stream);

		try
		{
			Assert.True(logger.IsEnabled(LogLevel.Information));

			logger.Log(LogLevel.Information, default, "[entry]", null, (s, _) => s);
			await logger.DisposeAsync();
			await logger.WritingTask.WaitAsync(TimeSpan.FromSeconds(10));

			Assert.Contains("[entry]", Encoding.UTF8.GetString(stream.ToArray()));
			Assert.False(stream.CanWrite);
		}
		finally
		{
			await logger.DisposeAsync();
			DeleteDirectory(logDirectory);
		}
	}

	[Fact]
	public void Log_AfterDispose_DoesNotThrow()
	{
		var logDirectory = CreateLogDirectoryPath();

		try
		{
			var logger = new FileLogger(CreateOptions(logDirectory));
			Assert.True(logger.FileLoggingEnabled);

			logger.Dispose();

			var exception = Record.Exception(() => logger.Log(LogLevel.Information, default, "after dispose", null, (s, _) => s));

			Assert.Null(exception);
		}
		finally
		{
			DeleteDirectory(logDirectory);
		}
	}

	private static string CreateLogDirectoryPath() => Path.Combine(Path.GetTempPath(), $"edot-test-{Guid.NewGuid():N}");

	private static CompositeElasticOpenTelemetryOptions CreateOptions(string logDirectory) =>
		new(new ElasticOpenTelemetryOptions
		{
			LogDirectory = logDirectory,
			LogLevel = LogLevel.Information,
			LogTargets = LogTargets.File
		});

	private static async Task DisposeLoggerAsync(FileLogger logger, bool disposeAsync)
	{
		if (disposeAsync)
			await logger.DisposeAsync();
		else
			logger.Dispose();
	}

	private static void DeleteDirectory(string logDirectory)
	{
		if (Directory.Exists(logDirectory))
			Directory.Delete(logDirectory, recursive: true);
	}

	// The logger may still hold the file open for writing, so share write access.
	private static string ReadLogFile(FileLogger logger)
	{
		using var stream = new FileStream(logger.LogFilePath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
		using var reader = new StreamReader(stream);
		return reader.ReadToEnd();
	}

	private sealed class ThrowingAnnouncementLogger : ILogger
	{
		public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

		public bool IsEnabled(LogLevel logLevel) => true;

		public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
		{
			if (logLevel == LogLevel.Information)
				throw new IOException("Simulated enabled-announcement failure.");
		}
	}

	// Stalls writes made after BlockWrites until AllowWrites. The logger flushes after every entry (AutoFlush), so blocking
	// both flush paths stalls the writer whether it writes synchronously or asynchronously. The constructor flushes the
	// header synchronously, so blocking starts only when the test asks for it.
	private sealed class BlockingFlushStream : MemoryStream
	{
		private readonly TaskCompletionSource _writeStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private readonly TaskCompletionSource _allowWrites = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private readonly TaskCompletionSource _disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private volatile bool _blockWrites;

		public Task WriteStarted => _writeStarted.Task;
		public Task Disposed => _disposed.Task;

		public void BlockWrites() => _blockWrites = true;

		public void AllowWrites() => _allowWrites.TrySetResult();

		public override void Flush()
		{
			if (_blockWrites)
			{
				_writeStarted.TrySetResult();
				_allowWrites.Task.Wait();
			}

			base.Flush();
		}

		public override async Task FlushAsync(CancellationToken cancellationToken)
		{
			if (_blockWrites)
			{
				_writeStarted.TrySetResult();
				await _allowWrites.Task.WaitAsync(cancellationToken);
			}

			await base.FlushAsync(cancellationToken);
		}

		protected override void Dispose(bool disposing)
		{
			base.Dispose(disposing);
			_disposed.TrySetResult();
		}
	}

	// Simulates an I/O failure (e.g. disk full) on writes made after FailWrites, whether synchronous or asynchronous.
	private sealed class FailingFlushStream : MemoryStream
	{
		private volatile bool _failWrites;

		public void FailWrites() => _failWrites = true;

		public override void Flush()
		{
			if (_failWrites)
				throw new IOException("Simulated write failure.");

			base.Flush();
		}

		public override Task FlushAsync(CancellationToken cancellationToken) =>
			_failWrites ? Task.FromException(new IOException("Simulated write failure.")) : base.FlushAsync(cancellationToken);
	}
}
