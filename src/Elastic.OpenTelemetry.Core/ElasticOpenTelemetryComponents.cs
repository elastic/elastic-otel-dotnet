// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Configuration.Parsers;
using Elastic.OpenTelemetry.Core.Configuration;
using Elastic.OpenTelemetry.Diagnostics;
using Elastic.OpenTelemetry.Instrumentation.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Elastic.OpenTelemetry.Core;

internal sealed class ElasticOpenTelemetryComponents : IDisposable, IAsyncDisposable
{
	private int _disposed;

	// Guarded by ElasticOpenTelemetry.Lock.
	private HttpServerCaptureSubscriber? _httpServerCaptureSubscriber;

	// Guarded by ElasticOpenTelemetry.Lock. Counts service-collection registrations, not running hosts.
	private int _hostRegistrationCount;

	// Guarded by ElasticOpenTelemetry.Lock. Untracked uses prevent disposal on host stop.
	private bool _hasUntrackedUses;

	internal Guid InstanceId { get; } = Guid.NewGuid();

	internal CompositeLogger Logger { get; }
	internal LoggingEventListener LoggingEventListener { get; }
	internal CompositeElasticOpenTelemetryOptions Options { get; }
	internal CentralConfiguration? CentralConfiguration { get; }

	/// <summary>
	/// The tracing policy read by EDOT's tracing callbacks. Frozen when these components are disposed.
	/// </summary>
	internal SettingsHolder<TraceRuntimeSettings> TraceSettings { get; }

	internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;

	/// <summary>
	/// The HTTP server header and request body capture lifecycle for these components. Deactivated when these components are disposed.
	/// </summary>
	internal HttpServerCaptureRegistration HttpServerCapture { get; }

	public ElasticOpenTelemetryComponents(
		CompositeLogger logger,
		LoggingEventListener loggingEventListener,
		CompositeElasticOpenTelemetryOptions options,
		CentralConfiguration? centralConfiguration = null)
	{
		if (BootstrapLogger.IsEnabled)
		{
			BootstrapLogger.LogWithStackTrace($"{nameof(ElasticOpenTelemetryComponents)}: Instance '{InstanceId}' created via ctor." +
				$"{Environment.NewLine}    Invoked with `{nameof(CompositeLogger)}` instance '{logger.InstanceId}'." +
				$"{Environment.NewLine}    Invoked with `{nameof(OpenTelemetry.Diagnostics.LoggingEventListener)}` instance '{loggingEventListener.InstanceId}'." +
				$"{Environment.NewLine}    Invoked with `{nameof(CompositeElasticOpenTelemetryOptions)}` instance '{options.InstanceId}'.");
		}

		Logger = logger;
		LoggingEventListener = loggingEventListener;
		Options = options;
		CentralConfiguration = centralConfiguration;

		TraceSettings = new(TraceRuntimeSettings.FromOptions(options));
		HttpServerCapture = new(TraceSettings);
	}

	/// <summary>
	/// <c>true</c> when HTTP server header and request body capture hooks should be installed: capture is configured, or
	/// OpAMP is enabled so that central configuration could enable capture later without a restart.
	/// </summary>
	internal bool ShouldRegisterHttpServerCapture() =>
		TraceSettings.Current.HttpServerCapture.IsEnabled || Options.IsOpAmpEnabled();

	/// <summary>
	/// The registered hosting-event subscriber, or <c>null</c> when capture was not registered or these components
	/// have been disposed.
	/// </summary>
	internal HttpServerCaptureSubscriber? HttpServerCaptureSubscriber
	{
		get
		{
			using (ElasticOpenTelemetry.Lock.EnterScope())
				return _httpServerCaptureSubscriber;
		}
	}

	/// <summary>
	/// Logs the effective capture configuration and, when <see cref="ShouldRegisterHttpServerCapture"/> is
	/// <c>true</c>, ensures the hosting-event subscriber is registered. Safe to call repeatedly and concurrently.
	/// </summary>
	internal void ConfigureHttpServerCapture(ILogger logger)
	{
		HttpServerCapture.LogEffectiveConfiguration(logger);

		if (ShouldRegisterHttpServerCapture())
			EnsureHttpServerCaptureRegistered(logger);
	}

