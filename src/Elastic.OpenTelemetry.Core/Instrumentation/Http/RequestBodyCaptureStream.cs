// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information

#if NET
using System.Buffers;

namespace Elastic.OpenTelemetry.Instrumentation.Http;

/// <summary>
/// Wraps an ASP.NET Core request body and keeps a copy of the first bytes the application reads through it.
/// </summary>
/// <remarks>
/// <para>
/// The inner stream is only used when the application uses this stream. Capture sees the bytes each read returns,
/// including read-ahead by readers and pipes, not only what the application consumes.
/// </para>
/// <para>
/// A capture failure stops capture and is recorded in <see cref="FaultException"/>; it never reaches the application.
/// The captured bytes are kept until <see cref="Release"/>, even if the application disposes the stream.
/// </para>
/// <para>
/// Reads are expected one at a time, but <see cref="StopCapture"/> and <see cref="Release"/> may run while a read
/// completes, such as when the request ends while the application is still reading.
/// </para>
/// </remarks>
internal sealed class RequestBodyCaptureStream : Stream
{
	private const int InitialBufferSize = 4096;

	private readonly Stream _inner;
	private readonly ArrayPool<byte> _pool;
	private readonly Func<bool>? _canCapture;

	// Request-end cleanup can run while a late read is capturing. The lock keeps the buffer from being written or
	// replaced once it may have been returned to the pool, where another component could already be using it.
	private readonly Lock _lock = new();

	private byte[]? _buffer;
	private bool _captureStopped;
	private bool _released;

	internal RequestBodyCaptureStream(Stream inner, int maxSize, Func<bool>? canCapture = null)
		: this(inner, maxSize, ArrayPool<byte>.Shared, canCapture) { }

	internal RequestBodyCaptureStream(Stream inner, int maxSize, ArrayPool<byte> pool, Func<bool>? canCapture = null)
	{
		ArgumentNullException.ThrowIfNull(inner);
		ArgumentOutOfRangeException.ThrowIfLessThan(maxSize, 1);

		_inner = inner;
		_pool = pool;
		_canCapture = canCapture;
		MaxSize = maxSize;
	}

	/// <summary>
	/// The maximum number of bytes retained.
	/// </summary>
	internal int MaxSize { get; }

	/// <summary>
	/// The number of bytes retained.
	/// </summary>
	internal int BufferedBytes { get; private set; }

	/// <summary>
	/// The number of bytes read through the stream until capture stopped, saturating at <see cref="long.MaxValue"/>.
	/// </summary>
	internal long TotalBytesRead { get; private set; }

	/// <summary>
	/// <c>true</c> when more bytes were read than retained.
	/// </summary>
	internal bool IsTruncated => TotalBytesRead > BufferedBytes;

	/// <summary>
	/// <c>true</c> once a read for a non-empty buffer has returned zero bytes: the body ended.
	/// </summary>
	internal bool ReachedEof { get; private set; }

	/// <summary>
	/// <c>true</c> when capture stopped because of a failure in its bookkeeping.
	/// </summary>
	internal bool Faulted => FaultException is not null;

	/// <summary>
	/// The first capture failure, if any.
	/// </summary>
	internal Exception? FaultException { get; private set; }

	/// <summary>
	/// <c>true</c> once <see cref="Release"/> has run.
	/// </summary>
	internal bool IsReleased => _released;

	/// <summary>
	/// The retained bytes, the first <see cref="BufferedBytes"/> of the array; <c>null</c> when nothing was retained or
	/// after <see cref="Release"/>.
	/// </summary>
	internal byte[]? CapturedBuffer => _buffer;

	/// <summary>
	/// Stops capture for good but keeps what was captured: once this returns, no read changes the captured bytes or the
	/// values describing them, so they can be read while the application is still reading. Later reads still forward
	/// to the inner stream.
	/// </summary>
	internal void StopCapture()
	{
		using (_lock.EnterScope())
			_captureStopped = true;
	}

	/// <summary>
	/// Stops capture for good and returns the storage, cleared, to the pool. Later reads still forward to the inner stream.
	/// </summary>
	internal void Release()
	{
		using (_lock.EnterScope())
		{
			if (_released)
				return;

			_captureStopped = true;
			_released = true;
			ReturnBuffer(_buffer, BufferedBytes);
			_buffer = null;
		}
	}

