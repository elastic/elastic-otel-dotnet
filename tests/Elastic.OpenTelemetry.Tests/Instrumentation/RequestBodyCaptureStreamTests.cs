// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

using System.Buffers;
using System.Text;
using Elastic.OpenTelemetry.Instrumentation.Http;

namespace Elastic.OpenTelemetry.Tests.Instrumentation;

/// <summary>
/// The capturing wrapper of the ASP.NET Core request body: every read path, the cap, end of body, pooling and fault
/// isolation.
/// </summary>
public class RequestBodyCaptureStreamTests
{
	private static readonly byte[] Hello = Encoding.ASCII.GetBytes("hello world");

	private static string Captured(RequestBodyCaptureStream stream) =>
		Encoding.ASCII.GetString(stream.CapturedBuffer!, 0, stream.BufferedBytes);

	public enum ReadPath { ArraySync, SpanSync, ArrayAsync, MemoryAsync, ReadByte, BeginEnd, CopyTo, CopyToAsync }

	public static TheoryData<ReadPath> ReadPaths() => [.. Enum.GetValues<ReadPath>()];

	private static async Task<int> ReadOnceAsync(Stream stream, ReadPath path, byte[] buffer)
	{
		switch (path)
		{
			case ReadPath.ArraySync:
				return stream.Read(buffer, 0, buffer.Length);
			case ReadPath.SpanSync:
				return stream.Read(buffer.AsSpan());
			case ReadPath.ArrayAsync:
				return await stream.ReadAsync(buffer, 0, buffer.Length);
			case ReadPath.MemoryAsync:
				return await stream.ReadAsync(buffer.AsMemory());
			case ReadPath.ReadByte:
				var b = stream.ReadByte();
				if (b < 0)
					return 0;
				buffer[0] = (byte)b;
				return 1;
			case ReadPath.BeginEnd:
				return await Task.Factory.FromAsync(stream.BeginRead, stream.EndRead, buffer, 0, buffer.Length, null);
			default:
				throw new ArgumentOutOfRangeException(nameof(path));
		}
	}

	private static async Task<byte[]> ReadAllAsync(Stream stream, ReadPath path)
	{
		using var output = new MemoryStream();

		if (path == ReadPath.CopyTo)
			stream.CopyTo(output);
		else if (path == ReadPath.CopyToAsync)
			await stream.CopyToAsync(output);
		else
		{
			var buffer = new byte[4];
			int read;
			while ((read = await ReadOnceAsync(stream, path, buffer)) > 0)
				output.Write(buffer, 0, read);
		}

		return output.ToArray();
	}

	[Theory]
	[MemberData(nameof(ReadPaths))]
	public async Task EveryReadPath_ForwardsTheBytes_AndCapturesThem(ReadPath path)
	{
		using var stream = new RequestBodyCaptureStream(new MemoryStream(Hello), 1024);

		Assert.Equal(Hello, await ReadAllAsync(stream, path));

		Assert.Equal("hello world", Captured(stream));
		Assert.Equal(Hello.Length, stream.TotalBytesRead);
		Assert.True(stream.ReachedEof);
		Assert.False(stream.IsTruncated);
	}

	[Fact]
	public void BeginRead_InvalidArgumentsThrowBeforeReturningAnAsyncResult()
	{
		using var stream = new RequestBodyCaptureStream(new MemoryStream(Hello), 1024);

		Assert.Throws<ArgumentNullException>(() => stream.BeginRead(null!, 0, 0, null, null));
		Assert.Throws<ArgumentOutOfRangeException>(() => stream.BeginRead(new byte[1], -1, 1, null, null));
		Assert.Null(stream.CapturedBuffer);
	}

	[Theory]
	[MemberData(nameof(ReadPaths))]
	public async Task CaptureDeclinedAtReadTime_ForwardsEveryReadPath_WithoutRentingABuffer(ReadPath path)
	{
		var pool = new TrackingPool();
		using var stream = new RequestBodyCaptureStream(new MemoryStream(Hello), 1024, pool, static () => false);

		Assert.Equal(Hello, await ReadAllAsync(stream, path));

		Assert.Equal(0, stream.BufferedBytes);
		Assert.Null(stream.CapturedBuffer);
		Assert.Empty(pool.Rented);
		Assert.False(stream.Faulted);
	}

	[Fact]
	public void CaptureDeclinedAtReadTime_DoesNotResumeWithALaterSuffix()
	{
		var allowed = false;
		using var stream = new RequestBodyCaptureStream(new MemoryStream(Hello), 1024, () => allowed);

		Assert.Equal(1, stream.Read(new byte[1]));
		allowed = true;
		Assert.Equal(Hello[1..], ReadAll(stream));

		Assert.Equal(0, stream.BufferedBytes);
		Assert.Null(stream.CapturedBuffer);
	}

