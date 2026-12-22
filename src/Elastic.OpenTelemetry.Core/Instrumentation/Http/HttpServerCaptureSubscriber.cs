// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Diagnostics;
using Elastic.OpenTelemetry.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Elastic.OpenTelemetry.Instrumentation.Http;

/// <summary>
/// Discovers the ASP.NET Core hosting diagnostic listener and attaches the HTTP server header and request body capture observer to it.
/// </summary>
/// <remarks>
/// <para>
/// This type is framework-free so it can be constructed by every build. ASP.NET Core is reached only through
/// <c>AspNetCoreAccessors</c>, from callbacks of the <c>AspNetCoreHttpCaptureObserver</c> constructed here after the
/// hosting listener appears, so non-web applications never load ASP.NET Core assemblies.
/// </para>
/// <para>
/// Once subscribed, the subscriber stays attached whether or not capture is currently enabled; the observer checks
/// the current settings on every event. Subscription handles are retained or rejected under a private lock, but
/// no subscription, disposal or logging call is made while holding it, because runtime discovery invokes
/// observers under its own global lock.
/// </para>
/// </remarks>
internal sealed class HttpServerCaptureSubscriber : IObserver<DiagnosticListener>, IHttpCaptureDiagnostics, IDisposable
{
	internal const string AspNetCoreListenerName = "Microsoft.AspNetCore";

	private readonly Lock _lock = new();
	private readonly ILogger _logger;

	private bool _subscribeClaimed;
	private volatile bool _disposed;
	private IDisposable? _allListenersSubscription;
	private List<IDisposable>? _listenerSubscriptions = [];
	private int _failureLogged;
#if NET
	private int _unexpectedPayloadLogged;
#endif
	private int _bodyCaptureUnavailableLogged;

	internal HttpServerCaptureSubscriber(HttpServerCaptureRegistration registration, ILogger logger)
	{
		Registration = registration;
		_logger = logger;
	}

	internal HttpServerCaptureRegistration Registration { get; }

	internal bool IsDisposed => _disposed;

	/// <summary>
	/// <c>true</c> while this subscriber is undisposed and its capture registration is active.
	/// </summary>
	internal bool IsCaptureActive => !_disposed && Registration.IsActive;

	internal int ListenerSubscriptionCount
	{
		get
		{
			using (_lock.EnterScope())
				return _listenerSubscriptions?.Count ?? 0;
		}
	}

	internal bool IsSubscribedToAllListeners
	{
		get
		{
			using (_lock.EnterScope())
				return _allListenersSubscription is not null;
		}
	}

	/// <summary>
	/// Subscribes to <see cref="DiagnosticListener.AllListeners"/> once. Existing listeners are replayed
	/// synchronously during this call. Does nothing after disposal.
	/// </summary>
	internal void Subscribe()
	{
		using (_lock.EnterScope())
		{
			if (_disposed || _subscribeClaimed)
				return;

			_subscribeClaimed = true;
		}

		IDisposable subscription;
		try
		{
			subscription = DiagnosticListener.AllListeners.Subscribe(this);
		}
		catch (Exception ex)
		{
			ReportFailure(ex);
			return;
		}

		if (!TryRetain(subscription, isAllListenersSubscription: true))
			DisposeQuietly(subscription);
	}

	/// <inheritdoc />
	public void OnNext(DiagnosticListener value)
	{
		if (_disposed)
			return;

		try
		{
			if (value.Name != AspNetCoreListenerName)
				return;

#if NET
			// The observer names no ASP.NET Core type, so creating it here does not load Microsoft.AspNetCore.Http.
			var observer = new AspNetCoreHttpCaptureObserver(this);
			var subscription = value.Subscribe(observer, observer.IsEnabled);

			if (!TryRetain(subscription, isAllListenersSubscription: false))
			{
				DisposeQuietly(subscription);
				return;
			}

			_logger.LogHttpServerCaptureAttached();
#else
			_logger.LogDebug("Discovered the '{ListenerName}' diagnostic listener, but this build of the Elastic Distribution of OpenTelemetry .NET " +
				"does not support ASP.NET Core HTTP capture.", AspNetCoreListenerName);
#endif
		}
		catch (Exception ex)
		{
			ReportFailure(ex);
		}
	}

	/// <inheritdoc />
	public void OnError(Exception error) { }

	/// <inheritdoc />
	public void OnCompleted() { }

