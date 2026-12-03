// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Collections.Concurrent;
using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Core;
using Microsoft.Extensions.Logging;

namespace Elastic.OpenTelemetry.Diagnostics;

/// <summary>
/// A composite logger for use inside the distribution which logs to the <see cref="FileLogger"/>
/// and optionally an additional <see cref="ILogger"/>.
/// </summary>
/// <remarks>
/// Supports a two-phase lifecycle: deferred mode (queues entries before config is finalized)
/// and active mode (creates sub-loggers, drains queue, normal operation).
/// When options are available and no OpAmp endpoint is configured, the logger activates immediately —
/// no deferral overhead is incurred. When an OpAmp endpoint is configured (central config may update the
/// options instance in place) or options are not yet available, the logger defers until
/// <see cref="Activate"/> is called. If the safety timer fires before activation and options
/// are available, the logger activates with the current state of those options (which may
/// already reflect central config mutations). If the safety timer fires while a bootstrap flow is in
/// progress (see <see cref="EnterBootstrap"/>), activation is deferred until that flow completes.
/// If disposed, triggers disposal of the <see cref="FileLogger"/>.
/// </remarks>
internal sealed class CompositeLogger : IDisposable, IAsyncDisposable, ILogger
{
	public const string LogCategory = "Elastic.OpenTelemetry";

	internal Guid InstanceId { get; } = Guid.NewGuid();

	private FileLogger? _fileLogger;
	private StandardOutLogger? _consoleLogger;
	private ILogger? _additionalLogger;
	// Not guarded by Interlocked — used only as a best-effort fast-exit check in Log(),
	// not as a dispose-once gate. Torn reads are harmless: the worst case is one extra
	// log entry slipping through during teardown.
	private bool _isDisposed;

	// Deferred mode infrastructure
	private ConcurrentQueue<DeferredLogEntry>? _deferredQueue;
	private System.Timers.Timer? _safetyTimer;

	// Once assigned, never cleared: besides supplying the safety timer fallback, it identifies the
	// bootstrap flow that owns this instance, which RetirePreActivationInstance() matches on even
	// after (or while) the instance is activated.
	private volatile CompositeElasticOpenTelemetryOptions? _options;

	// Per-instance lock guarding the deferred-to-active handoff.
	// Both Log() and Activate() acquire this to make the queue snapshot + enqueue
	// atomic with the queue capture + null transition, preventing late enqueues
	// into a stale queue that no consumer will ever drain.
	private readonly Lock _activationLock = new();

	// Tracks whether Activate() has been claimed by a thread. 0 = pending, 1 = claimed.
	// Interlocked.CompareExchange atomically swaps 0→1 and returns the old value, so only
	// the thread that sees 0 returned proceeds with activation — all others exit early.
	// This is separate from _activationLock: the CAS guarantees a single winner, while
	// the lock serialises the Log/Activate handoff so Log() never sees _deferredQueue=null
	// before sub-loggers are fully assigned.
	private int _activationState;

	// Set to 1 only when Activate() successfully transitions a deferred-mode logger to active
	// (i.e. the CAS on _activationState succeeds). Active-mode loggers have _activationState=1
	// from the constructor but never go through the CAS-success path, so this stays 0.
	// IsCompatible() uses this flag rather than _activationState so that active-mode loggers
	// stored in PreActivationInstance remain shareable across GetOrCreate() calls until they are
	// cleared, preventing multiple FileLogger instances from racing to open the same log file.
	// Set before _activationLock is acquired, so it only governs sharing — never retirement.
	private int _activatedViaActivateMethod;

	// Guarded by StaticLock. Retirement owns the deferred queue as soon as it removes the singleton,
	// even if it is still waiting for an in-flight activation to release _activationLock.
	private bool _retirementClaimed;

	// Number of bootstrap flows currently creating components with this logger. While non-zero,
	// the safety timer must not activate: bootstrap may still be waiting for central config, and
	// activating early would create sub-loggers (notably FileLogger, which decides whether to open
	// a log file at construction) and drain the deferred queue using the local log level.
	private int _bootstrapDepth;

	// Set to 1 when the safety timer fires while bootstrap is in progress. The final ExitBootstrap
	// call consumes this flag and runs the deferred safety timer logic. Paired with _bootstrapDepth
	// using full-fence Interlocked operations so at least one side always observes the other.
	private int _safetyTimerDeferred;