	[Fact]
	public void CaptureEligibilityFailure_DoesNotReachTheApplication()
	{
		var failure = new InvalidOperationException("capture eligibility failed");
		using var stream = new RequestBodyCaptureStream(new MemoryStream(Hello), 1024, () => throw failure);

		Assert.Equal(Hello, ReadAll(stream));

		Assert.Same(failure, stream.FaultException);
		Assert.Null(stream.CapturedBuffer);
	}

	[Theory]
	[MemberData(nameof(ReadPaths))]
	public async Task BodyLongerThanTheCap_IsTruncated_AndForwardedWhole(ReadPath path)
	{
		using var stream = new RequestBodyCaptureStream(new MemoryStream(Hello), 5);

		Assert.Equal(Hello, await ReadAllAsync(stream, path));

		Assert.Equal("hello", Captured(stream));
		Assert.Equal(Hello.Length, stream.TotalBytesRead);
		Assert.True(stream.IsTruncated);
		Assert.True(stream.ReachedEof);
	}

	[Fact]
	public void BodyOfExactlyTheCap_IsNotTruncated()
	{
		using var stream = new RequestBodyCaptureStream(new MemoryStream(Hello), Hello.Length);
		stream.CopyTo(Stream.Null);

		Assert.Equal("hello world", Captured(stream));
		Assert.False(stream.IsTruncated);
	}

	[Fact]
	public void ZeroLengthRead_IsAProbe_NotTheEndOfTheBody()
	{
		using var stream = new RequestBodyCaptureStream(new MemoryStream(Hello), 1024);

		Assert.Equal(0, stream.Read([], 0, 0));
		Assert.Equal(0, stream.Read(Span<byte>.Empty));

		Assert.False(stream.ReachedEof);
		Assert.Null(stream.CapturedBuffer);
	}

	[Fact]
	public void PartialRead_HasNotReachedTheEnd()
	{
		using var stream = new RequestBodyCaptureStream(new MemoryStream(Hello), 1024);

		var buffer = new byte[5];
		Assert.Equal(5, stream.Read(buffer, 0, 5));

		Assert.Equal("hello", Captured(stream));
		Assert.False(stream.ReachedEof);
	}

	[Fact]
	public void ReadsAtAnOffset_CaptureOnlyTheReadBytes()
	{
		using var stream = new RequestBodyCaptureStream(new MemoryStream(Hello), 1024);

		var buffer = new byte[20];
		buffer.AsSpan().Fill((byte)'!');
		Assert.Equal(3, stream.Read(buffer, 7, 3));

		Assert.Equal("hel", Captured(stream));
	}

	[Fact]
	public void LargeBody_GrowsTheBufferUpToTheCap()
	{
		var body = new byte[100_000];
		new Random(42).NextBytes(body);
		var pool = new TrackingPool();

		using var stream = new RequestBodyCaptureStream(new MemoryStream(body), 50_000, pool);
		stream.CopyTo(Stream.Null);

		Assert.Equal(50_000, stream.BufferedBytes);
		Assert.Equal(body.AsSpan(0, 50_000).ToArray(), stream.CapturedBuffer!.AsSpan(0, 50_000).ToArray());
		Assert.All(pool.Rented, length => Assert.True(length <= 50_000, $"Rented {length} bytes for a 50000 byte cap."));

		stream.Release();
		Assert.Equal(pool.Rented.Count, pool.Returned.Count);
	}

	[Fact]
	public void SmallCap_RentsNoMoreThanTheCap()
	{
		var pool = new TrackingPool();
		using var stream = new RequestBodyCaptureStream(new MemoryStream(Hello), 8, pool);
		stream.CopyTo(Stream.Null);

		Assert.Equal([8], pool.Rented);
	}

	[Fact]
	public void NothingRead_RentsNothing()
	{
		var pool = new TrackingPool();
		using var stream = new RequestBodyCaptureStream(new MemoryStream(Hello), 1024, pool);
		stream.Release();

		Assert.Empty(pool.Rented);
	}

	[Fact]
	public void Release_ClearsAndReturnsTheBuffer_Once()
	{
		var pool = new TrackingPool();
		using var stream = new RequestBodyCaptureStream(new MemoryStream(Hello), 1024, pool);
		stream.CopyTo(Stream.Null);
		var buffer = stream.CapturedBuffer!;

		stream.Release();
		stream.Release();

		Assert.True(stream.IsReleased);
		Assert.Null(stream.CapturedBuffer);
		Assert.Single(pool.Returned);
		Assert.All(buffer.Take(Hello.Length), b => Assert.Equal(0, b));
	}

