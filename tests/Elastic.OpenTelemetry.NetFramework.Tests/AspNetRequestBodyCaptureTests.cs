// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Collections;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Text;
using System.Web;
using Elastic.OpenTelemetry.Configuration;
using Elastic.OpenTelemetry.Instrumentation.Http;
using Elastic.OpenTelemetry.Tests.Conformance;
using Xunit;

namespace Elastic.OpenTelemetry.NetFramework.Tests;

/// <summary>
/// ASP.NET (.NET Framework) request body capture: gates at request start, a best-effort read of the buffered body at
/// request end. The cross-EDOT examples drive the conformance cases, with the application having read the body in
/// classic mode.
/// </summary>
public class AspNetRequestBodyCaptureTests
{
	private const string Attribute = RequestBodyCaptureSettings.AttributeName;

	private readonly CapturingLogger _logger = new();

	private static HttpServerCaptureRegistration Registration(RequestBodyCaptureSettings body) =>
		new(new SettingsHolder<TraceRuntimeSettings>(
			TraceRuntimeSettings.Empty.WithHttpServerCapture(HttpServerCaptureSettings.Create(null, null, body))));

	private static HttpServerCaptureRegistration Registration(int? maxSize = null, string[]? mediaTypes = null) =>
		Registration(RequestBodyCaptureSettings.Create(true, null, maxSize, mediaTypes));

	private static Activity NewActivity(bool allDataRequested = true) => new("test") { IsAllDataRequested = allDataRequested };

	private static BodyRequest Request(string? contentType, byte[] body, ReadEntityBodyMode mode = ReadEntityBodyMode.Classic) =>
		new(contentType, mode, () => ReadByApplication(body), body.Length);

	private static BodyRequest TextRequest(string body, string contentType = "text/plain", ReadEntityBodyMode mode = ReadEntityBodyMode.Classic) =>
		Request(contentType, Encoding.UTF8.GetBytes(body), mode);

	// A buffered input stream the application has read to the end.
	private static Stream ReadByApplication(byte[] body)
	{
		var stream = new MemoryStream(body, writable: false);
		stream.Position = stream.Length;
		return stream;
	}

	private void Run(HttpServerCaptureRegistration registration, Activity activity, BodyRequest request)
	{
		AspNetHttpCapture.CreateRequestEnricher(registration, _logger, null)(activity, request);
		AspNetHttpCapture.CreateResponseEnricher(registration, _logger, null, () => true, () => new BodyContext(request))(activity, new EmptyResponse());
	}

	private RequestBodyCaptureSkipReason[] SkipReasons() =>
		[.. _logger.WithEventId(253).Select(e => Enum.GetValues(typeof(RequestBodyCaptureSkipReason)).Cast<RequestBodyCaptureSkipReason>()
			.Single(r => e.Message.Contains($": {r}.")))];

	public static TheoryData<string> Examples()
	{
		var data = new TheoryData<string>();
		foreach (var example in BodyCaptureExample.All)
			data.Add(example.Name);
		return data;
	}

	[Theory]
	[MemberData(nameof(Examples))]
	public void CrossEdotExample(string name)
	{
		var example = BodyCaptureExample.Named(name);

		// The example's configuration goes through the same environment variable parsing as a user's.
		var options = new CompositeElasticOpenTelemetryOptions(new Hashtable(example.EnvironmentVariables));
		var registration = Registration(HttpServerCaptureSettings.FromOptions(options).RequestBody);

		var request = new BodyRequest(example.ContentType, ReadEntityBodyMode.Classic, () => ReadByApplication(example.Body), example.Body.Length);
		foreach (var header in example.Headers)
			request.Headers.Add(header.Key, header.Value);

		var activity = NewActivity(example.SpanRecording);

		Run(registration, activity, request);

		if (example.Captured)
		{
			Assert.Equal(example.Content, activity.GetTagItem(Attribute));
			Assert.Empty(SkipReasons());
		}
		else
		{
			Assert.Null(activity.GetTagItem(Attribute));

			var expected = example.ExpectedSkipReasons;
			if (expected.Length == 0)
				Assert.Empty(SkipReasons());
			else
				Assert.Contains(Assert.Single(SkipReasons()), expected);
		}

		Assert.Empty(_logger.WithEventId(238));
		Assert.Null(activity.GetCustomProperty(registration.RequestBodyStatePropertyName));
	}

	[Fact]
	public void RequestWithoutABody_IsSkippedWithoutALogEntry()
	{
		var activity = NewActivity();

		Run(Registration(), activity, Request(null, []));

		Assert.Null(activity.GetTagItem(Attribute));
		Assert.Empty(SkipReasons());
	}