	/// <summary>
	/// Creates and subscribes the hosting-event subscriber once. A call racing disposal cannot leave a live
	/// subscription behind.
	/// </summary>
	internal void EnsureHttpServerCaptureRegistered(ILogger logger)
	{
		HttpServerCaptureSubscriber subscriber;
		PolicyConflict? conflict = null;

		using (ElasticOpenTelemetry.Lock.EnterScope())
		{
			if (Volatile.Read(ref _disposed) != 0 || _httpServerCaptureSubscriber is not null)
				return;

			subscriber = new HttpServerCaptureSubscriber(HttpServerCapture, logger);
			_httpServerCaptureSubscriber = subscriber;

			var settings = TraceSettings.Current.HttpServerCapture;

			foreach (var other in ElasticOpenTelemetry.SharedComponents)
			{
				if (ReferenceEquals(other, this) || other._httpServerCaptureSubscriber is null || Volatile.Read(ref other._disposed) != 0)
					continue;

				var otherSettings = other.TraceSettings.Current.HttpServerCapture;
				if (!settings.HasSamePolicy(otherSettings))
				{
					conflict = new(other.InstanceId, otherSettings, settings);
					break;
				}
			}
		}

		// Never log or subscribe while holding the components lock.
		if (conflict is { } c)
		{
			try
			{
				logger.LogHttpServerCaptureConflictingPolicy(InstanceId,
					ListValueParser.Format(c.Settings.RequestHeaderNames),
					ListValueParser.Format(c.Settings.ResponseHeaderNames),
					c.Settings.RequestBody.Describe(),
					c.OtherInstanceId,
					ListValueParser.Format(c.OtherSettings.RequestHeaderNames),
					ListValueParser.Format(c.OtherSettings.ResponseHeaderNames),
					c.OtherSettings.RequestBody.Describe());
			}
			catch
			{
				// Diagnostics must never fail SDK registration.
			}
		}

		subscriber.Subscribe();
	}

	/// <summary>
	/// Registers a hosted use, or an untracked use that prevents disposal on host stop.
	/// </summary>
	/// <remarks>Callers must hold <see cref="ElasticOpenTelemetry.Lock"/>.</remarks>
	internal void RegisterUse(bool hosted)
	{
		if (hosted)
		{
			_hostRegistrationCount++;
		}
		else
		{
			_hasUntrackedUses = true;
		}
	}

	/// <summary>
	/// Releases a hosted use, disposing these components unless another hosted or untracked use requires them.
	/// </summary>
	/// <remarks>Release each hosted use at most once.</remarks>
	/// <param name="hostLogger">The stopping host's logger to detach, if attached.</param>
	internal ValueTask ReleaseHostedUseAsync(ILogger? hostLogger)
	{
		// The host's logger may be disposed while shared components remain live.
		if (hostLogger is not null)
			Logger.DetachAdditionalLogger(hostLogger);

		bool dispose;
		int remainingHostRegistrations;
		bool hasUntrackedUses;

		using (ElasticOpenTelemetry.Lock.EnterScope())
		{
			if (_hostRegistrationCount > 0)
				_hostRegistrationCount--;

			remainingHostRegistrations = _hostRegistrationCount;
			hasUntrackedUses = _hasUntrackedUses;
			dispose = remainingHostRegistrations == 0 && !hasUntrackedUses;

			// Stop bootstrap from handing out these components before they are disposed outside the lock.
			if (dispose)
				ElasticOpenTelemetry.SharedComponents.Remove(this);
		}

		if (dispose)
			return DisposeAsync();

		if (BootstrapLogger.IsEnabled)
		{
			BootstrapLogger.Log($"{nameof(ElasticOpenTelemetryComponents)}: Instance '{InstanceId}' not disposed on host stop." +
				$" Remaining host registrations: {remainingHostRegistrations}. Has untracked uses: {hasUntrackedUses}.");
		}

		return default;
	}

	internal void SetAdditionalLogger(ILogger logger, SdkActivationMethod activationMethod)
	{
		if (logger is not NullLogger)
		{
			if (BootstrapLogger.IsEnabled)
				BootstrapLogger.Log($"{nameof(ElasticOpenTelemetryComponents)}: Setting additional logger.");

			Logger.SetAdditionalLogger(logger, activationMethod, this);
		}
	}

	public void Dispose()
	{
		if (Interlocked.Exchange(ref _disposed, 1) != 0)
			return;

		CleanUpTracingRegistrations();

		CentralConfiguration?.Dispose();
		Logger.Dispose();
		LoggingEventListener.Dispose();
	}

	public async ValueTask DisposeAsync()
	{
		if (Interlocked.Exchange(ref _disposed, 1) != 0)
			return;

		CleanUpTracingRegistrations();

		if (CentralConfiguration is not null)
			await CentralConfiguration.DisposeAsync().ConfigureAwait(false);
		await Logger.DisposeAsync().ConfigureAwait(false);
		await LoggingEventListener.DisposeAsync().ConfigureAwait(false);
	}

	// Shared by both disposal paths, before the logger is disposed. The frozen tracing policy stays readable by a
	// still-live provider, but capture is permanently deactivated and its subscriptions are released.
	private void CleanUpTracingRegistrations()
	{
		HttpServerCaptureSubscriber? subscriber;

		using (ElasticOpenTelemetry.Lock.EnterScope())
		{
			TraceSettings.Freeze();
			HttpServerCapture.Deactivate();

			subscriber = _httpServerCaptureSubscriber;
			_httpServerCaptureSubscriber = null;

			ElasticOpenTelemetry.SharedComponents.Remove(this);
		}

		subscriber?.Dispose();
	}

	private readonly record struct PolicyConflict(Guid OtherInstanceId, HttpServerCaptureSettings OtherSettings, HttpServerCaptureSettings Settings);
}