	[Fact]
	public async Task ReleaseDuringTheFirstCapture_StillReturnsTheBuffer()
	{
		var pool = new ConcurrentTrackingPool();
		using var stream = new RequestBodyCaptureStream(new MemoryStream(Hello), 1024, pool);
		Task? release = null;
		pool.OnRent = _ => release = ReleaseConcurrently(stream);

		_ = stream.Read(new byte[Hello.Length], 0, Hello.Length);
		await release!;

		AssertEveryArrayReturnedOnceAndCleared(pool);
		Assert.False(stream.Faulted);
	}

	[Fact]
	public async Task ReleaseWhileTheBufferGrows_ReturnsEveryArrayOnce()
	{
		var pool = new ConcurrentTrackingPool();
		using var stream = new RequestBodyCaptureStream(new MemoryStream(new byte[5000]), 8192, pool);
		Task? release = null;
		pool.OnRent = rentCount =>
		{
			if (rentCount == 2)
				release = ReleaseConcurrently(stream);
		};

		_ = stream.Read(new byte[4096], 0, 4096);
		_ = stream.Read(new byte[4096], 0, 4096);
		await release!;

		AssertEveryArrayReturnedOnceAndCleared(pool);
		Assert.False(stream.Faulted);
	}

	[Fact]
	public void StopCapture_KeepsTheCapture_AndLaterReadsCannotChangeIt()
	{
		var pool = new TrackingPool();
		var body = new byte[5000];
		new Random(42).NextBytes(body);
		using var stream = new RequestBodyCaptureStream(new MemoryStream(body), 8192, pool);
		_ = stream.Read(new byte[4096], 0, 4096);

		stream.StopCapture();
		var buffer = stream.CapturedBuffer!;
		var snapshot = buffer.ToArray();

		// Without the stop, this read would grow the buffer and return the array being decoded to the pool.
		Assert.Equal(body.Length - 4096, ReadAll(stream).Length);

		Assert.Same(buffer, stream.CapturedBuffer);
		Assert.Equal(snapshot, buffer);
		Assert.Equal(4096, stream.BufferedBytes);
		Assert.Equal(4096, stream.TotalBytesRead);
		Assert.False(stream.IsTruncated);
		Assert.False(stream.ReachedEof);
		Assert.Single(pool.Rented);
		Assert.Empty(pool.Returned);

		stream.Release();
		Assert.Single(pool.Returned);
	}

	[Fact]
	public void ReadsAfterRelease_StillForward_ButCaptureNothing()
	{
		var pool = new TrackingPool();
		using var stream = new RequestBodyCaptureStream(new MemoryStream(Hello), 1024, pool);
		stream.Release();

		Assert.Equal(Hello, ReadAll(stream));
		Assert.Null(stream.CapturedBuffer);
		Assert.Empty(pool.Rented);
	}

	[Fact]
	public void Dispose_DisposesTheInnerStream_ButKeepsTheCapture()
	{
		var inner = new MemoryStream(Hello);
		var stream = new RequestBodyCaptureStream(inner, 1024);
		stream.CopyTo(Stream.Null);

		stream.Dispose();

		Assert.False(inner.CanRead);
		Assert.Equal("hello world", Captured(stream));
		stream.Release();
	}

	[Fact]
	public async Task DisposeAsync_DisposesTheInnerStream_ButKeepsTheCapture()
	{
		var inner = new MemoryStream(Hello);
		var stream = new RequestBodyCaptureStream(inner, 1024);
		await stream.CopyToAsync(Stream.Null);

		await stream.DisposeAsync();

		Assert.False(inner.CanRead);
		Assert.Equal("hello world", Captured(stream));
		stream.Release();
	}

	[Fact]
	public void CaptureFailure_IsRecorded_AndNeverReachesTheApplication()
	{
		var failure = new InvalidOperationException("pool exhausted");
		using var stream = new RequestBodyCaptureStream(new MemoryStream(Hello), 1024, new ThrowingPool(failure));

		Assert.Equal(Hello, ReadAll(stream));

		Assert.True(stream.Faulted);
		Assert.Same(failure, stream.FaultException);
		Assert.Equal(Hello.Length, stream.TotalBytesRead);
	}

	[Fact]
	public void InnerStreamExceptions_PropagateUnchanged()
	{
		var failure = new IOException("connection reset");
		using var stream = new RequestBodyCaptureStream(new FailingStream(failure), 1024);

		Assert.Same(failure, Assert.Throws<IOException>(() => stream.Read(new byte[4], 0, 4)));
		Assert.False(stream.Faulted);
	}