	[Fact]
	public void ChunkedRequestThatFailsTheHeaderRules_IsLogged()
	{
		var activity = NewActivity();
		var request = new BodyRequest("image/png", ReadEntityBodyMode.Classic, () => ReadByApplication([1]), contentLength: 0);
		request.Headers.Add("Transfer-Encoding", "chunked");

		Run(Registration(), activity, request);

		Assert.Equal([RequestBodyCaptureSkipReason.MediaTypeNotMatched], SkipReasons());
	}

	[Fact]
	public void BodyWithoutADeclaredLength_IsStillCaptured()
	{
		var activity = NewActivity();

		// HTTP/2 does not require Content-Length or Transfer-Encoding on a request with a body.
		Run(Registration(), activity, new BodyRequest("text/plain", ReadEntityBodyMode.Classic, () => ReadByApplication(Encoding.UTF8.GetBytes("hello")), contentLength: 0));

		Assert.Equal("hello", activity.GetTagItem(Attribute));
	}

	[Fact]
	public void UnreadBody_IsSkipped_WithoutTouchingTheInputStream()
	{
		var activity = NewActivity();
		var request = new BodyRequest("text/plain", ReadEntityBodyMode.None, () => throw new InvalidOperationException("InputStream was read."));

		Run(Registration(), activity, request);

		Assert.Null(activity.GetTagItem(Attribute));
		Assert.Equal([RequestBodyCaptureSkipReason.BodyNotRead], SkipReasons());
		Assert.Empty(_logger.WithEventId(238));
	}

	[Fact]
	public void BufferlessRead_IsSkipped_WithoutTouchingTheInputStream()
	{
		var activity = NewActivity();
		var request = new BodyRequest("text/plain", ReadEntityBodyMode.Bufferless, () => throw new InvalidOperationException("InputStream was read."));

		Run(Registration(), activity, request);

		Assert.Null(activity.GetTagItem(Attribute));
		Assert.Equal([RequestBodyCaptureSkipReason.BufferlessRead], SkipReasons());
	}

	[Fact]
	public void BufferedReadThatSystemWebDidNotKeep_IsSkipped()
	{
		var activity = NewActivity();
		var request = new BodyRequest("text/plain", ReadEntityBodyMode.Buffered, () => throw new InvalidOperationException("not persisted"));

		Run(Registration(), activity, request);

		Assert.Null(activity.GetTagItem(Attribute));
		Assert.Equal([RequestBodyCaptureSkipReason.BufferedBodyNotKept], SkipReasons());
		Assert.Empty(_logger.WithEventId(238));
	}

	[Fact]
	public void InputStreamHttpException_IsSkipped()
	{
		var activity = NewActivity();
		var request = new BodyRequest("text/plain", ReadEntityBodyMode.Classic, () => throw new HttpException("request filter failed"));

		Run(Registration(), activity, request);

		Assert.Null(activity.GetTagItem(Attribute));
		Assert.Equal([RequestBodyCaptureSkipReason.BodyUnavailable], SkipReasons());
		Assert.Empty(_logger.WithEventId(238));
	}

	[Fact]
	public void UnexpectedInputStreamFailure_IsReportedOnce_AndTheStateIsRemoved()
	{
		var registration = Registration();
		var failure = new InvalidOperationException("unexpected");

		for (var i = 0; i < 2; i++)
		{
			var activity = NewActivity();
			Run(registration, activity, new BodyRequest("text/plain", ReadEntityBodyMode.Classic, () => throw failure));

			Assert.Null(activity.GetTagItem(Attribute));
			Assert.Null(activity.GetCustomProperty(registration.RequestBodyStatePropertyName));
		}

		Assert.Same(failure, Assert.Single(_logger.WithEventId(238)).Exception);
	}

	[Fact]
	public void PartlyBufferedBody_IsCaptured_WithAnIncompleteCharacterDropped()
	{
		var bytes = Encoding.UTF8.GetBytes("abé");
		var activity = NewActivity();

		// Buffered mode: the stream can hold only what was read so far, here cut inside 'é'.
		Run(Registration(), activity, new BodyRequest("text/plain", ReadEntityBodyMode.Buffered, () => ReadByApplication(bytes.Take(3).ToArray())));

		Assert.Equal("ab", activity.GetTagItem(Attribute));
	}

	[Fact]
	public void IncompleteCharacterAtTheEndOfAClassicBody_IsInvalid_AndTheTextBeforeItIsKept()
	{
		var bytes = Encoding.UTF8.GetBytes("abé").Take(3).ToArray();
		var activity = NewActivity();

		Run(Registration(), activity, Request("text/plain", bytes));

		Assert.Equal("ab", activity.GetTagItem(Attribute));
	}

