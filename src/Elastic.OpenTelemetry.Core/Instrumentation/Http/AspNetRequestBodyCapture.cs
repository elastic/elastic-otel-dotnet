// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

#if NETFRAMEWORK
using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Web;
using Elastic.OpenTelemetry.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Elastic.OpenTelemetry.Instrumentation.Http;

/// <summary>
/// Captures ASP.NET (.NET Framework) request bodies onto the request Activity, from the contrib enrichers.
/// </summary>
/// <remarks>
/// Capture is best effort. At request start the header rules run without touching the body, and the policy they settle
/// (size limit and encoding) is kept on the Activity. At request end the body is read only if the application already
/// read it into a buffered stream: a body the application never read, or read without buffering, is skipped. The stream
/// position is restored afterwards. Obtaining <c>InputStream</c> can still make System.Web retry an earlier failed load
/// or run an installed request filter, which public APIs cannot rule out.
/// </remarks>
internal static class AspNetRequestBodyCapture
{
	private const string ContentEncodingHeaderName = "Content-Encoding";
	private const string TransferEncodingHeaderName = "Transfer-Encoding";

	/// <summary>
	/// Request start: decides from the request headers whether the body can be captured and keeps the policy on the
	/// Activity when it can.
	/// </summary>
	internal static void Start(
		HttpServerCaptureRegistration registration,
		ILogger logger,
		Activity activity,
		HttpRequestBase request,
		RequestBodyCaptureSettings settings)
	{
		// Another enricher of the same registration already settled this request.
		if (activity.GetCustomProperty(registration.RequestBodyStatePropertyName) is not null)
			return;

		// Nothing here touches the request body: reading it at request start would change how the application can read it.
		if (!RequestBodyCaptureGate.TryPass(request.ContentType, request.Headers.GetValues(ContentEncodingHeaderName), settings,
			out var encoding, out var skipReason))
		{
			// Most requests have no body, and skipping them is not worth a log entry. HTTP/2 does not require a body to
			// declare its length, so these headers only decide whether to log, never whether to capture.
			if (request.ContentLength > 0 || request.Headers[TransferEncodingHeaderName] is not null)
				LogSkipped(logger, skipReason);

			return;
		}

		activity.SetCustomProperty(registration.RequestBodyStatePropertyName, new CaptureState(settings.MaxSize, encoding));
	}

	/// <summary>
	/// Request end: attaches the body when the current policy allows it and removes the state kept at request start.
	/// Runs whatever the current policy, so the state is always removed.
	/// </summary>
	internal static void Complete(
		HttpServerCaptureRegistration registration,
		ILogger logger,
		Activity activity,
		Func<HttpContextBase?> currentContext,
		RequestBodyCaptureSettings settings)
	{
		if (activity.GetCustomProperty(registration.RequestBodyStatePropertyName) is not CaptureState state)
			return;

		try
		{
			// The start policy decided the size limit and encoding; the end policy decides whether anything is attached.
			if (!registration.IsActive || !settings.CapturesHttpServerRequests)
			{
				LogSkipped(logger, RequestBodyCaptureSkipReason.CaptureDisabled);
				return;
			}

			if (!activity.IsAllDataRequested || activity.GetTagItem(RequestBodyCaptureSettings.AttributeName) is not null)
				return;

			if (currentContext() is not { } context)
				return;

			if (TryReadBufferedBody(context.Request, state, logger, out var text))
				activity.SetTag(RequestBodyCaptureSettings.AttributeName, text);
		}
		finally
		{
			activity.SetCustomProperty(registration.RequestBodyStatePropertyName, null);
		}
	}

	private static bool TryReadBufferedBody(HttpRequestBase request, CaptureState state, ILogger logger, out string text)
	{
		text = string.Empty;

		var mode = request.ReadEntityBodyMode;

		// Obtaining InputStream for a body the application never read would load the whole body, and would stop the
		// application reading it in another mode afterwards. A bufferless read cannot be replayed.
		if (mode == ReadEntityBodyMode.None)
			return LogSkipped(logger, RequestBodyCaptureSkipReason.BodyNotRead);

		if (mode == ReadEntityBodyMode.Bufferless)
			return LogSkipped(logger, RequestBodyCaptureSkipReason.BufferlessRead);

		Stream stream;
		try
		{
			stream = request.InputStream;
		}
		catch (InvalidOperationException) when (mode == ReadEntityBodyMode.Buffered)
		{
			// A buffered read whose content System.Web did not persist.
			return LogSkipped(logger, RequestBodyCaptureSkipReason.BufferedBodyNotKept);
		}
		catch (HttpException)
		{
			return LogSkipped(logger, RequestBodyCaptureSkipReason.BodyUnavailable);
		}

		if (!stream.CanRead || !stream.CanSeek)
			return LogSkipped(logger, RequestBodyCaptureSkipReason.BodyUnavailable);

		// The stream length bounds the read, not Content-Length: System.Web has already removed any chunked framing.
		// A request without a body is not logged, as at request start.
		var length = stream.Length;
		if (length == 0)
			return false;

		var limit = (int)Math.Min(length, state.MaxSize);
		var buffer = ArrayPool<byte>.Shared.Rent(limit);
		var read = 0;

		try
		{
			var position = stream.Position;
			try
			{
				stream.Position = 0;

				// One read need not fill the buffer.
				while (read < limit)
				{
					var count = stream.Read(buffer, read, limit - read);
					if (count == 0)
						break;

					read += count;
				}
			}
			finally
			{
				// Restored even when reading fails. A failure here propagates, so nothing is attached.
				stream.Position = position;
			}

			if (read == 0)
				return LogSkipped(logger, RequestBodyCaptureSkipReason.EmptyBody);

			// A buffered stream can hold a partial body even when it can be obtained, so only a classic read of every
			// available byte is known to be the complete body.
			var complete = mode == ReadEntityBodyMode.Classic && read == length;

			if (RequestBodyDecoder.TryDecode(buffer, read, state.Encoding, complete, out text))
				return true;

			return LogSkipped(logger, RequestBodyCaptureSkipReason.DecodingError);
		}
		finally
		{
			// The bytes are request content; clear them before the array can be reused.
			Array.Clear(buffer, 0, read);
			ArrayPool<byte>.Shared.Return(buffer);
		}
	}

	private static bool LogSkipped(ILogger logger, RequestBodyCaptureSkipReason reason)
	{
		try
		{
			if (logger.IsEnabled(LogLevel.Debug))
				logger.LogHttpServerBodyCaptureSkipped(reason);
		}
		catch
		{
			// Logging must never let an exception escape into the request pipeline.
		}

		return false;
	}

	/// <summary>
	/// The policy settled at request start, kept on the Activity until request end.
	/// </summary>
	private sealed class CaptureState(int maxSize, Encoding encoding)
	{
		internal int MaxSize { get; } = maxSize;

		internal Encoding Encoding { get; } = encoding;
	}
}
#endif