	// Static singleton for pre-activation sharing
	private static CompositeLogger? PreActivationInstance;
	private static readonly Lock StaticLock = new();

	/// <summary>
	/// Indicates whether file logging is enabled, based on the presence and state of the FileLogger.
	/// </summary>
	public bool LogFileEnabled => _fileLogger?.FileLoggingEnabled ?? false;

	/// <summary>
	/// Gets the file path of the log file used by the FileLogger, or an empty string if the FileLogger is not initialized.
	/// </summary>
	public string LogFilePath => _fileLogger?.LogFilePath ?? string.Empty;

	/// <summary>
	/// Creates a logger whose mode is determined by the provided options:
	/// <list type="bullet">
	///   <item>If options are provided and no OpAmp endpoint is configured, sub-loggers are created immediately (active mode).</item>
	///   <item>If an OpAmp endpoint is configured (central config may arrive), the logger defers (queues entries)
	///     until <see cref="Activate"/> is called with final config. The options reference is retained so the safety
	///     timer can activate with whatever state the options have at that point (including any central config mutations
	///     applied in place).</item>
	///   <item>If no options are provided, the logger defers. If the safety timer fires and no options have been
	///     provided via a subsequent <see cref="GetOrCreate"/> call, queued entries are discarded.</item>
	/// </list>
	/// </summary>
	public CompositeLogger(CompositeElasticOpenTelemetryOptions? options = null)
	{
		_options = options;

		if (options is not null && string.IsNullOrEmpty(options.OpAmpEndpoint))
		{
			// No OpAmp endpoint configured — no central config possible. Activate immediately.
			if (BootstrapLogger.IsEnabled)
			{
				BootstrapLogger.LogWithStackTrace($"{nameof(CompositeLogger)}: Instance '{InstanceId}' created in active mode." +
					$"{Environment.NewLine}    Invoked with `{nameof(CompositeElasticOpenTelemetryOptions)}` instance '{options.InstanceId}'.");
			}

			_fileLogger = new(options);
			_consoleLogger = new(options);
			_additionalLogger = options.AdditionalLogger;

			this.LogDebug("{ClassName} created in active mode.", nameof(CompositeLogger));

			// Mark as already active so any subsequent Activate() call becomes a no-op
			// and does not overwrite (and leak) the loggers we just created.
			_activationState = 1;

			// _deferredQueue stays null — active mode

			return;
		}

		// Either no options yet or OpAmp is enabled — defer until Activate is called
		if (BootstrapLogger.IsEnabled)
		{
			BootstrapLogger.Log($"{nameof(CompositeLogger)}: Instance '{InstanceId}' created in deferred mode." +
				(options is not null ? $" Options '{options.InstanceId}' retained for safety timer fallback." : " No options available."));
		}

		_deferredQueue = new ConcurrentQueue<DeferredLogEntry>();

		_safetyTimer = new System.Timers.Timer(ElasticOpenTelemetry.SafetyTimerMs);
		_safetyTimer.Elapsed += (_, _) => OnSafetyTimerElapsed();
		_safetyTimer.AutoReset = false;
		_safetyTimer.Start();

		this.LogDebug("{ClassName} created in deferred mode.", nameof(CompositeLogger));
	}

