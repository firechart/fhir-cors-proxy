using System.Buffers;

namespace FireChart.FhirCorsProxy.Rewriting;

// Reads a text from another stream with its addresses replaced. Holds one part of it, never the whole
internal sealed class RewritingStream(Stream source, AddressMap map) : Stream
{
    private const int PartSize = 32 * 1024;

    private readonly AddressRewriter _rewriter = new(map);
    private readonly ArrayBufferWriter<byte> _ready = new(PartSize + 1024);
    private byte[]? _part = ArrayPool<byte>.Shared.Rent(PartSize);
    private int _taken;
    private bool _isEnded;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_part is null, this);

        while (_taken == _ready.WrittenCount && !_isEnded)
        {
            _ready.ResetWrittenCount();
            _taken = 0;

            var read = await source.ReadAsync(_part.AsMemory(0, PartSize), cancellationToken);
            _isEnded = read == 0;
            _rewriter.Write(_part.AsSpan(0, read), _ready, _isEnded);
        }

        var count = Math.Min(buffer.Length, _ready.WrittenCount - _taken);
        _ready.WrittenSpan.Slice(_taken, count).CopyTo(buffer.Span);
        _taken += count;
        return count;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Read asynchronously.");

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && _part is not null)
        {
            ArrayPool<byte>.Shared.Return(_part);
            _part = null;
            source.Dispose();
        }

        base.Dispose(disposing);
    }
}
