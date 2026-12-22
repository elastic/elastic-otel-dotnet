// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

#if NET
using System.Diagnostics;
using System.Text;

namespace Elastic.OpenTelemetry.Instrumentation.Http;

/// <summary>
/// Captures ASP.NET Core request bodies onto the server Activity of the request, from the hosting events and from the
/// enrichers chained onto the contrib ASP.NET Core instrumentation.
/// </summary>
/// <remarks>
/// <para>
/// When capture starts, a <see cref="RequestBodyCaptureStream"/> replaces the request body and copies the bytes the
/// application reads, and the capture state is kept in the request features. When the response completes, the captured
/// bytes are decoded and the buffer is returned, because the application has finished reading by then. The text is
/// attached at the end of the request. The completion callback still returns the buffer if the end of the request
/// never reaches EDOT.
/// </para>
/// <para>
/// The contrib instrumentation can replace the hosting Activity with one it creates and exports instead. The hosting
/// events then see the exported Activity at Start or at Stop only, depending on whether the listener calls EDOT before
/// or after contrib. So capture also starts from the request enricher, which contrib calls after creating the replacement,
/// and attaches from the response enricher, which contrib calls before stopping it. Whichever path comes first at each
/// end wins: capture starts once per request, and the text is attached, or the skip logged, once. The Stop event always
/// removes the state, so the hosting observer remains the fallback, for example on Native AOT without contrib.
/// </para>
/// <para>
/// Recording is checked again when bytes are retained: contrib can replace a recording hosting Activity with a
/// non-recording one after the observer installs the stream.
/// </para>
/// </remarks>
internal sealed class AspNetCoreRequestBodyCapture(HttpServerCaptureRegistration registration, IHttpCaptureDiagnostics diagnostics)
{
	private const string ContentEncodingHeaderName = "Content-Encoding";

	private static readonly Func<object, Task> OnResponseCompleted = static state =>
	{
		((CaptureState)state).OnResponseCompleted();
		return Task.CompletedTask;
	};

	private readonly HttpServerCaptureRegistration _registration = registration;
	private readonly IHttpCaptureDiagnostics _diagnostics = diagnostics;

	/// <summary>
	/// Starts capture on the request of an <c>HttpContext</c> whose server Activity is <paramref name="activity"/>, when
	/// the policy and the request allow it and no capture has started on it. Never throws.
	/// </summary>
	/// <param name="settings">The current body capture policy.</param>
	/// <param name="activity">The server Activity the body would be attached to; nothing starts unless it is recording.</param>
	/// <param name="httpContext">An object accepted by <c>AspNetCoreAccessors.IsHttpContext</c>.</param>
	internal void Start(RequestBodyCaptureSettings settings, Activity? activity, object httpContext)
	{
		CaptureState? state = null;
		var published = false;
		var swapped = false;
		Stream? originalBody = null;

		try
		{
			if (!settings.CapturesHttpServerRequests)
				return;

			// A replacement Activity can change this decision before the application reads; the stream checks again.
			if (activity is null || !activity.IsAllDataRequested)
				return;

			if (!AspNetCoreAccessors.IsBodyCaptureAvailable)
			{
				_diagnostics.ReportBodyCaptureUnavailable(AspNetCoreAccessors.BodyBindingFailure!);
				return;
			}

			// Capture already started on this request, or this registration already decided to skip it: the first path wins.
			if (AspNetCoreAccessors.Feature(httpContext, typeof(CaptureState)) is { } feature)
			{
				if (feature is CaptureState existing && ReferenceEquals(existing.Registration, _registration))
					existing.TrackActivity(activity);

				return;
			}

			if (!CanCapture(httpContext, settings, out var encoding, out originalBody, out var skipReason))
			{
				if (skipReason is { } reason)
				{
					// Recorded so that the other path neither evaluates nor logs the request again.
					AspNetCoreAccessors.SetFeature(httpContext, typeof(CaptureState), _registration);
					_registration.MarkRequestBodyCaptureStarted();
					_diagnostics.LogBodyCaptureSkipped(reason);
				}

				return;
			}

			state = new CaptureState(_registration, encoding, activity, originalBody, settings.MaxSize);

			AspNetCoreAccessors.OnResponseCompleted(httpContext, OnResponseCompleted, state);
			AspNetCoreAccessors.SetFeature(httpContext, typeof(CaptureState), state);
			published = true;

			AspNetCoreAccessors.SetRequestBody(httpContext, state.Stream);
			swapped = true;

			_registration.MarkRequestBodyCaptureStarted();
		}
		catch (Exception ex)
		{
			UndoInstallation(httpContext, state, published, swapped, originalBody);
			_diagnostics.ReportFailure(ex);
		}
	}