	/// <summary>
	/// Safety timer callback. If options are available, activates the logger.
	/// If no options are available, discards the deferred queue.
	/// Extracted as internal method for direct unit testing.
	/// </summary>
	internal void OnSafetyTimerElapsed()
	{
		// Best-effort disposed check — mirrors the guard in Log(). A narrow race where
		// Dispose() sets _isDisposed after this read is harmless: Activate() would create
		// sub-loggers that are immediately unreachable and collected, but no leak persists.
		if (_isDisposed)
			return;

		// Already activated (e.g. a deferred timer run from ExitBootstrap after bootstrap called
		// Activate). Activate has already cleared the singleton and disposed the timer.
		if (Volatile.Read(ref _activationState) != 0)
			return;

		// If bootstrap is in progress, defer to ExitBootstrap rather than activating with options
		// that central config may not have updated yet. The flag is published before reading the
		// depth (Dekker-style), so either we see the bootstrap still running and ExitBootstrap sees
		// our flag, or we see it finished and proceed ourselves. Both sides proceeding is harmless
		// because Activate is idempotent.
		Interlocked.Exchange(ref _safetyTimerDeferred, 1);
		if (Volatile.Read(ref _bootstrapDepth) > 0)
		{
			if (BootstrapLogger.IsEnabled)
				BootstrapLogger.Log($"{nameof(CompositeLogger)}: Safety timer fired during bootstrap. Deferring activation of instance '{InstanceId}' until bootstrap completes.");

			return;
		}
		Interlocked.Exchange(ref _safetyTimerDeferred, 0);

		// If we have options, activate with them. Since options are mutated in place by
		// SetLogLevelFromCentralConfig, they already reflect any central config updates.
		// Capture to a local first: _options is volatile and GetOrCreate() may assign it concurrently.
		var options = _options;
		if (options is not null)
		{
			Activate(options);
			return;
		}

		// No options available at all — discard the queue
		if (BootstrapLogger.IsEnabled)
			BootstrapLogger.Log($"{nameof(CompositeLogger)}: Safety timer fired but no options available. " +
				$"Discarding {_deferredQueue?.Count ?? 0} deferred log entries for instance '{InstanceId}'.");

		using (_activationLock.EnterScope())
		{
			if (_deferredQueue is null)
				return;

			// Null out the queue so IsEnabled and Log treat this instance as inactive.
			// A subsequent Activate(options) call will still proceed correctly because
			// Activate's single-execution guard is now _activationState (via
			// Interlocked.CompareExchange), not _deferredQueue is null.
			_deferredQueue = null;
		}

		using (StaticLock.EnterScope())
		{
			if (ReferenceEquals(PreActivationInstance, this))
				PreActivationInstance = null;
		}

		var elapsed = Interlocked.Exchange(ref _safetyTimer, null);
		if (elapsed is not null)
		{
			elapsed.Stop();
			elapsed.Dispose();
		}
	}

	/// <summary>
	/// Marks the start of a bootstrap flow that will call <see cref="Activate"/> once the final
	/// configuration (including any central config) is known. While a bootstrap is in progress the
	/// safety timer will not activate the logger. Every call must be paired with <see cref="ExitBootstrap"/>.
	/// </summary>
	internal void EnterBootstrap() => Interlocked.Increment(ref _bootstrapDepth);

	/// <summary>
	/// Marks the end of a bootstrap flow. If the safety timer fired while bootstrap was in progress
	/// (for example, bootstrap threw before reaching <see cref="Activate"/>), the deferred safety timer
	/// logic runs now so queued entries are not stranded.
	/// </summary>
	internal void ExitBootstrap()
	{
		if (Interlocked.Decrement(ref _bootstrapDepth) == 0 && Interlocked.Exchange(ref _safetyTimerDeferred, 0) == 1)
			OnSafetyTimerElapsed();
	}

	/// <summary>
	/// Returns the singleton instance, creating it if needed. The logger decides internally
	/// whether to defer based on the options:
	/// <list type="bullet">
	///   <item>If options are available and no OpAmp endpoint is configured, activates immediately (no deferral).</item>
	///   <item>If an OpAmp endpoint is configured (central config may update options in place), defers until <see cref="Activate"/> is called.</item>
	///   <item>If no options are available, defers until <see cref="Activate"/> is called.</item>
	/// </list>
	/// </summary>
	internal static CompositeLogger GetOrCreate(CompositeElasticOpenTelemetryOptions? options = null)
	{
		if (BootstrapLogger.IsEnabled)
			BootstrapLogger.LogWithStackTrace($"{nameof(CompositeLogger)}: {nameof(GetOrCreate)} invoked.");

		// Keep reuse and late-options assignment atomic with retirement's ownership check and removal.
		using (StaticLock.EnterScope())
		{
			var existing = PreActivationInstance;
			if (existing is not null)
			{
				if (IsCompatible(existing, options))
				{
					// If options become available after initial creation, store them so the safety
					// timer can use them as fallback for activation.
					if (options is not null && existing._options is null)
						existing._options = options;

					if (BootstrapLogger.IsEnabled)
						BootstrapLogger.Log($"{nameof(CompositeLogger)}: {nameof(GetOrCreate)} returning existing instance.");

					return existing;
				}

				// Options don't match — this is a concurrent bootstrap flow (e.g., parallel tests).
				// Create an isolated instance that is NOT stored as the singleton.
				if (BootstrapLogger.IsEnabled)
					BootstrapLogger.Log($"{nameof(CompositeLogger)}: {nameof(GetOrCreate)} options mismatch, creating isolated instance.");

				return new CompositeLogger(options);
			}

			if (BootstrapLogger.IsEnabled)
				BootstrapLogger.Log($"{nameof(CompositeLogger)}: {nameof(GetOrCreate)} creating new instance.");

			PreActivationInstance = new CompositeLogger(options);
			return PreActivationInstance;
		}
	}