	[Theory]
	[InlineData("utf-16", new byte[] { 0x6F, 0x00, 0x6B, 0x00, 0x00, 0xD8, 0x00 }, "ok")]
	[InlineData("utf-16be", new byte[] { 0x00, 0x6F, 0x00, 0x6B, 0xD8, 0x00, 0x00 }, "ok")]
	[InlineData("utf-16", new byte[] { 0x00, 0xD8, 0x00 }, null)]
	[InlineData("utf-16be", new byte[] { 0xD8, 0x00, 0x00 }, null)]
	public void Utf16HighSurrogateBeforeAnOddByte_KeepsOnlyTheValidPrefix(string charset, byte[] bytes, string? expected)
	{
		var activity = NewActivity();

		Run(Registration(), activity, Request($"text/plain; charset={charset}", bytes));

		Assert.Equal(expected, activity.GetTagItem(Attribute));
		Assert.Empty(_logger.WithEventId(238));
	}

	[Fact]
	public void BodyLongerThanMaxSize_IsTruncated()
	{
		var activity = NewActivity();

		Run(Registration(maxSize: 5), activity, TextRequest("hello world"));

		Assert.Equal("hello", activity.GetTagItem(Attribute));
	}

	[Fact]
	public void ThePositionTheApplicationLeft_IsRestored()
	{
		var stream = new MemoryStream(Encoding.UTF8.GetBytes("hello world")) { Position = 4 };
		var activity = NewActivity();

		Run(Registration(), activity, new BodyRequest("text/plain", ReadEntityBodyMode.Classic, () => stream));

		Assert.Equal("hello world", activity.GetTagItem(Attribute));
		Assert.Equal(4, stream.Position);
	}

	[Fact]
	public void ShortReads_AreRepeatedUntilTheLimit()
	{
		var stream = new OneByteAtATimeStream(Encoding.UTF8.GetBytes("hello world"));
		var activity = NewActivity();

		Run(Registration(), activity, new BodyRequest("text/plain", ReadEntityBodyMode.Classic, () => stream));

		Assert.Equal("hello world", activity.GetTagItem(Attribute));
	}

	[Fact]
	public void PositionRestoreFailure_IsReported_AndNothingIsAttached()
	{
		var stream = new FailingRestoreStream(Encoding.UTF8.GetBytes("hello world"));
		var registration = Registration();
		var activity = NewActivity();

		Run(registration, activity, new BodyRequest("text/plain", ReadEntityBodyMode.Classic, () => stream));

		Assert.Null(activity.GetTagItem(Attribute));
		Assert.IsType<IOException>(Assert.Single(_logger.WithEventId(238)).Exception);
		Assert.Null(activity.GetCustomProperty(registration.RequestBodyStatePropertyName));
	}

	[Fact]
	public void NonSeekableInputStream_IsSkipped()
	{
		var activity = NewActivity();

		Run(Registration(), activity, new BodyRequest("text/plain", ReadEntityBodyMode.Classic, () => new OneByteAtATimeStream([1], canSeek: false)));

		Assert.Null(activity.GetTagItem(Attribute));
		Assert.Equal([RequestBodyCaptureSkipReason.BodyUnavailable], SkipReasons());
	}

	[Fact]
	public void NoCurrentContext_AttachesNothing_AndRemovesTheState()
	{
		var registration = Registration();
		var activity = NewActivity();

		AspNetHttpCapture.CreateRequestEnricher(registration, _logger, null)(activity, TextRequest("hello"));
		Assert.NotNull(activity.GetCustomProperty(registration.RequestBodyStatePropertyName));

		AspNetHttpCapture.CreateResponseEnricher(registration, _logger, null, () => true, () => null)(activity, new EmptyResponse());

		Assert.Null(activity.GetTagItem(Attribute));
		Assert.Null(activity.GetCustomProperty(registration.RequestBodyStatePropertyName));
	}

	[Fact]
	public void CaptureDisabledDuringTheRequest_AttachesNothing_AndRemovesTheState()
	{
		var registration = Registration();
		var activity = NewActivity();
		var request = TextRequest("secret");

		AspNetHttpCapture.CreateRequestEnricher(registration, _logger, null)(activity, request);

		Assert.True(registration.TraceSettings.TryPublish(
			registration.TraceSettings.Current.WithHttpServerCapture(HttpServerCaptureSettings.Create(null, null, RequestBodyCaptureSettings.Disabled))));

		AspNetHttpCapture.CreateResponseEnricher(registration, _logger, null, () => true, () => new BodyContext(request))(activity, new EmptyResponse());

		Assert.Null(activity.GetTagItem(Attribute));
		Assert.Equal([RequestBodyCaptureSkipReason.CaptureDisabled], SkipReasons());
		Assert.Null(activity.GetCustomProperty(registration.RequestBodyStatePropertyName));
	}