	/// <summary>
	/// The response enricher: attaches the captured text to <paramref name="activity"/>, the Activity contrib exports, when
	/// this registration captured the request and nothing has attached it yet. Leaves the state for the Stop event to
	/// remove. Never throws.
	/// </summary>
	/// <param name="settings">The current body capture policy.</param>
	/// <param name="activity">The recording server Activity contrib passed to the enricher.</param>
	/// <param name="httpContext">An object accepted by <c>AspNetCoreAccessors.IsHttpContext</c>.</param>
	internal void Attach(RequestBodyCaptureSettings settings, Activity activity, object httpContext)
	{
		if (!_registration.HasStartedRequestBodyCapture)
			return;

		try
		{
			if (!settings.CapturesHttpServerRequests || !AspNetCoreAccessors.IsBodyCaptureAvailable)
				return;

			if (FindState(httpContext) is { } state)
				TryAttach(activity, state);
		}
		catch (Exception ex)
		{
			_diagnostics.ReportFailure(ex);
		}
	}

	/// <summary>
	/// The hosting Stop event: attaches the captured text to the hosting Activity when the current policy allows it and
	/// nothing has attached it yet, then removes the capture state from the request. Runs whatever the current policy, so
	/// the state is always removed. Never throws.
	/// </summary>
	/// <param name="settings">The current body capture policy.</param>
	/// <param name="isCaptureActive">Whether the hosting path is still active.</param>
	/// <param name="httpContext">The Stop event payload, of any type.</param>
	internal void Complete(RequestBodyCaptureSettings settings, bool isCaptureActive, object? httpContext)
	{
		if (!_registration.HasStartedRequestBodyCapture)
			return;

		try
		{
			if (!AspNetCoreAccessors.IsHttpContext(httpContext) || !AspNetCoreAccessors.IsBodyCaptureAvailable)
				return;

			var feature = AspNetCoreAccessors.Feature(httpContext, typeof(CaptureState));

			// This registration decided to skip the request at start.
			if (ReferenceEquals(feature, _registration))
			{
				AspNetCoreAccessors.SetFeature(httpContext, typeof(CaptureState), null);
				return;
			}

			if (feature is not CaptureState state || !ReferenceEquals(state.Registration, _registration))
				return;

			try
			{
				// Start's policy decided what was buffered; the policy at the end decides whether it is attached.
				if (!isCaptureActive || !settings.CapturesHttpServerRequests)
				{
					if (state.TryClaimAttachment())
						_diagnostics.LogBodyCaptureSkipped(RequestBodyCaptureSkipReason.CaptureDisabled);
				}
				else
				{
					TryAttach(AspNetCoreHttpCaptureObserver.FindHostingActivity(), state);
				}
			}
			finally
			{
				state.Stream.Release();
				AspNetCoreAccessors.SetFeature(httpContext, typeof(CaptureState), null);
			}
		}
		catch (Exception ex)
		{
			_diagnostics.ReportFailure(ex);
		}
	}

	private CaptureState? FindState(object httpContext) =>
		AspNetCoreAccessors.Feature(httpContext, typeof(CaptureState)) is CaptureState state && ReferenceEquals(state.Registration, _registration)
			? state
			: null;

	private bool CanCapture(object httpContext, RequestBodyCaptureSettings settings, out Encoding encoding, out Stream originalBody,
		out RequestBodyCaptureSkipReason? skipReason)
	{
		encoding = null!;
		originalBody = null!;
		skipReason = null;

		var canHaveBody = AspNetCoreAccessors.CanHaveBody(httpContext);
		if (canHaveBody is null)
		{
			skipReason = RequestBodyCaptureSkipReason.BodyDetectionUnavailable;
			return false;
		}

		// Most requests have no body; skipping them is not worth a log entry.
		if (canHaveBody == false)
			return false;

		// The request decompression middleware replaces the body after Start, so the coding is checked here rather than
		// trusting that an encoded body is decoded before the application reads it.
		var contentEncodings = AspNetCoreAccessors.RequestHeaders(httpContext).TryGetValue(ContentEncodingHeaderName, out var values)
			? (IReadOnlyList<string?>)values
			: null;

		if (!RequestBodyCaptureGate.TryPass(AspNetCoreAccessors.RequestContentType(httpContext), contentEncodings, settings,
			out var gateEncoding, out var gateSkipReason))
		{
			skipReason = gateSkipReason;
			return false;
		}

		// Native server bodies are not seekable. A seekable body could be rewound and read again, which capturing the
		// bytes as they pass through does not support.
		var requestBody = AspNetCoreAccessors.RequestBody(httpContext);
		if (requestBody.CanSeek)
		{
			skipReason = RequestBodyCaptureSkipReason.SeekableBody;
			return false;
		}

		encoding = gateEncoding;
		originalBody = requestBody;
		return true;
	}

	// Only a recording Activity claims the attachment, so the hosting Activity that contrib replaced and stopped recording
	// leaves the attachment to the enricher that sees the exported one.
	private void TryAttach(Activity? activity, CaptureState state)
	{
		if (activity is null || !activity.IsAllDataRequested)
			return;

		if (!state.TryClaimAttachment())
			return;

		// Never overwrite a value another instrumentation already set.
		if (activity.GetTagItem(RequestBodyCaptureSettings.AttributeName) is not null)
			return;

		var preparedBody = state.Prepare();

		if (preparedBody.Failure is { } failure)
			_diagnostics.ReportFailure(failure);
		else if (preparedBody.SkipReason is { } skipReason)
			_diagnostics.LogBodyCaptureSkipped(skipReason);
		else
			activity.SetTag(RequestBodyCaptureSettings.AttributeName, preparedBody.Text);
	}