	/// <summary>
	/// Checks whether the existing singleton can be handed out for the requested options: it must still be
	/// a pre-activation singleton and belong to the same bootstrap flow (see <see cref="BelongsToFlow"/>).
	/// </summary>
	private static bool IsCompatible(CompositeLogger existing, CompositeElasticOpenTelemetryOptions? options)
	{
		// A logger is no longer a pre-activation singleton once Activate() has successfully
		// transitioned it from deferred to active mode. We use _activatedViaActivateMethod
		// rather than _activationState because active-mode loggers set _activationState = 1
		// in their constructor (before being adopted by any Bootstrap call), and excluding
		// them would cause GetOrCreate() to create new CompositeLogger/FileLogger instances
		// for every call in the bootstrap chain, each racing to open the same log file.
		if (existing._isDisposed || Volatile.Read(ref existing._activatedViaActivateMethod) != 0)
			return false;

		return existing.BelongsToFlow(options);
	}

	/// <summary>
	/// Checks whether this instance belongs to the bootstrap flow for <paramref name="options"/>: either side has
	/// no options (same bootstrap flow, options not yet available), or both have the same or equal options.
	/// Independent of activation state, as <c>_options</c> is never cleared once assigned.
	/// </summary>
	private bool BelongsToFlow(CompositeElasticOpenTelemetryOptions? options)
	{
		var ownOptions = _options;

		if (options is null || ownOptions is null)
			return true;

		return ReferenceEquals(ownOptions, options) || ownOptions.Equals(options);
	}

	/// <summary>
	/// Clears the static pre-activation singleton without activating or retiring it.
	/// Used by tests to reset static state between runs.
	/// </summary>
	internal static void ClearPreActivationInstance()
	{
		using (StaticLock.EnterScope())
		{
			PreActivationInstance = null;
		}
	}

	/// <summary>
	/// Called when Bootstrap resolves to existing shared or service-collection components, meaning the
	/// pre-activation logger will not be adopted. When the static singleton belongs to the bootstrap flow
	/// for <paramref name="options"/>, clears it and retires it into <paramref name="adopted"/> so its
	/// safety timer cannot later activate it and create a second file and console logger.
	/// </summary>
	/// <remarks>
	/// Must be called under the bootstrap lock. Components activate their logger under that same lock, and
	/// activation always clears the singleton, so an instance still found here is never owned by components —
	/// even when its own safety timer has started (or finished) activating it.
	/// An instance for other options belongs to a concurrent bootstrap flow, which still holds it and will
	/// adopt it from the singleton when it bootstraps, so it is left in place.
	/// </remarks>
	internal static void RetirePreActivationInstance(CompositeLogger adopted, CompositeElasticOpenTelemetryOptions options)
	{
		CompositeLogger? orphan;

		// Ownership is decided under the same lock as the removal, so GetOrCreate() assigning options to
		// an instance created without them cannot leave it removed from the singleton but not retired.
		using (StaticLock.EnterScope())
		{
			orphan = PreActivationInstance;

			if (orphan is null || !orphan.BelongsToFlow(options))
				return;

			PreActivationInstance = null;

			if (ReferenceEquals(orphan, adopted))
				return;

			orphan._retirementClaimed = true;
		}

		orphan.RetireInto(adopted);
	}

