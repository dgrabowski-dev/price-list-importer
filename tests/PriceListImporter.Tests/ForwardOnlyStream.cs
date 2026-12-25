namespace PriceListImporter.Tests;

/// <summary>
/// A stream like an HTTP request body: it cannot seek, hands out small chunks, and counts what was read. Optionally runs an action on
/// the first read, to cancel a token while the "upload" is still arriving.
/// </summary>
internal sealed class ForwardOnlyStream(byte[] content, Action? onFirstRead = null, int chunkSize = 1024) : Stream
{
    private int position;
    private Action? onFirstRead = onFirstRead;

    public int BytesRead => position;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        Interlocked.Exchange(ref onFirstRead, null)?.Invoke();
        var n = Math.Min(Math.Min(count, chunkSize), content.Length - position);
        Array.Copy(content, position, buffer, offset, n);
        position += n;
        return n;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        Interlocked.Exchange(ref onFirstRead, null)?.Invoke();
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        var n = Math.Min(Math.Min(buffer.Length, chunkSize), content.Length - position);
        content.AsMemory(position, n).CopyTo(buffer);
        position += n;
        return n;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
