using System.Buffers.Binary;

namespace WicNet;

public sealed class WicBitmapSource : InterlockedComObject<IWICBitmapSource>, IComparable, IComparable<WicBitmapSource>
{
    private WicPalette? _palette;

    public WicBitmapSource(IComObject<IWICBitmapSource> comObject)
        : base(comObject)
    {
    }

    public WicBitmapSource(uint width, uint height, Guid pixelFormat, WICBitmapCreateCacheOption option = WICBitmapCreateCacheOption.WICBitmapCacheOnDemand)
        : base(WicImagingFactory.CreateBitmap(width, height, pixelFormat, option))
    {
    }

    public uint DecoderFrameCount { get; internal set; } = 1;
    public IconInformation? IconInformation { get; internal set; }
    public D2D_SIZE_U Size => new(Width, Height);
    public D2D_RECT_U Bounds => new() { right = Width, bottom = Height };
    public uint DefaultStride => Utilities.Extensions.GetStride(Width, WicPixelFormat?.BitsPerPixel ?? 0);
    public uint MinimumStride => checked((uint)(((ulong)Width * (WicPixelFormat?.BitsPerPixel ?? 0) + 7) / 8));
    public bool IsSupportedRenderTarget => IsSupportedRenderTargetFormat(PixelFormat);

    public WicPalette? Palette
    {
        get
        {
            if (_palette == null)
            {
                var palette = new WicPalette();
                try
                {
                    NativeObject.CopyPalette(palette.ComObject.Object).ThrowOnError(false);
                    if (palette.ColorCount != 0)
                    {
                        _palette = palette;
                    }
                }
                finally
                {
                    if (!ReferenceEquals(_palette, palette))
                        palette.Dispose();
                }
            }
            return _palette;
        }
        set
        {
            if (ReferenceEquals(_palette, value))
                return;

            _palette?.Dispose();
            _palette = value;
        }
    }

    public WicPixelFormat? WicPixelFormat => WicImagingComponent.FromClsid<WicPixelFormat>(PixelFormat);
    public Guid PixelFormat
    {
        get
        {
            NativeObject.GetPixelFormat(out var pixelFormat);
            return pixelFormat;
        }
    }

    public uint Width
    {
        get
        {
            NativeObject.GetSize(out var width, out _);
            return width;
        }
    }

    public uint Height
    {
        get
        {
            NativeObject.GetSize(out _, out var height);
            return height;
        }
    }

    public double DpiX
    {
        get
        {
            NativeObject.GetResolution(out var dpix, out _);
            return dpix;
        }
    }

    public double DpiY
    {
        get
        {
            NativeObject.GetResolution(out _, out var dpiy);
            return dpiy;
        }
    }

    public uint Stride
    {
        get
        {
            var format = WicPixelFormat;
            if (format == null)
                return 0;

            return format.BitsPerPixel * Width / 8;
        }
    }

    public override string ToString() => Size.ToString();

    public Stream? GetStream()
    {
        if (NativeObject is not IWICStreamProvider prov)
            return null;

        var strm = prov.GetStream();
        var sois = new StreamOnIStream(strm, true);
        return sois;
    }

    public Coordinates? GetCoordinates() => Coordinates.Get(this);
    public bool TryGetCoordinates(out Coordinates coordinates) => Coordinates.TryGet(this, out coordinates);
    public PHOTO_ORIENTATION? GetOrientation()
    {
        using var reader = GetMetadataReader();
        if (reader == null)
            return null;

        var orientation = new WicMetadataPolicies(reader).PhotoOrientation;
        if (!orientation.HasValue)
            return null;

        return (PHOTO_ORIENTATION)orientation.Value;
    }

    public WicBitmapSource? GetThumbnail()
    {
        var bmp = (NativeObject as IWICBitmapFrameDecode)?.GetThumbnail();
        return bmp != null ? new WicBitmapSource(bmp) : null;
    }

    public WicMetadataQueryReader? GetMetadataReader()
    {
        var reader = (NativeObject as IWICBitmapFrameDecode)?.GetMetadataQueryReader();
        return reader != null ? new WicMetadataQueryReader(reader) : null;
    }

    public IReadOnlyList<WicColorContext> GetColorContexts()
    {
        var list = new List<WicColorContext>();
        var contexts = (NativeObject as IWICBitmapFrameDecode)?.GetColorContexts();
        if (contexts != null)
        {
            list.AddRange(contexts.Select(cc => new WicColorContext(cc)));
        }
        return list;
    }

    public WicColorContext? GetBestColorContext() => GetBestColorContext(GetColorContexts());
    public static WicColorContext? GetBestColorContext(IEnumerable<WicColorContext> contexts)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        var items = contexts.ToArray();
        if (items.Length == 0)
            return null;

        if (items.Length == 1)
            return items[0];

        // https://stackoverflow.com/a/70215280/403671
        // get last not uncalibrated color context
        WicColorContext? best = null;
        foreach (var ctx in items.Reverse())
        {
            if (ctx.ExifColorSpace.HasValue && ctx.ExifColorSpace.Value == 0xFFFF)
                continue;

            best = ctx;
        }