	/// <summary>
	/// Permanently deactivates this instance, forwarding any deferred entries to <paramref name="adopted"/>
	/// and disposing the safety timer and any sub-loggers already created. Subsequent log calls are dropped.
	/// </summary>
	private void RetireInto(CompositeLogger adopted)
	{
		ConcurrentQueue<DeferredLogEntry>? capturedQueue;

		// Decided under the activation lock so that Activate() (e.g., from an in-flight safety timer) either
		// created sub-loggers before us, leaving them for Dispose() to clean up, or observes _isDisposed and
		// creates none.
		using (_activationLock.EnterScope())
		{
			if (_isDisposed)
				return;

			_isDisposed = true;
			capturedQueue = _deferredQueue;
			_deferredQueue = null;
		}

		if (BootstrapLogger.IsEnabled)
			BootstrapLogger.Log($"{nameof(CompositeLogger)}: Retiring orphaned pre-activation instance '{InstanceId}' " +
				$"into adopted instance '{adopted.InstanceId}'.");

		if (capturedQueue is not null)
		{
			while (capturedQueue.TryDequeue(out var entry))
				adopted.Log(entry.LogLevel, entry.EventId, entry.State, entry.Exception, entry.Formatter);
		}

		Dispose();
	}

	/// <summary>
	/// Transitions from deferred mode to active mode: creates sub-loggers, drains the queue,
	/// and clears the static singleton reference. If already active, clears the static reference
	/// and returns (idempotent).
	/// </summary>
	internal void Activate(CompositeElasticOpenTelemetryOptions options)
	{
		if (BootstrapLogger.IsEnabled)
			BootstrapLogger.Log($"{nameof(CompositeLogger)}: Activating instance '{InstanceId}' with options '{options.InstanceId}'.");

		// Claim the right to activate exactly once. Interlocked.CompareExchange atomically
		// swaps _activationState from 0 to 1 and returns the previous value. Only the thread
		// that sees 0 returned wins; every other concurrent or subsequent call exits here.
		// This prevents double-activation races that the previous _deferredQueue is null
		// guard could not fully prevent (it was checked outside _activationLock).
		if (Interlocked.CompareExchange(ref _activationState, 1, 0) != 0)
		{
			using (StaticLock.EnterScope())
			{
				if (ReferenceEquals(PreActivationInstance, this))
					PreActivationInstance = null;
			}

			return;
		}

		Interlocked.Exchange(ref _activatedViaActivateMethod, 1);

		ConcurrentQueue<DeferredLogEntry>? capturedQueue;

		// Keep the queue attached until singleton ownership is settled, so retirement can
		// forward it even if these sub-loggers have already been created.
		using (_activationLock.EnterScope())
		{
			// Retired via RetireInto() before we acquired the lock — its queue has been forwarded
			// and it must not create sub-loggers that nothing would dispose.
			if (_isDisposed)
				return;

			// Hold the lock during construction so retirement cannot dispose partially created sub-loggers.
			_fileLogger = new FileLogger(options);
			_consoleLogger = new StandardOutLogger(options);
			_additionalLogger = options.AdditionalLogger;
		}

		using (StaticLock.EnterScope())
		{
			if (_retirementClaimed)
				return;

			if (ReferenceEquals(PreActivationInstance, this))
				PreActivationInstance = null;
		}

		// Once activation clears the singleton, retirement can no longer claim this queue.
		// Capture under the same lock that Log() holds when checking and enqueuing.
		using (_activationLock.EnterScope())
		{
			if (_isDisposed)
				return;

			capturedQueue = _deferredQueue;
			_deferredQueue = null;
		}

		var count = 0;

		// Drain captured queue outside lock — no other thread can enqueue into it
		// since _deferredQueue is now null and the lock ensures visibility.
		if (capturedQueue is not null)
		{
			while (capturedQueue.TryDequeue(out var entry))
			{
				Log(entry.LogLevel, entry.EventId, entry.State, entry.Exception, entry.Formatter);
				count++;
			}
		}

		this.LogCompositeLoggerActivated(count);

		// Dispose safety timer
		var activateTimer = Interlocked.Exchange(ref _safetyTimer, null);
		if (activateTimer is not null)
		{
			activateTimer.Stop();
			activateTimer.Dispose();
		}
	}

	// Thread safety: Dispose/DisposeAsync are not individually guarded with Interlocked
	// because the only caller is ElasticOpenTelemetryComponents, whose own Interlocked.Exchange
	// guard guarantees exactly one winner. If CompositeLogger is ever disposed from multiple
	// sites concurrently, it would need its own thread-safe dispose guard.
	public void Dispose()
	{
		_isDisposed = true;
		_additionalLogger = null;
		_fileLogger?.Dispose();

		var disposeTimer = Interlocked.Exchange(ref _safetyTimer, null);
		if (disposeTimer is not null)
		{
			disposeTimer.Stop();
			disposeTimer.Dispose();
		}
	}