	[Fact]
	public async Task Cancellation_IsForwarded()
	{
		using var stream = new RequestBodyCaptureStream(new FailingStream(new IOException()), 1024);
		using var cts = new CancellationTokenSource();
		cts.Cancel();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => _ = await stream.ReadAsync(new byte[4].AsMemory(), cts.Token));
	}

	[Fact]
	public void OtherMembers_ForwardToTheInnerStream()
	{
		var inner = new MemoryStream();
		using var stream = new RequestBodyCaptureStream(inner, 1024);

		Assert.Equal(inner.CanRead, stream.CanRead);
		Assert.Equal(inner.CanSeek, stream.CanSeek);
		Assert.Equal(inner.CanWrite, stream.CanWrite);
		Assert.Equal(inner.CanTimeout, stream.CanTimeout);

		stream.Write(Hello, 0, Hello.Length);
		Assert.Equal(Hello.Length, inner.Length);
		Assert.Equal(Hello.Length, stream.Length);

		stream.Position = 2;
		Assert.Equal(2, inner.Position);
		Assert.Equal(4, stream.Seek(2, SeekOrigin.Current));

		stream.SetLength(3);
		Assert.Equal(3, inner.Length);
		stream.Flush();

		// Writes are not captured.
		Assert.Null(stream.CapturedBuffer);
	}

	[Theory]
	[InlineData(0)]
	[InlineData(-1)]
	public void MaxSize_MustBePositive(int maxSize) =>
		Assert.Throws<ArgumentOutOfRangeException>(() => new RequestBodyCaptureStream(new MemoryStream(), maxSize));

	private static byte[] ReadAll(Stream stream)
	{
		using var output = new MemoryStream();
		stream.CopyTo(output);
		return output.ToArray();
	}

	private sealed class TrackingPool : ArrayPool<byte>
	{
		internal List<int> Rented { get; } = [];
		internal List<byte[]> Returned { get; } = [];

		public override byte[] Rent(int minimumLength)
		{
			Rented.Add(minimumLength);
			return new byte[minimumLength];
		}

		public override void Return(byte[] array, bool clearArray = false) => Returned.Add(array);
	}

	// Runs Release on another thread while the caller is inside a capture, as request-end cleanup can while a late read
	// completes. Unsynchronised, Release finishes at once; synchronised, it waits until the capture ends.
	private static Task ReleaseConcurrently(RequestBodyCaptureStream stream)
	{
		using var started = new ManualResetEventSlim();
		var release = Task.Run(() =>
		{
			started.Set();
			stream.Release();
		});

		started.Wait();
		SpinWait.SpinUntil(() => release.IsCompleted, TimeSpan.FromMilliseconds(100));
		return release;
	}

	private static void AssertEveryArrayReturnedOnceAndCleared(ConcurrentTrackingPool pool)
	{
		var rented = pool.Rented;
		var returned = pool.Returned;

		Assert.NotEmpty(rented);
		Assert.Equal(rented.Count, returned.Count);
		Assert.All(rented, array => Assert.Single(returned, r => ReferenceEquals(r, array)));
		Assert.All(returned, array => Assert.All(array, b => Assert.Equal(0, b)));
	}

	private sealed class ConcurrentTrackingPool : ArrayPool<byte>
	{
		private readonly Lock _lock = new();
		private readonly List<byte[]> _rented = [];
		private readonly List<byte[]> _returned = [];

		/// <summary>Invoked with the 1-based rent count before each rented array is handed out.</summary>
		internal Action<int>? OnRent { get; set; }

		internal List<byte[]> Rented
		{
			get
			{
				using (_lock.EnterScope())
					return [.. _rented];
			}
		}

		internal List<byte[]> Returned
		{
			get
			{
				using (_lock.EnterScope())
					return [.. _returned];
			}
		}

		public override byte[] Rent(int minimumLength)
		{
			var array = new byte[minimumLength];
			int rentCount;
			using (_lock.EnterScope())
			{
				_rented.Add(array);
				rentCount = _rented.Count;
			}

			OnRent?.Invoke(rentCount);
			return array;
		}

		public override void Return(byte[] array, bool clearArray = false)
		{
			using (_lock.EnterScope())
				_returned.Add(array);
		}
	}

	private sealed class ThrowingPool(Exception failure) : ArrayPool<byte>
	{
		public override byte[] Rent(int minimumLength) => throw failure;

		public override void Return(byte[] array, bool clearArray = false) { }
	}

	private sealed class FailingStream(Exception failure) : Stream
	{
		public override bool CanRead => true;
		public override bool CanSeek => false;
		public override bool CanWrite => false;
		public override long Length => throw new NotSupportedException();
		public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

		public override int Read(byte[] buffer, int offset, int count) => throw failure;

		public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
			cancellationToken.IsCancellationRequested ? ValueTask.FromCanceled<int>(cancellationToken) : ValueTask.FromException<int>(failure);

		public override void Flush() { }
		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
		public override void SetLength(long value) => throw new NotSupportedException();
		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	}
}