	/// <summary>
	/// <c>true</c> once a failure has been reported, after which <see cref="ReportFailure"/> does nothing.
	/// </summary>
	internal bool HasReportedFailure => Volatile.Read(ref _failureLogged) != 0;

	/// <summary>
	/// Logs the first EDOT capture or discovery failure for this subscriber; later failures are suppressed.
	/// Never throws.
	/// </summary>
	public void ReportFailure(Exception exception)
	{
		if (Interlocked.Exchange(ref _failureLogged, 1) != 0)
			return;

		try
		{
			_logger.LogHttpServerCaptureHandlerFailed(exception);
		}
		catch
		{
			// Logging must never let an exception escape into hosting or listener creation.
		}
	}

	/// <summary>
	/// Reports, once, that request body capture cannot run because an ASP.NET Core member it needs did not bind. Header
	/// capture is unaffected.
	/// </summary>
	public void ReportBodyCaptureUnavailable(Exception exception)
	{
		if (Interlocked.Exchange(ref _bodyCaptureUnavailableLogged, 1) != 0)
			return;

		try
		{
			_logger.LogHttpServerCaptureHandlerFailed(exception);
		}
		catch
		{
			// Logging must never let an exception escape into hosting.
		}
	}

	/// <summary>
	/// Logs why a request body was not captured, when Debug logging is enabled.
	/// </summary>
	public void LogBodyCaptureSkipped(RequestBodyCaptureSkipReason reason)
	{
		try
		{
			if (_logger.IsEnabled(LogLevel.Debug))
				_logger.LogHttpServerBodyCaptureSkipped(reason);
		}
		catch
		{
			// Logging must never let an exception escape into hosting.
		}
	}

#if NET
	/// <summary>
	/// Reports, once per cause, that a hosting event carried a payload capture cannot use. Hosting always supplies an
	/// <c>HttpContext</c>, so this means capture is not working, and is reported instead of dropping every request
	/// silently. Never throws.
	/// </summary>
	internal void ReportUnusablePayload(object? payload)
	{
		// ASP.NET Core could not be bound: its HttpContext type did not resolve, or a member failed to bind.
		if (payload is not null && !AspNetCoreAccessors.IsAvailable)
		{
			if (!HasReportedFailure)
			{
				ReportFailure(AspNetCoreAccessors.BindingFailure ?? new InvalidOperationException(
					$"HTTP capture is unavailable: '{AspNetCoreAccessors.HttpContextTypeName}' could not be resolved."));
			}

			return;
		}

		// Otherwise the payload itself is the problem: it is null, or another type such as the HttpContext of a second
		// copy of ASP.NET Core loaded into another assembly load context.
		if (Interlocked.Exchange(ref _unexpectedPayloadLogged, 1) != 0)
			return;

		try
		{
			_logger.LogHttpServerCaptureUnexpectedPayload(
				payload?.GetType().AssemblyQualifiedName ?? "null",
				AspNetCoreAccessors.ResolvedHttpContextTypeName);
		}
		catch
		{
			// Logging must never let an exception escape into hosting.
		}
	}
#endif

	/// <summary>
	/// Marks the subscriber disposed and releases its subscriptions, discovery first. Callbacks already running may
	/// finish; no later callback starts capture.
	/// </summary>
	public void Dispose()
	{
		IDisposable? allListenersSubscription;
		List<IDisposable>? listenerSubscriptions;

		using (_lock.EnterScope())
		{
			if (_disposed)
				return;

			_disposed = true;

			allListenersSubscription = _allListenersSubscription;
			_allListenersSubscription = null;

			listenerSubscriptions = _listenerSubscriptions;
			_listenerSubscriptions = null;
		}

		if (allListenersSubscription is not null)
			DisposeQuietly(allListenersSubscription);

		if (listenerSubscriptions is null)
			return;

		foreach (var subscription in listenerSubscriptions)
			DisposeQuietly(subscription);
	}

	private bool TryRetain(IDisposable subscription, bool isAllListenersSubscription)
	{
		using (_lock.EnterScope())
		{
			if (_disposed)
				return false;

			if (isAllListenersSubscription)
				_allListenersSubscription = subscription;
			else
				_listenerSubscriptions!.Add(subscription);

			return true;
		}
	}

	private void DisposeQuietly(IDisposable subscription)
	{
		try
		{
			subscription.Dispose();
		}
		catch (Exception ex)
		{
			ReportFailure(ex);
		}
	}
}
