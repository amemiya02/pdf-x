namespace PdfX.Core;

/// <summary>
/// A finished raster: BGRA8, premultiplied, fully opaque over a white page, top-down rows.
/// The pixel memory is pooled native memory; Dispose returns it. Copy before disposing.
/// </summary>
public sealed unsafe class RenderedTile : IDisposable
{
    public TileRequest Request { get; }
    public int Width { get; }
    public int Height { get; }
    public int Stride { get; }
    public nint Pixels { get; }
    public Span<byte> AsSpan() => new((void*)Pixels, Stride * Height);

    internal RenderedTile(TileRequest request, nint pixels, int width, int height, int stride)
    {
        Request = request; Pixels = pixels; Width = width; Height = height; Stride = stride;
    }

    private int _disposed;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            Engine.PixelPool.Return(Pixels, (long)Stride * Height);
    }
}
