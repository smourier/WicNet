namespace WicNet;

public sealed unsafe class WicBitmapLockMemoryManager(WicBitmapLock bitmapLock) : MemoryManager<byte>
{
    public override Span<byte> GetSpan() => bitmapLock.AsSpan();

    public override MemoryHandle Pin(int elementIndex = 0) => new((byte*)bitmapLock.DataPointer + elementIndex);

    public override void Unpin()
    {
    }

    protected override void Dispose(bool disposing)
    {
    }
}