        // last resort
        best ??= items[^1];
        foreach (var context in items)
        {
            if (best?.Equals(context) == true)
                continue;

            context.Dispose();
        }
        return best;
    }

    [SupportedOSPlatform("windows8.0")]
    public WicBitmapSource GetColorTransform(WicColorContext sourceColorContext, WicColorContext destinationColorContext, Guid destinationPixelFormat)
    {
        ArgumentNullException.ThrowIfNull(sourceColorContext);
        ArgumentNullException.ThrowIfNull(destinationColorContext);
        var transformer = WicImagingFactory.CreateColorTransformer();
        try
        {
            transformer.Initialize(ComObject, sourceColorContext.ComObject, destinationColorContext.ComObject, destinationPixelFormat);
            return new WicBitmapSource(transformer);
        }
        catch
        {
            transformer.Dispose();
            throw;
        }
    }

    public void CenterClip(uint? width, uint? height)
    {
        if (!width.HasValue && !height.HasValue)
            return;

        var rect = new WICRect();
        var w = Width;
        var h = Height;
        if (width.HasValue && width.Value < w)
        {
            rect.Width = (int)width.Value;
            rect.X = (int)((w - width.Value) / 2);
        }
        else
        {
            rect.Width = (int)w;
            rect.X = 0;
        }

        if (height.HasValue && height.Value < h)
        {
            rect.Height = (int)height.Value;
            rect.Y = (int)((h - height.Value) / 2);
        }
        else
        {
            rect.Height = (int)h;
            rect.Y = 0;
        }

        var clip = WicImagingFactory.CreateBitmapClipper();
        try
        {
            clip.Object.Initialize(NativeObject, rect).ThrowOnError();
        }
        catch
        {
            clip.Dispose();
            throw;
        }
        ExchangeDisposable(clip);
    }

    public void Clip(int left, int top, int width, int height)
    {
        var rect = new WICRect
        {
            X = left,
            Y = top,
            Width = width,
            Height = height
        };

        var clip = WicImagingFactory.CreateBitmapClipper();
        try
        {
            clip.Object.Initialize(NativeObject, rect).ThrowOnError();
        }
        catch
        {
            clip.Dispose();
            throw;
        }
        ExchangeDisposable(clip);
    }

    public void FlipRotate(WICBitmapTransformOptions options)
    {
        var clip = WicImagingFactory.CreateBitmapFlipRotator();
        try
        {
            clip.Object.Initialize(NativeObject, options).ThrowOnError();
        }
        catch
        {
            clip.Dispose();
            throw;
        }
        ExchangeDisposable(clip);
    }

    public bool ConvertTo(
        Guid pixelFormat,
        WICBitmapDitherType ditherType = WICBitmapDitherType.WICBitmapDitherTypeNone,
        WicPalette? palette = null,
        double alphaThresholdPercent = 0,
        WICBitmapPaletteType paletteTranslate = WICBitmapPaletteType.WICBitmapPaletteTypeCustom)
    {
        if (pixelFormat == PixelFormat)
            return false;

        if (WicPixelFormat == null)
            throw new InvalidOperationException();

        var cvt = WicPixelFormat.GetPixelFormatConvertersTo(pixelFormat).FirstOrDefault();
        if (cvt == null)
        {
            var pf = WicPixelFormat.FromClsid(pixelFormat);
            var format = pf?.ToString() ?? pixelFormat.ToString();
            throw new WicNetException("WIC0005: There's no converter available to convert from '" + WicPixelFormat + "' to '" + format + "'.");
        }

        var converter = cvt.Convert(this, pixelFormat, ditherType, palette, alphaThresholdPercent, paletteTranslate);
        ExchangeDisposable(converter);
        return true;
    }

    public void CopyPixels(uint bufferSize, nint buffer, uint? stride = null)
    {
        ArgumentOutOfRangeException.ThrowIfZero(buffer);
        stride ??= DefaultStride;
        NativeObject.CopyPixels(0, stride.Value, bufferSize, buffer).ThrowOnError();
    }

    public unsafe void CopyPixels(int left, int top, uint width, uint height, uint bufferSize, nint buffer, uint? stride = null)
    {
        ArgumentOutOfRangeException.ThrowIfZero(buffer);
        stride ??= DefaultStride;
        var rect = new WICRect
        {
            X = left,
            Y = top,
            Width = (int)width,
            Height = (int)height
        };
        NativeObject.CopyPixels((nint)(&rect), stride.Value, bufferSize, buffer).ThrowOnError();
    }

    public void CopyPixels(Span<byte> buffer, uint? stride = null) => CopyPixels(0, 0, Width, Height, buffer, stride);

    public byte[] CopyPixels(uint? stride = null) => CopyPixels(0, 0, Width, Height, stride);
    public byte[] CopyPixels(int left, int top, uint width, uint height, uint? stride = null)
    {
        stride ??= DefaultStride;
        var size = checked(height * stride.Value);
        var bytes = new byte[size];
        if (size > 0)
        {
            CopyPixels(left, top, width, height, bytes, stride);
        }
        return bytes;
    }

    public unsafe void CopyPixels(int left, int top, uint width, uint height, Span<byte> buffer, uint? stride = null)
    {
        if (buffer.IsEmpty)
            throw new ArgumentOutOfRangeException(nameof(buffer));

        stride ??= DefaultStride;
        var rect = new WICRect
        {
            X = left,
            Y = top,
            Width = (int)width,
            Height = (int)height
        };

        fixed (byte* ptr = buffer)
        {
            NativeObject.CopyPixels((nint)(&rect), stride.Value, (uint)buffer.Length, (nint)ptr).ThrowOnError();
        }
    }

    public void WithSoftwareBitmap(bool forceReadOnly, Action<nint> action, bool throwOnError = true)
    {
        ArgumentNullException.ThrowIfNull(action);
        var softwareBitmap = ToSoftwareBitmap(forceReadOnly, throwOnError);
        try
        {
            action(softwareBitmap);
        }
        finally
        {
            if (softwareBitmap != 0)
            {
                Marshal.Release(softwareBitmap);
            }
        }
    }

    public T WithSoftwareBitmap<T>(bool forceReadOnly, Func<nint, T> func, bool throwOnError = true)
    {
        ArgumentNullException.ThrowIfNull(func);
        var softwareBitmap = ToSoftwareBitmap(forceReadOnly, throwOnError);
        try
        {
            return func(softwareBitmap);
        }
        finally
        {
            if (softwareBitmap != 0)
            {
                Marshal.Release(softwareBitmap);
            }
        }
    }

    public nint ToSoftwareBitmap(bool forceReadOnly, bool throwOnError = true)
    {
        if (NativeObject is not IWICBitmap bmp)
            throw new WicNetException("WIC0004: Converting to WinRT SoftwareBitmap is only supported on in-memory bitmaps. You must Clone this bitmap first.");

        using var factory = ComObject<ISoftwareBitmapNativeFactory>.CoCreate(Constants.CLSID_SoftwareBitmapNativeFactory)!;

        // note: parameter incorrect is probably a format issue
        // SoftwareBitmap only supports a few https://learn.microsoft.com/en-us/uwp/api/windows.graphics.imaging.bitmappixelformat
        // and SoftwareBitmapSource only supports Brga8...
        factory.Object.CreateFromWICBitmap(bmp, forceReadOnly, Constants.IID_ISoftwareBitmap, out var softwareBitmap).ThrowOnError(throwOnError);
        return softwareBitmap;
    }

    // use it like this 
    //    var wic = WicBitmapSource.FromSoftwareBitmap(((IWinRTObject)softwareBitmap).NativeObject.ThisPtr);
    public static WicBitmapSource? FromSoftwareBitmap(nint nativeSoftwareBitmap)
    {
        if (nativeSoftwareBitmap == 0)
            return null;

        using var native = DirectN.Extensions.Com.ComObject.FromPointer<ISoftwareBitmapNative>(nativeSoftwareBitmap);
        if (native == null)
            return null;

        native.Object.GetData(typeof(IWICBitmap).GUID, out var unk);
        if (unk == 0)
            return null;

        var bmp = DirectN.Extensions.Com.ComObject.FromPointer<IWICBitmapSource>(unk)!;
        return new WicBitmapSource(bmp);
    }

    public unsafe HBITMAP ToHBITMAP(
        WICBitmapDitherType ditherType = WICBitmapDitherType.WICBitmapDitherTypeNone,
        WicPalette? palette = null,
        double alphaThresholdPercent = 0,
        WICBitmapPaletteType paletteTranslate = WICBitmapPaletteType.WICBitmapPaletteTypeCustom)
    {
        ConvertTo(WicPixelFormat.GUID_WICPixelFormat32bppPBGRA, ditherType, palette, alphaThresholdPercent, paletteTranslate);
        var size = Size;

        var bmi = new BITMAPINFO();
        bmi.bmiHeader.biSize = (uint)sizeof(BITMAPINFOHEADER);
        bmi.bmiHeader.biWidth = (int)size.width;
        bmi.bmiHeader.biHeight = -(int)size.height; // top-down
        bmi.bmiHeader.biPlanes = 1;
        bmi.bmiHeader.biBitCount = 32;
        bmi.bmiHeader.biCompression = Constants.BI_RGB;

        var hdc = Functions.GetDC(0);
        var hBitmap = Functions.CreateDIBSection(hdc, bmi, DIB_USAGE.DIB_RGB_COLORS, out var pixels, 0, 0);
        _ = Functions.ReleaseDC(0, hdc);

        if (hBitmap != 0 && pixels != 0)
        {
            CopyPixels(size.width * 4 * size.height, pixels);
        }
        return hBitmap;
    }

    public static unsafe WicBitmapSource? FromEMF(byte[] buffer, SIZE? targetSize = null)
    {
        if (buffer == null || buffer.Length == 0)
            return null;

        fixed (byte* ptr = buffer)
        {
            return FromEMF((nint)ptr, (uint)buffer.Length, targetSize);
        }
    }

    public static unsafe WicBitmapSource? FromEMF(ReadOnlySpan<byte> buffer, SIZE? targetSize = null)
    {
        if (buffer.IsEmpty)
            return null;

        fixed (byte* ptr = buffer)
        {
            return FromEMF((nint)ptr, (uint)buffer.Length, targetSize);
        }
    }

    public static WicBitmapSource? FromEMF(Stream? header, SIZE? targetSize = null)
    {
        if (header == null)
            return null;

        using var mem = IntPtrBuffer.FromStream(header);
        return FromEMF(mem.DangerousGetHandle(), (uint)mem.ByteLength, targetSize);
    }

    public static unsafe WicBitmapSource? FromEMF(nint bits, uint bitsSize, SIZE? targetSize = null)
    {
        if (bits == 0 || bitsSize == 0)
            return null;

        if (targetSize.HasValue && !TryGetMetafileBufferSize(targetSize.Value.cx, targetSize.Value.cy, out _, out _))
            return null;

        var hemf = Functions.SetEnhMetaFileBits(bitsSize, bits);
        if (hemf == 0)
            return null;

        try
        {
            var header = new ENHMETAHEADER { nSize = (uint)sizeof(ENHMETAHEADER) };
            if (Functions.GetEnhMetaFileHeader(hemf, header.nSize, (nint)(&header)) == 0)
                return null;

            int w;
            int h;
            if (targetSize != null)
            {
                w = targetSize.Value.cx;
                h = targetSize.Value.cy;
            }
            else
            {
                var width = (long)header.rclBounds.right - header.rclBounds.left;
                var height = (long)header.rclBounds.bottom - header.rclBounds.top;
                if (!TryGetMetafileBufferSize(width, height, out _, out _))
                    return null;

                w = (int)width;
                h = (int)height;
            }

            return Play(hemf, w, h);
        }
        finally
        {
            Functions.DeleteEnhMetaFile(hemf);
        }
    }

    private static bool TryGetMetafileBufferSize(long width, long height, out int stride, out int byteCount)
    {
        stride = 0;
        byteCount = 0;
        if (width <= 0 || height <= 0 || width > int.MaxValue || height > int.MaxValue)
            return false;

        var rowSize = width * 4;
        if (rowSize > Array.MaxLength / height)
            return false;

        stride = (int)rowSize;
        byteCount = (int)(rowSize * height);
        return true;
    }

    private static WicBitmapSource? Play(nint hemf, int w, int h)
    {
        if (!TryGetMetafileBufferSize(w, h, out var stride, out var byteCount))
            return null;

        var bmi = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)Unsafe.SizeOf<BITMAPINFOHEADER>(),
                biWidth = w,
                biHeight = -h, // top-down, matches WIC row order
                biPlanes = 1,
                biBitCount = 32,
                biCompression = Constants.BI_RGB,
            }
        };

        var memDc = Functions.CreateCompatibleDC(0);
        if (memDc == 0)
            return null;

        var hbmp = Functions.CreateDIBSection(memDc, bmi, DIB_USAGE.DIB_RGB_COLORS, out var pBits, 0, 0);
        if (hbmp == 0)
        {
            Functions.DeleteDC(memDc);
            return null;
        }

        try
        {
            var old = Functions.SelectObject(memDc, new(hbmp));

            try
            {
                // GDI metafile playback writes RGB but leaves alpha = 0; start opaque white.
                unsafe { new Span<byte>((void*)pBits, byteCount).Fill(0xFF); }

                var rect = new RECT { left = 0, top = 0, right = w, bottom = h };
                Functions.PlayEnhMetaFile(memDc, hemf, rect);
                Functions.GdiFlush();
            }
            finally
            {
                Functions.SelectObject(memDc, old);
            }

            // CreateBitmapFromMemory copies, so the DIB can die right after.
            var buffer = new byte[byteCount];
            Marshal.Copy(pBits, buffer, 0, byteCount);
            return FromMemory((uint)w, (uint)h, WicPixelFormat.GUID_WICPixelFormat32bppBGR, (uint)stride, buffer);
        }
        finally
        {
            Functions.DeleteObject(new(hbmp));
            Functions.DeleteDC(memDc);
        }
    }

    public static unsafe WicBitmapSource? FromWMF(byte[] buffer, SIZE? targetSize = null, int dpi = 96)
    {
        if (buffer == null || buffer.Length == 0)
            return null;

        fixed (byte* ptr = buffer)
        {
            return FromWMF((nint)ptr, (uint)buffer.Length, targetSize, dpi);
        }
    }

    public static unsafe WicBitmapSource? FromWMF(ReadOnlySpan<byte> buffer, SIZE? targetSize = null, int dpi = 96)
    {
        if (buffer.IsEmpty)
            return null;

        fixed (byte* ptr = buffer)
        {
            return FromWMF((nint)ptr, (uint)buffer.Length, targetSize, dpi);
        }
    }

    public static WicBitmapSource? FromWMF(Stream? header, SIZE? targetSize = null, int dpi = 96)
    {
        if (header == null)
            return null;

        using var mem = IntPtrBuffer.FromStream(header);
        return FromWMF(mem.DangerousGetHandle(), (uint)mem.ByteLength, targetSize, dpi);
    }

    public static unsafe WicBitmapSource? FromWMF(nint bits, uint bitsSize, SIZE? targetSize = null, int dpi = 96)
    {
        if (bits == 0 || bitsSize < 4)
            return null;

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dpi);
        if (targetSize.HasValue && !TryGetMetafileBufferSize(targetSize.Value.cx, targetSize.Value.cy, out _, out _))
            return null;

        var span = new ReadOnlySpan<byte>((void*)bits, (int)Math.Min(bitsSize, 22u));
        var placeable = bitsSize >= 22 && BinaryPrimitives.ReadUInt32LittleEndian(span) == 0x9AC6CDD7;

        nint wmfPtr;
        uint wmfSize;
        long himetricW, himetricH, pxW, pxH;

        if (placeable)
        {
            var left = BinaryPrimitives.ReadInt16LittleEndian(span[6..]);
            var top = BinaryPrimitives.ReadInt16LittleEndian(span[8..]);
            var right = BinaryPrimitives.ReadInt16LittleEndian(span[10..]);
            var bottom = BinaryPrimitives.ReadInt16LittleEndian(span[12..]);
            var inch = BinaryPrimitives.ReadUInt16LittleEndian(span[14..]);
            if (inch == 0)
            {
                inch = 96;
            }

            var logW = right - left;
            var logH = bottom - top;
            himetricW = (long)logW * 2540 / inch; // .01 mm
            himetricH = (long)logH * 2540 / inch;
            pxW = targetSize?.cx ?? (long)logW * dpi / inch;
            pxH = targetSize?.cy ?? (long)logH * dpi / inch;

            wmfPtr = bits + 22; // skip the 22-byte Aldus header
            wmfSize = bitsSize - 22;
        }
        else
        {
            if (targetSize is null)
                return null; // standard WMF carries no bounds

            pxW = targetSize.Value.cx;
            pxH = targetSize.Value.cy;
            himetricW = pxW * 2540 / dpi;
            himetricH = pxH * 2540 / dpi;
            wmfPtr = bits;
            wmfSize = bitsSize;
        }

        if (!TryGetMetafileBufferSize(pxW, pxH, out _, out _) ||
            himetricW <= 0 || himetricH <= 0 || himetricW > int.MaxValue || himetricH > int.MaxValue)
            return null;

        var mfp = new METAFILEPICT { mm = (int)HDC_MAP_MODE.MM_ANISOTROPIC, xExt = (int)himetricW, yExt = (int)himetricH };
        var refDc = Functions.GetDC(0);
        nint hemf;
        try
        {
            hemf = Functions.SetWinMetaFileBits(wmfSize, wmfPtr, refDc, (nint)(&mfp));
        }
        finally
        {
            _ = Functions.ReleaseDC(0, refDc);
        }
        if (hemf == 0)
            return null;

        try
        {
            return Play(hemf, (int)pxW, (int)pxH);
        }
        finally
        {
            Functions.DeleteEnhMetaFile(hemf);
        }
    }

    private static void ValidateDibHeader(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < 40)
            throw new ArgumentException("The DIB header is truncated.", nameof(buffer));

        var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(buffer);
        if (headerSize < 40 || headerSize > (uint)buffer.Length)
            throw new ArgumentException("The DIB header size is invalid.", nameof(buffer));

        var bitsPerPixel = BinaryPrimitives.ReadUInt16LittleEndian(buffer[14..]);
        var compression = BinaryPrimitives.ReadUInt32LittleEndian(buffer[16..]);
        var colors = BinaryPrimitives.ReadUInt32LittleEndian(buffer[32..]);
        if (colors == 0 && bitsPerPixel <= 8)
            colors = 1u << bitsPerPixel;

        ulong required = headerSize + (ulong)colors * 4;
        if (headerSize == 40)
            required += compression == 3 ? 12UL : compression == 6 ? 16UL : 0UL;

        if (required > (ulong)buffer.Length)
            throw new ArgumentException("The DIB masks or palette are truncated.", nameof(buffer));
    }

    // BITMAPINFO pointer with DIB_RGB_COLORS, up to V5
    public static WicBitmapSource? FromDIB(Stream? header, WICBitmapAlphaChannelOption options = WICBitmapAlphaChannelOption.WICBitmapUseAlpha)
        => FromDIB(header, HPALETTE.Null, options);

    public static unsafe WicBitmapSource? FromDIB(byte[] buffer, WICBitmapAlphaChannelOption options = WICBitmapAlphaChannelOption.WICBitmapUseAlpha)
    {
        if (buffer == null || buffer.Length == 0)
            return null;

        fixed (byte* ptr = buffer)
        {
            return FromDIB((nint)ptr, options);
        }
    }

    public static unsafe WicBitmapSource? FromDIB(ReadOnlySpan<byte> buffer, WICBitmapAlphaChannelOption options = WICBitmapAlphaChannelOption.WICBitmapUseAlpha)
    {
        if (buffer.IsEmpty)
            return null;

        ValidateDibHeader(buffer);

        fixed (byte* ptr = buffer)
        {
            return FromDIB((nint)ptr, options);
        }
    }

    public static unsafe WicBitmapSource? FromDIB(byte[] buffer, HPALETTE paletteHandle, WICBitmapAlphaChannelOption options = WICBitmapAlphaChannelOption.WICBitmapUseAlpha)
    {
        if (buffer == null || buffer.Length == 0)
            return null;

        fixed (byte* ptr = buffer)
        {
            return FromDIB((nint)ptr, paletteHandle, options);
        }
    }

    public static unsafe WicBitmapSource? FromDIB(ReadOnlySpan<byte> buffer, HPALETTE paletteHandle, WICBitmapAlphaChannelOption options = WICBitmapAlphaChannelOption.WICBitmapUseAlpha)
    {
        if (buffer.IsEmpty)
            return null;

        ValidateDibHeader(buffer);

        fixed (byte* ptr = buffer)
        {
            return FromDIB((nint)ptr, paletteHandle, options);
        }
    }

    public static WicBitmapSource? FromDIB(Stream? header, HPALETTE paletteHandle, WICBitmapAlphaChannelOption options = WICBitmapAlphaChannelOption.WICBitmapUseAlpha)
    {
        if (header == null)
            return null;

        using var mem = IntPtrBuffer.FromStream(header);
        return FromDIB(mem.DangerousGetHandle(), paletteHandle, options);
    }

    // BITMAPINFO pointer with DIB_RGB_COLORS, up to V5
    public static WicBitmapSource? FromDIB(nint header, WICBitmapAlphaChannelOption options = WICBitmapAlphaChannelOption.WICBitmapUseAlpha)
        => FromDIB(header, HPALETTE.Null, options);

    public static unsafe WicBitmapSource? FromDIB(nint header, HPALETTE paletteHandle, WICBitmapAlphaChannelOption options = WICBitmapAlphaChannelOption.WICBitmapUseAlpha)
    {
        if (header == 0)
            return null;

        var hdc = Functions.CreateCompatibleDC(0);
        try
        {
            var pInfo = (BITMAPINFO*)header;
            var hbmp = Functions.CreateDIBSection(hdc, *pInfo, DIB_USAGE.DIB_RGB_COLORS, out _, 0, 0);
            if (hbmp == 0)
                return null;

            try
            {
                return FromHBITMAP(new(hbmp), paletteHandle, options);
            }
            finally
            {
                Functions.DeleteObject(new(hbmp));
            }
        }
        finally
        {
            Functions.DeleteDC(hdc);
        }
    }

    public static unsafe WicBitmapSource? FromPackedDib(byte[] buffer, WICBitmapAlphaChannelOption options = WICBitmapAlphaChannelOption.WICBitmapIgnoreAlpha)
    {
        if (buffer == null || buffer.Length == 0)
            return null;

        fixed (byte* ptr = buffer)
        {
            return FromPackedDib((nint)ptr, (uint)buffer.Length, options);
        }
    }

    public static unsafe WicBitmapSource? FromPackedDib(ReadOnlySpan<byte> buffer, WICBitmapAlphaChannelOption options = WICBitmapAlphaChannelOption.WICBitmapIgnoreAlpha)
    {
        if (buffer.IsEmpty)
            return null;

        fixed (byte* ptr = buffer)
        {
            return FromPackedDib((nint)ptr, (uint)buffer.Length, options);
        }
    }

    public static WicBitmapSource? FromPackedDib(Stream? header, WICBitmapAlphaChannelOption options = WICBitmapAlphaChannelOption.WICBitmapIgnoreAlpha)
    {
        if (header == null)
            return null;

        using var mem = IntPtrBuffer.FromStream(header);
        return FromPackedDib(mem.DangerousGetHandle(), (uint)mem.ByteLength, options);
    }

    public static unsafe WicBitmapSource? FromPackedDib(nint dib, uint dibSize, WICBitmapAlphaChannelOption options = WICBitmapAlphaChannelOption.WICBitmapIgnoreAlpha)
    {
        if (dib == 0 || dibSize < 40)
            return null;

        var pInfo = (BITMAPINFO*)dib;
        ref var bih = ref pInfo->bmiHeader;

        var headerSize = bih.biSize;
        var bpp = bih.biBitCount;
        var width = bih.biWidth;
        var height = bih.biHeight;
        var compression = bih.biCompression;
        if (headerSize < 40 || headerSize > dibSize || width <= 0 || height == 0 || bih.biPlanes != 1)
            return null;

        if (bpp is not (1 or 4 or 8 or 16 or 24 or 32))
            return null;

        if (compression is not (0 or 3 or 6) || (compression != 0 && bpp is not (16 or 32)))
            return null;

        ulong maskBytes = headerSize == 40 ? (compression == 3 ? 12UL : compression == 6 ? 16UL : 0UL) : 0;
        if ((compression == 3 && headerSize != 40 && headerSize < 52) || (compression == 6 && headerSize != 40 && headerSize < 56))
            return null;

        var paletteEntries = bih.biClrUsed != 0 ? bih.biClrUsed : (bpp <= 8 ? 1u << bpp : 0);
        if (bpp <= 8 && paletteEntries > (1u << bpp))
            return null;

        var pixelOffset = headerSize + maskBytes + (ulong)paletteEntries * 4;
        var stride = ((ulong)(uint)width * bpp + 31) / 32 * 4;
        var imageSize = stride * (ulong)Math.Abs((long)height);
        if (pixelOffset > dibSize || imageSize > dibSize - pixelOffset)
            return null;

        if (bih.biSizeImage != 0 && (bih.biSizeImage < imageSize || bih.biSizeImage > dibSize - pixelOffset))
            return null;

        var hdc = Functions.CreateCompatibleDC(0);
        try
        {
            var hbmp = Functions.CreateDIBSection(hdc, *pInfo, DIB_USAGE.DIB_RGB_COLORS, out var ppvBits, 0, 0);
            if (hbmp == 0)
                return null;

            try
            {
                Buffer.MemoryCopy((byte*)dib + pixelOffset, (void*)ppvBits, imageSize, imageSize);
                Functions.GdiFlush();
                return FromHBITMAP(new(hbmp), default, options);
            }
            finally
            {
                Functions.DeleteObject(new(hbmp));
            }
        }
        finally
        {
            Functions.DeleteDC(hdc);
        }
    }

    public static WicBitmapSource FromHICON(HICON iconHandle) => new(WicImagingFactory.CreateBitmapFromHICON(iconHandle));
    public static WicBitmapSource FromMemory(uint width, uint height, Guid pixelFormat, uint stride, byte[] buffer) => new(WicImagingFactory.CreateBitmapFromMemory(width, height, pixelFormat, stride, buffer));
    public static WicBitmapSource FromMemory(uint width, uint height, Guid pixelFormat, uint stride, ReadOnlySpan<byte> buffer) => new(WicImagingFactory.CreateBitmapFromMemory(width, height, pixelFormat, stride, buffer));
    public static WicBitmapSource FromMemory(uint width, uint height, Guid pixelFormat, uint stride, uint bufferSize, nint buffer) => new(WicImagingFactory.CreateBitmapFromMemory(width, height, pixelFormat, stride, bufferSize, buffer));
    public static WicBitmapSource FromMemory(uint width, uint height, Guid pixelFormat, uint stride, IntPtrBuffer buffer) => new(WicImagingFactory.CreateBitmapFromMemory(width, height, pixelFormat, stride, (uint)buffer.ByteLength, buffer.DangerousGetHandle()));
    public static WicBitmapSource FromHBITMAP(HBITMAP bitmapHandle, WICBitmapAlphaChannelOption options = WICBitmapAlphaChannelOption.WICBitmapUseAlpha) => new(WicImagingFactory.CreateBitmapFromHBITMAP(bitmapHandle, options));
    public static WicBitmapSource FromHBITMAP(HBITMAP bitmapHandle, HPALETTE paletteHandle, WICBitmapAlphaChannelOption options = WICBitmapAlphaChannelOption.WICBitmapUseAlpha) => new(WicImagingFactory.CreateBitmapFromHBITMAP(bitmapHandle, paletteHandle, options));
    public static WicBitmapSource FromSource(WicBitmapSource source, WICBitmapCreateCacheOption option = WICBitmapCreateCacheOption.WICBitmapNoCache) => new(WicImagingFactory.CreateBitmapFromSource(source?.ComObject!, option));
    public static WicBitmapSource FromSourceRect(WicBitmapSource source, uint x, uint y, uint width, uint height) => new(WicImagingFactory.CreateBitmapFromSourceRect(source?.ComObject!, x, y, width, height));

    public void Scale(int boxSize, WICBitmapInterpolationMode mode = WICBitmapInterpolationMode.WICBitmapInterpolationModeNearestNeighbor, WicBitmapScaleOptions options = WicBitmapScaleOptions.Default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(boxSize);
        if (Width > Height)
        {
            Scale(boxSize, null, mode, options);
            return;
        }
        Scale(null, boxSize, mode, options);
    }

    public void Scale(int? width, int? height, WICBitmapInterpolationMode mode = WICBitmapInterpolationMode.WICBitmapInterpolationModeNearestNeighbor, WicBitmapScaleOptions options = WicBitmapScaleOptions.Default)
    {
        if (width.HasValue && width.Value < 0)
            throw new ArgumentException(null, nameof(width));

        if (height.HasValue && height.Value < 0)
            throw new ArgumentException(null, nameof(height));

        if (options.HasFlag(WicBitmapScaleOptions.UseWidthAndHeight))
        {
            if (!width.HasValue || !height.HasValue)
                throw new ArgumentException(null, nameof(height));

            var scaler = WicImagingFactory.CreateBitmapScaler();
            try
            {
                scaler.Object.Initialize(NativeObject, (uint)width.Value, (uint)height.Value, mode).ThrowOnError();
            }
            catch
            {
                scaler.Dispose();
                throw;
            }
            ExchangeDisposable(scaler);
            return;
        }

        var size = Size;
        var factor = size.GetScaleFactor(width, height, options);
        if (factor.width == 1 && factor.height == 1)
            return;

        var neww = (uint)(size.width * factor.width);
        var newh = (uint)(size.height * factor.height);
        var clip = WicImagingFactory.CreateBitmapScaler();
        try
        {
            clip.Object.Initialize(NativeObject, neww, newh, mode).ThrowOnError();
        }
        catch
        {
            clip.Dispose();
            throw;
        }
        ExchangeDisposable(clip);
    }

    public static WicBitmapSource Load(string filePath, uint frameIndex = 0, WICDecodeOptions options = WICDecodeOptions.WICDecodeMetadataCacheOnDemand)
    {
        using var decoder = WicBitmapDecoder.Load(filePath, options: options);
        var frame = decoder.GetFrame(frameIndex);
        frame.DecoderFrameCount = decoder.FrameCount;
        return frame;
    }

    public static WicBitmapSource Load(nuint fileHandle, uint frameIndex = 0, WICDecodeOptions options = WICDecodeOptions.WICDecodeMetadataCacheOnDemand)
    {
        using var decoder = WicBitmapDecoder.Load(fileHandle, options: options);
        var frame = decoder.GetFrame(frameIndex);
        frame.DecoderFrameCount = decoder.FrameCount;
        return frame;
    }

    public static WicBitmapSource Load(Stream stream, uint frameIndex = 0, WICDecodeOptions options = WICDecodeOptions.WICDecodeMetadataCacheOnDemand)
    {
        using var decoder = WicBitmapDecoder.Load(stream, options: options);
        var frame = decoder.GetFrame(frameIndex);
        frame.DecoderFrameCount = decoder.FrameCount;
        return frame;
    }

    [SupportedOSPlatform("windows6.1")]
    public IComObject<ID2D1RenderTarget> CreateRenderTarget(D2D1_RENDER_TARGET_PROPERTIES? renderTargetProperties = null) => CreateRenderTarget<ID2D1RenderTarget>(renderTargetProperties);

    [SupportedOSPlatform("windows8.0")]
    public IComObject<ID2D1DeviceContext> CreateDeviceContext(D2D1_RENDER_TARGET_PROPERTIES? renderTargetProperties = null) => CreateRenderTarget<ID2D1DeviceContext>(renderTargetProperties);

    [SupportedOSPlatform("windows6.1")]
    public IComObject<T> CreateRenderTarget<T>(D2D1_RENDER_TARGET_PROPERTIES? renderTargetProperties = null) where T : ID2D1RenderTarget
    {
        var bitmap = AsBitmap() ?? throw new InvalidOperationException();
        Functions.D2D1CreateFactory(D2D1_FACTORY_TYPE.D2D1_FACTORY_TYPE_SINGLE_THREADED, typeof(ID2D1Factory).GUID, 0, out var unk).ThrowOnError();
        using var fac = DirectN.Extensions.Com.ComObject.FromPointer<ID2D1Factory>(unk)!;
        var props = renderTargetProperties ?? new D2D1_RENDER_TARGET_PROPERTIES();
        fac.Object.CreateWicBitmapRenderTarget(bitmap.Object, props, out var rt).ThrowOnError();
        return new ComObject<T>(rt);
    }

    public void WithLock(WICBitmapLockFlags flags, Action<WicBitmapLock> action, WICRect? rect = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        using var lck = CheckBitmap().Lock(flags, rect);
        using var blck = new WicBitmapLock(lck);
        action(blck);
    }

    public T WithLock<T>(WICBitmapLockFlags flags, Func<WicBitmapLock, T> func, WICRect? rect = null)
    {
        ArgumentNullException.ThrowIfNull(func);
        using var lck = CheckBitmap().Lock(flags, rect);
        using var blck = new WicBitmapLock(lck);
        return func(blck);
    }

    public IComObject<IWICBitmap>? AsBitmap() => ComObject.As<IWICBitmap>();
    public WicBitmapSource Clone(WICBitmapCreateCacheOption options = WICBitmapCreateCacheOption.WICBitmapNoCache)
    {
        var bmp = WicImagingFactory.CreateBitmapFromSource(ComObject, options);
        return new WicBitmapSource(bmp);
    }

    private IWICBitmap CheckBitmap()
    {
        if (NativeObject is not IWICBitmap bmp)
            throw new WicNetException("WIC0002: Lock is only supported on in-memory bitmaps. You must Clone this bitmap first.");

        return bmp;
    }

    // https://stackoverflow.com/a/30669562/403671
    public static bool IsSupportedRenderTargetFormat(Guid format) =>
        format == WicPixelFormat.GUID_WICPixelFormat8bppAlpha ||
        format == WicPixelFormat.GUID_WICPixelFormat32bppBGR ||
        format == WicPixelFormat.GUID_WICPixelFormat32bppRGB ||
        format == WicPixelFormat.GUID_WICPixelFormat32bppPBGRA ||
        format == WicPixelFormat.GUID_WICPixelFormat32bppPRGBA ||
        format == WicPixelFormat.GUID_WICPixelFormat64bppRGB ||
        format == WicPixelFormat.GUID_WICPixelFormat64bppPRGBA ||
        format == WicPixelFormat.GUID_WICPixelFormat64bppPRGBAHalf ||
        format == WicPixelFormat.GUID_WICPixelFormat64bppRGBHalf ||
        format == WicPixelFormat.GUID_WICPixelFormat128bppPRGBAFloat ||
        format == WicPixelFormat.GUID_WICPixelFormat128bppRGBFloat;

    public void SaveAtomic(string filePath,
        Guid? encoderContainerFormat = null,
        Guid? pixelFormat = null,
        WICBitmapEncoderCacheOption cacheOptions = WICBitmapEncoderCacheOption.WICBitmapEncoderNoCache,
        IEnumerable<KeyValuePair<string, object>>? encoderOptions = null,
        IEnumerable<WicMetadataKeyValue>? metadata = null,
        WicPalette? encoderPalette = null,
        WicPalette? framePalette = null,
        WICRect? sourceRectangle = null,
        IEnumerable<WicColorContext>? colorContexts = null)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        var destination = Path.GetFullPath(filePath);
        var format = encoderContainerFormat ?? (WicEncoder.FromFileExtension(Path.GetExtension(destination)) ?? throw new WicNetException("WIC0006: Cannot determine encoder from file path.")).ContainerFormat;
        var temporary = Path.Combine(Path.GetDirectoryName(destination)!, ".wicnet-" + Guid.NewGuid().ToString("N") + ".tmp");
        var created = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                Save(stream, format, pixelFormat, cacheOptions, encoderOptions, metadata, encoderPalette, framePalette, sourceRectangle, colorContexts);
                stream.Flush(true);
            }

            if (File.Exists(destination))
            {
                File.Replace(temporary, destination, null);
            }
            else
            {
                File.Move(temporary, destination);
            }
        }
        finally
        {
            if (created)
            {
                File.Delete(temporary);
            }
        }
    }

    public void Save(string filePath,
        Guid? encoderContainerFormat = null,
        Guid? pixelFormat = null,
        WICBitmapEncoderCacheOption cacheOptions = WICBitmapEncoderCacheOption.WICBitmapEncoderNoCache,
        IEnumerable<KeyValuePair<string, object>>? encoderOptions = null,
        IEnumerable<WicMetadataKeyValue>? metadata = null,
        WicPalette? encoderPalette = null,
        WicPalette? framePalette = null,
        WICRect? sourceRectangle = null,
        IEnumerable<WicColorContext>? colorContexts = null)
    {
        ArgumentNullException.ThrowIfNull(filePath);
        Guid format;
        if (!encoderContainerFormat.HasValue)
        {
            var encoder = WicEncoder.FromFileExtension(Path.GetExtension(filePath)) ?? throw new WicNetException("WIC0003: Cannot determine encoder from file path.");
            format = encoder.ContainerFormat;
        }
        else
        {
            format = encoderContainerFormat.Value;
        }

        using var file = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        Save(file, format, pixelFormat, cacheOptions, encoderOptions, metadata, encoderPalette, framePalette, sourceRectangle, colorContexts);
    }

    public void Save(
        Stream stream,
        Guid encoderContainerFormat,
        Guid? pixelFormat = null,
        WICBitmapEncoderCacheOption cacheOptions = WICBitmapEncoderCacheOption.WICBitmapEncoderNoCache,
        IEnumerable<KeyValuePair<string, object>>? encoderOptions = null,
        IEnumerable<WicMetadataKeyValue>? metadata = null,
        WicPalette? encoderPalette = null,
        WicPalette? framePalette = null,
        WICRect? sourceRectangle = null,
        IEnumerable<WicColorContext>? colorContexts = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var encoder = WicImagingFactory.CreateEncoder(encoderContainerFormat);
        var mis = new ManagedIStream(stream);
        encoder.Initialize(mis, cacheOptions);

        if (encoderPalette != null)
        {
            // gifs...
            encoder.SetPalette(encoderPalette.ComObject);
        }

        using var frame = encoder.CreateNewFrame();
        if (encoderOptions != null)
        {
            frame.Bag.Object.Write(encoderOptions);
        }

        frame.Initialize();

        var metadataItems = metadata?.ToArray();
        if (metadataItems is { Length: > 0 })
        {
            using var writer = frame.GetMetadataQueryWriter();
            writer.EncodeMetadata(metadataItems);
        }

        if (pixelFormat.HasValue)
        {
            frame.SetPixelFormat(pixelFormat.Value);
        }

        if (framePalette != null)
        {
            frame.Encode.SetPalette(framePalette.ComObject);
        }

        var contextItems = colorContexts?.Select(c => c.ComObject).ToArray();
        if (contextItems is { Length: > 0 })
        {
            frame.SetColorContexts(contextItems);
        }

        // "WIC error 0x88982F0C. The component is not initialized" here can mean the palette is not set
        // "WIC error 0x88982F45. The bitmap palette is unavailable" here means for example we're saving a file that doesn't support palette (even if we called SetPalette before, it may be useless)
        frame.WriteSource(ComObject, sourceRectangle);
        frame.Commit();
        encoder.Commit();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _palette?.Dispose();
        }
        base.Dispose(disposing);
    }

    int IComparable.CompareTo(object? obj) => CompareTo(obj as WicBitmapSource);
    public int CompareTo(WicBitmapSource? other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (ReferenceEquals(this, other))
            return 0;

        if (Width != Height)
        {
            if (other.Width == other.Height)
                return -1;
        }
        else
        {
            if (other.Width != other.Height)
                return 1;
        }

        var size = (ulong)Width * Height;
        var otherSize = (ulong)other.Width * other.Height;
        if (size != otherSize)
            return size.CompareTo(otherSize);

        var format = WicPixelFormat;
        var otherFormat = other.WicPixelFormat;
        if (format == null)
            return otherFormat == null ? 0 : 1;

        if (otherFormat == null)
            return -1;

        return format.CompareTo(otherFormat);
    }
}
