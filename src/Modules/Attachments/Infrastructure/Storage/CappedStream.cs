namespace ChatServer.Modules.Attachments.Infrastructure.Storage;

/// <summary>
/// Read-only stream of <c>prefix + inner</c> that stops after <c>limit</c> bytes and sets <see cref="Exceeded"/>
/// if the source had more. Lets an upload be streamed to disk while the size cap is enforced as bytes arrive
/// (INV-11, INV-12), without buffering the file or throwing for an expected failure.
/// </summary>
internal sealed class CappedStream(byte[] prefix, Stream inner, long limit) : Stream
{
    private int _prefixPosition;
    private bool _finished;

    public bool Exceeded { get; private set; }

    public long BytesRead { get; private set; }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => BytesRead;
        set => throw new NotSupportedException();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_finished || buffer.Length == 0)
        {
            return 0;
        }

        var remaining = limit - BytesRead;
        if (remaining <= 0)
        {
            // At the cap: any further byte from the source means the upload is too large.
            var probe = new byte[1];
            Exceeded = _prefixPosition < prefix.Length || await inner.ReadAsync(probe, cancellationToken) > 0;
            _finished = true;
            return 0;
        }

        var wanted = (int)Math.Min(buffer.Length, remaining);
        int read;
        if (_prefixPosition < prefix.Length)
        {
            read = Math.Min(wanted, prefix.Length - _prefixPosition);
            prefix.AsSpan(_prefixPosition, read).CopyTo(buffer.Span);
            _prefixPosition += read;
        }
        else
        {
            read = await inner.ReadAsync(buffer[..wanted], cancellationToken);
            if (read == 0)
            {
                _finished = true;
            }
        }

        BytesRead += read;
        return read;
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Use ReadAsync.");

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