	private static void UndoInstallation(object httpContext, CaptureState? state, bool published, bool swapped, Stream? originalBody)
	{
		if (state is null)
			return;

		try
		{
			if (swapped && ReferenceEquals(AspNetCoreAccessors.RequestBody(httpContext), state.Stream))
				AspNetCoreAccessors.SetRequestBody(httpContext, originalBody!);

			if (published && ReferenceEquals(AspNetCoreAccessors.Feature(httpContext, typeof(CaptureState)), state))
				AspNetCoreAccessors.SetFeature(httpContext, typeof(CaptureState), null);
		}
		catch
		{
			// Best effort: the request continues either way, and the buffer is released below.
		}
		finally
		{
			state.Stream.Release();
		}
	}

	/// <summary>
	/// The capture of one request, kept in its features under this type. The owning registration identifies whose
	/// capture it is.
	/// </summary>
	private sealed class CaptureState
	{
		private readonly Encoding _encoding;
		private Activity _activity;
		private PreparedBody? _preparedBody;
		private int _attachmentClaimed;

		internal CaptureState(HttpServerCaptureRegistration registration, Encoding encoding, Activity activity, Stream originalBody, int maxSize)
		{
			Registration = registration;
			_encoding = encoding;
			_activity = activity;
			Stream = new RequestBodyCaptureStream(originalBody, maxSize, CanCapture);
		}

		internal HttpServerCaptureRegistration Registration { get; }

		internal RequestBodyCaptureStream Stream { get; }

		// Retain the replacement seen by the enricher even if the application later reads without an ambient Activity.
		internal void TrackActivity(Activity activity) => _activity = activity;

		private bool CanCapture()
		{
			// Contrib marks the original Activity non-recording when replacing it. The ambient server Activity also
			// covers reads made by an earlier user enricher or when EDOT's request enricher has been overwritten.
			if (!_activity.IsAllDataRequested && AspNetCoreHttpCaptureObserver.FindHostingActivity() is { } activity)
				_activity = activity;

			return _activity.IsAllDataRequested;
		}

		/// <summary>
		/// Response completion: prepares the text while capture is active, otherwise only returns the buffer.
		/// Never throws.
		/// </summary>
		internal void OnResponseCompleted()
		{
			try
			{
				if (Registration.IsActive && Registration.TraceSettings.Current.HttpServerCapture.RequestBody.CapturesHttpServerRequests)
					Prepare();
				else
					Stream.Release();
			}
			catch
			{
				// Completion callbacks run on the server's request path; a failure must never reach it.
			}
		}

		/// <summary>
		/// Returns <c>true</c> exactly once: for the path that attaches the text or reports why it was not attached.
		/// </summary>
		internal bool TryClaimAttachment() => Interlocked.Exchange(ref _attachmentClaimed, 1) == 0;

		/// <summary>
		/// Decodes the captured bytes once and returns the buffer; later calls return the same result.
		/// </summary>
		internal PreparedBody Prepare() => _preparedBody ??= Decode();

		private PreparedBody Decode()
		{
			try
			{
				// A read the application has not finished could otherwise change the bytes while they are decoded.
				Stream.StopCapture();

				if (Stream.FaultException is { } fault)
					return PreparedBody.Failed(fault);

				// A buffer released without preparation, such as when capture was off at completion, reads as empty.
				if (Stream.CapturedBuffer is not { } buffer || Stream.BufferedBytes == 0)
					return PreparedBody.Skipped(RequestBodyCaptureSkipReason.EmptyBody);

				// Without the end of the body, an incomplete sequence at the end is where truncation or the reader stopped.
				var complete = Stream.ReachedEof && !Stream.IsTruncated;

				return RequestBodyDecoder.TryDecode(buffer, Stream.BufferedBytes, _encoding, complete, out var text)
					? PreparedBody.Captured(text)
					: PreparedBody.Skipped(RequestBodyCaptureSkipReason.DecodingError);
			}
			catch (Exception ex)
			{
				return PreparedBody.Failed(ex);
			}
			finally
			{
				Stream.Release();
			}
		}
	}

	/// <summary>
	/// The outcome of preparing a captured body: exactly one of the text, a skip reason or a failure.
	/// </summary>
	private sealed class PreparedBody
	{
		private PreparedBody(string? text, RequestBodyCaptureSkipReason? skipReason, Exception? failure)
		{
			Text = text;
			SkipReason = skipReason;
			Failure = failure;
		}

		internal string? Text { get; }

		internal RequestBodyCaptureSkipReason? SkipReason { get; }

		internal Exception? Failure { get; }

		internal static PreparedBody Captured(string text) => new(text, null, null);

		internal static PreparedBody Skipped(RequestBodyCaptureSkipReason reason) => new(null, reason, null);

		internal static PreparedBody Failed(Exception failure) => new(null, null, failure);
	}
}
#endif