	public async ValueTask DisposeAsync()
	{
		_isDisposed = true;
		_additionalLogger = null;

		if (_fileLogger is not null)
			await _fileLogger.DisposeAsync().ConfigureAwait(false);

		var asyncDisposeTimer = Interlocked.Exchange(ref _safetyTimer, null);
		if (asyncDisposeTimer is not null)
		{
			asyncDisposeTimer.Stop();
			asyncDisposeTimer.Dispose();
		}
	}

	public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
	{
		if (_isDisposed)
			return;

		// Fast path: if no deferred queue, skip straight to active logging.
		// This volatile read is sufficient for the common case (active mode).
		if (_deferredQueue is not null)
		{
			// Slow path: acquire per-instance lock to atomically check + enqueue.
			// This prevents the race where Activate() captures and drains the queue
			// between our snapshot and our enqueue.
			using (_activationLock.EnterScope())
			{
				var queue = _deferredQueue;
				if (queue is not null)
				{
					string BoxedFormatter(object? s, Exception? e) => formatter((TState)s!, e);
					queue.Enqueue(new DeferredLogEntry(logLevel, eventId, state, exception, BoxedFormatter));
					return;
				}
			}
			// Lock released and _deferredQueue is null — fall through to active logging
		}

		// Active mode — route to sub-loggers
		if (_fileLogger is not null && _fileLogger.IsEnabled(logLevel))
			_fileLogger.Log(logLevel, eventId, state, exception, formatter);

		if (_consoleLogger is not null && _consoleLogger.IsEnabled(logLevel))
			_consoleLogger.Log(logLevel, eventId, state, exception, formatter);

		// Read once: a stopping host or disposal can clear the field concurrently.
		var additionalLogger = _additionalLogger;
		if (additionalLogger is not null && additionalLogger.IsEnabled(logLevel))
			additionalLogger.Log(logLevel, eventId, state, exception, formatter);
	}

	public void SetAdditionalLogger(ILogger logger, SdkActivationMethod activationMethod, ElasticOpenTelemetryComponents components)
	{
		if (HasAdditionalLogger)
		{
			components.Logger.LogWarning("An additional ILogger has already been set on the CompositeLogger. Ignoring subsequent attempt to set an additional ILogger.");
			return;
		}

		components.Logger.LogInformation("Added additional ILogger to composite logger.");

		_additionalLogger = logger;
		logger.LogDistroPreamble(activationMethod, components);
	}

	/// <summary>
	/// Detaches <paramref name="logger"/> if it is currently attached.
	/// </summary>
	internal void DetachAdditionalLogger(ILogger logger) =>
		Interlocked.CompareExchange(ref _additionalLogger, null, logger);

	internal bool HasAdditionalLogger => _additionalLogger is not null;

	public bool IsEnabled(LogLevel logLevel)
	{
		// In deferred mode, always return true so messages are queued
		if (_deferredQueue is not null)
			return true;

		return (_consoleLogger?.IsEnabled(logLevel) ?? false)
			|| (_fileLogger?.IsEnabled(logLevel) ?? false)
			|| (_additionalLogger?.IsEnabled(logLevel) ?? false);
	}

	public IDisposable BeginScope<TState>(TState state) where TState : notnull
	{
		// In deferred mode, return a no-op scope. This means scope context is lost for
		// log entries queued during deferral — an accepted trade-off given the short
		// deferral window (until Activate is called or the safety timer fires).
		if (_deferredQueue is not null)
			return NullScope.Instance;

		return new CompositeDisposable(_fileLogger?.BeginScope(state), _additionalLogger?.BeginScope(state));
	}

	private readonly record struct DeferredLogEntry(
		LogLevel LogLevel,
		EventId EventId,
		object? State,
		Exception? Exception,
		Func<object?, Exception?, string> Formatter
	);

	private class NullScope : IDisposable
	{
		public static readonly NullScope Instance = new();

		public void Dispose()
		{
			// No-op
		}
	}

	private class CompositeDisposable(params IDisposable?[] disposables) : IDisposable
	{
		public void Dispose()
		{
			foreach (var disposable in disposables)
				disposable?.Dispose();
		}
	}
}