	[Fact]
	public void DeactivatedRegistration_StillRemovesTheState()
	{
		var registration = Registration();
		var activity = NewActivity();
		var request = TextRequest("secret");

		AspNetHttpCapture.CreateRequestEnricher(registration, _logger, null)(activity, request);
		registration.Deactivate();
		AspNetHttpCapture.CreateResponseEnricher(registration, _logger, null, () => true, () => new BodyContext(request))(activity, new EmptyResponse());

		Assert.Null(activity.GetTagItem(Attribute));
		Assert.Null(activity.GetCustomProperty(registration.RequestBodyStatePropertyName));
	}

	[Fact]
	public void ValueAlreadySet_IsNotOverwritten()
	{
		var activity = NewActivity();
		activity.SetTag(Attribute, "set by the application");

		Run(Registration(), activity, TextRequest("hello"));

		Assert.Equal("set by the application", activity.GetTagItem(Attribute));
	}

	[Fact]
	public void BodyCaptureFailure_DoesNotStopHeaderCapture()
	{
		var registration = new HttpServerCaptureRegistration(new SettingsHolder<TraceRuntimeSettings>(
			TraceRuntimeSettings.Empty.WithHttpServerCapture(
				HttpServerCaptureSettings.Create(["x-req"], null, RequestBodyCaptureSettings.Create(true, null, null, null)))));
		var activity = NewActivity();
		var request = new BodyRequest("text/plain", ReadEntityBodyMode.Classic, () => throw new InvalidOperationException("unexpected"));
		request.Headers.Add("X-Req", "a");

		Run(registration, activity, request);

		Assert.Equal(["a"], Assert.IsType<string[]>(activity.GetTagItem("http.request.header.x-req")));
		Assert.Single(_logger.WithEventId(238));
	}

	[Fact]
	public void TwoRegistrations_KeepSeparateState()
	{
		var first = Registration();
		var second = Registration(maxSize: 2);
		var activity = NewActivity();
		var request = TextRequest("hello");

		AspNetHttpCapture.CreateRequestEnricher(first, _logger, null)(activity, request);
		AspNetHttpCapture.CreateRequestEnricher(second, _logger, null)(activity, request);

		AspNetHttpCapture.CreateResponseEnricher(first, _logger, null, () => true, () => new BodyContext(request))(activity, new EmptyResponse());
		AspNetHttpCapture.CreateResponseEnricher(second, _logger, null, () => true, () => new BodyContext(request))(activity, new EmptyResponse());

		// The first to complete attaches; the second does not overwrite it and still removes its own state.
		Assert.Equal("hello", activity.GetTagItem(Attribute));
		Assert.Null(activity.GetCustomProperty(first.RequestBodyStatePropertyName));
		Assert.Null(activity.GetCustomProperty(second.RequestBodyStatePropertyName));
	}

	private sealed class BodyRequest(string? contentType, ReadEntityBodyMode mode, Func<Stream> inputStream, int contentLength = 1) : HttpRequestBase
	{
		private readonly NameValueCollection _headers = [with(StringComparer.OrdinalIgnoreCase)];

		public override NameValueCollection Headers => _headers;

		public override string? ContentType { get => contentType; set => throw new NotSupportedException(); }

		public override int ContentLength => contentLength;

		public override ReadEntityBodyMode ReadEntityBodyMode => mode;

		public override Stream InputStream => inputStream();
	}

	private sealed class BodyContext(HttpRequestBase request) : HttpContextBase
	{
		public override HttpRequestBase Request => request;
	}

	private sealed class EmptyResponse : HttpResponseBase
	{
		public override NameValueCollection Headers { get; } = [];
	}

	private class OneByteAtATimeStream(byte[] content, bool canSeek = true) : MemoryStream(content, writable: false)
	{
		public override bool CanSeek => canSeek && base.CanSeek;

		public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, 1));
	}

	private sealed class FailingRestoreStream(byte[] content) : MemoryStream(content, writable: false)
	{
		private int _sets;

		public override long Position
		{
			get => base.Position;
			set
			{
				// The first set rewinds for the read; the second restores the application's position.
				if (++_sets == 2)
					throw new IOException("restore failed");
				base.Position = value;
			}
		}
	}
}