	public override int Read(byte[] buffer, int offset, int count)
	{
		var read = _inner.Read(buffer, offset, count);
		Capture(buffer.AsSpan(offset, read), requested: count);
		return read;
	}

	public override int Read(Span<byte> buffer)
	{
		var read = _inner.Read(buffer);
		Capture(buffer[..read], requested: buffer.Length);
		return read;
	}

	public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
	{
		var read = await _inner.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false);
		Capture(buffer.AsSpan(offset, read), requested: count);
		return read;
	}

	public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
	{
		var read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
		Capture(buffer.Span[..read], requested: buffer.Length);
		return read;
	}

	// Stream's default APM implementation uses synchronous Read, which servers can disallow.
	public override IAsyncResult BeginRead(byte[] buffer, int offset, int count, AsyncCallback? callback, object? state)
	{
		ValidateBufferArguments(buffer, offset, count);
		return TaskToAsyncResult.Begin(ReadAsync(buffer, offset, count), callback, state);
	}

	public override int EndRead(IAsyncResult asyncResult) => TaskToAsyncResult.End<int>(asyncResult);

	public override bool CanRead => _inner.CanRead;

	public override bool CanSeek => _inner.CanSeek;

	public override bool CanWrite => _inner.CanWrite;

	public override bool CanTimeout => _inner.CanTimeout;

	public override int ReadTimeout
	{
		get => _inner.ReadTimeout;
		set => _inner.ReadTimeout = value;
	}

	public override int WriteTimeout
	{
		get => _inner.WriteTimeout;
		set => _inner.WriteTimeout = value;
	}

	public override long Length => _inner.Length;

	public override long Position
	{
		get => _inner.Position;
		set => _inner.Position = value;
	}

	public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

	public override void SetLength(long value) => _inner.SetLength(value);

	public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);

	public override void Write(ReadOnlySpan<byte> buffer) => _inner.Write(buffer);

	public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
		_inner.WriteAsync(buffer, offset, count, cancellationToken);

	public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
		_inner.WriteAsync(buffer, cancellationToken);

	public override void Flush() => _inner.Flush();

	public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);

	protected override void Dispose(bool disposing)
	{
		// The capture survives disposal: the buffer is released by the request-end cleanup.
		if (disposing)
			_inner.Dispose();

		base.Dispose(disposing);
	}

	public override ValueTask DisposeAsync() => _inner.DisposeAsync();

	private void Capture(ReadOnlySpan<byte> data, int requested)
	{
		using (_lock.EnterScope())
		{
			if (_captureStopped)
				return;

			try
			{
				if (data.Length == 0)
				{
					// A zero-length read is a probe, not the end of the body.
					if (requested > 0)
						ReachedEof = true;

					return;
				}

				TotalBytesRead = TotalBytesRead > long.MaxValue - data.Length ? long.MaxValue : TotalBytesRead + data.Length;

				if (Faulted || BufferedBytes >= MaxSize)
					return;

				if (_canCapture?.Invoke() == false)
				{
					_captureStopped = true;
					return;
				}

				var toCopy = Math.Min(data.Length, MaxSize - BufferedBytes);
				EnsureCapacity(BufferedBytes + toCopy);
				data[..toCopy].CopyTo(_buffer.AsSpan(BufferedBytes));
				BufferedBytes += toCopy;
			}
			catch (Exception ex)
			{
				FaultException ??= ex;
			}
		}
	}

	private void EnsureCapacity(int needed)
	{
		if (_buffer is null)
		{
			_buffer = _pool.Rent(Math.Max(Math.Min(MaxSize, InitialBufferSize), needed));
			return;
		}

		// Pool buckets can be larger than requested; only MaxSize bytes are ever used.
		var usable = Math.Min(_buffer.Length, MaxSize);
		if (needed <= usable)
			return;

		// Doubling bounded by the cap, without overflow.
		var grown = Math.Max(usable + Math.Min(usable, MaxSize - usable), needed);
		var larger = _pool.Rent(grown);

		_buffer.AsSpan(0, BufferedBytes).CopyTo(larger);
		ReturnBuffer(_buffer, BufferedBytes);
		_buffer = larger;
	}

	private void ReturnBuffer(byte[]? buffer, int used)
	{
		if (buffer is null)
			return;

		// The bytes are request content; clear them before the array can be reused.
		Array.Clear(buffer, 0, Math.Min(used, buffer.Length));
		_pool.Return(buffer);
	}
}
#endif
