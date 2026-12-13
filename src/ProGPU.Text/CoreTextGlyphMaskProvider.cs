using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace ProGPU.Text;

/// <summary>
/// macOS glyph coverage from CoreText with font smoothing, written against
/// Apple's public CoreText and CoreGraphics APIs. Only glyph pixels come from
/// CoreText: glyph ids, advances and placement are ProGPU's.
/// </summary>
/// <remarks>
/// CoreGraphics does not apply font smoothing in an alpha-only context, so each
/// glyph is drawn into an opaque RGB context: black on white for dark ink
/// (coverage <c>255 - mean(R, G, B)</c>) and white on black for light ink
/// (coverage <c>mean(R, G, B)</c>), because CoreText draws light ink heavier. The result is final coverage
/// (<see cref="GlyphInfo.HasFinalCoverage"/>). The host decides when this provider is used;
/// <see cref="CanRasterize"/> only rejects requests it cannot represent.
/// </remarks>
public sealed class CoreTextGlyphMaskProvider : IGlyphMaskProvider, IDisposable
{
    private readonly Dictionary<TtfFont, nint> _descriptors = new();
    private readonly Dictionary<(TtfFont Font, float Size), nint> _ctFonts = new();
    private readonly object _gate = new();
    private nint _colorSpace;
    private byte[] _pixels = Array.Empty<byte>();
    private bool _disposed;

    /// <summary>Smallest em size, in physical pixels, sent to CoreText.</summary>
    public float MinPixelSize { get; init; } = 6f;

    /// <summary>Largest em size, in physical pixels, sent to CoreText.</summary>
    public float MaxPixelSize { get; init; } = 48f;

    /// <summary>Enables CoreText font smoothing (stem darkening).</summary>
    public bool FontSmoothing { get; init; } = true;

    public static bool IsSupported => OperatingSystem.IsMacOS();

    public bool CanRasterize(TtfFont font, ushort glyphIndex, float pixelSize) =>
        !_disposed &&
        IsSupported &&
        pixelSize >= MinPixelSize &&
        pixelSize <= MaxPixelSize &&
        !font.IsVariableFont &&
        !font.HasColorLayers(glyphIndex);

    public unsafe bool TryRasterize(in GlyphMaskRequest request, Span<byte> coverage)
    {
        int width = checked((int)request.Width);
        int height = checked((int)request.Height);
        if (coverage.Length < width * height) return false;

        lock (_gate)
        {
            if (_disposed) return false;
            nint ctFont = GetCoreTextFont(request.Font, request.PixelSize);
            if (ctFont == 0) return false;
            if (_colorSpace == 0) _colorSpace = CGColorSpaceCreateDeviceRGB();

            int bytesPerRow = width * 4;
            int byteCount = bytesPerRow * height;
            if (_pixels.Length < byteCount) _pixels = new byte[byteCount];

            fixed (byte* pixels = _pixels)
            {
                nint context = CGBitmapContextCreate(
                    pixels, (nuint)width, (nuint)height, 8, (nuint)bytesPerRow,
                    _colorSpace, BitmapInfoBgrx);
                if (context == 0) return false;
                try
                {
                    double background = request.LightInk ? 0 : 1;
                    CGContextSetRGBFillColor(context, background, background, background, 1);
                    CGContextFillRect(context, new CGRect(0, 0, width, height));
                    CGContextSetRGBFillColor(context, 1 - background, 1 - background, 1 - background, 1);
                    CGContextSetAllowsAntialiasing(context, true);
                    CGContextSetShouldAntialias(context, true);
                    CGContextSetAllowsFontSmoothing(context, FontSmoothing);
                    CGContextSetShouldSmoothFonts(context, FontSmoothing);
                    CGContextSetAllowsFontSubpixelPositioning(context, true);
                    CGContextSetShouldSubpixelPositionFonts(context, true);
                    CGContextSetAllowsFontSubpixelQuantization(context, false);
                    CGContextSetShouldSubpixelQuantizeFonts(context, false);

                    // The box's top-left is (OriginX, OriginY) from the pen with y down;
                    // CoreGraphics puts y = 0 at the bottom row.
                    ushort glyph = request.GlyphIndex;
                    var pen = new CGPoint(
                        request.SubpixelX - request.OriginX,
                        height + request.OriginY);
                    CTFontDrawGlyphs(ctFont, &glyph, &pen, 1, context);
                    CGContextFlush(context);
                }
                finally
                {
                    CFRelease(context);
                }
            }

            for (int y = 0; y < height; y++)
            {
                int row = y * bytesPerRow;
                int dst = y * width;
                for (int x = 0; x < width; x++)
                {
                    int p = row + x * 4;
                    int sum = _pixels[p] + _pixels[p + 1] + _pixels[p + 2];
                    int ink = request.LightInk ? sum : 765 - sum;
                    coverage[dst + x] = (byte)((ink + 1) / 3);
                }
            }
            return true;
        }
    }

    private unsafe nint GetCoreTextFont(TtfFont font, float pixelSize)
    {
        if (_ctFonts.TryGetValue((font, pixelSize), out nint cached)) return cached;
        if (!_descriptors.TryGetValue(font, out nint descriptor))
        {
            // Font-manager descriptors cover single faces and collections alike.
            ReadOnlySpan<byte> data = font.FontData.Span;
            nint cfData;
            fixed (byte* bytes = data)
            {
                cfData = CFDataCreate(0, bytes, data.Length);
            }
            descriptor = 0;
            if (cfData != 0)
            {
                nint descriptors = CTFontManagerCreateFontDescriptorsFromData(cfData);
                CFRelease(cfData);
                if (descriptors != 0)
                {
                    if (font.FaceIndex >= 0 && font.FaceIndex < CFArrayGetCount(descriptors))
                    {
                        descriptor = CFArrayGetValueAtIndex(descriptors, font.FaceIndex);
                        CFRetain(descriptor);
                    }
                    CFRelease(descriptors);
                }
            }
            _descriptors[font] = descriptor;
        }

        nint ctFont = descriptor == 0
            ? 0
            : CTFontCreateWithFontDescriptor(descriptor, pixelSize, 0);
        _ctFonts[(font, pixelSize)] = ctFont;
        return ctFont;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (nint value in _ctFonts.Values) if (value != 0) CFRelease(value);
            foreach (nint value in _descriptors.Values) if (value != 0) CFRelease(value);
            _ctFonts.Clear();
            _descriptors.Clear();
            if (_colorSpace != 0) CFRelease(_colorSpace);
            _colorSpace = 0;
        }
    }

    // kCGImageAlphaNoneSkipFirst | kCGBitmapByteOrder32Little: B, G, R, X in memory.
    private const uint BitmapInfoBgrx = 6u | (2u << 12);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct CGPoint(double x, double y)
    {
        public readonly double X = x;
        public readonly double Y = y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct CGRect(double x, double y, double width, double height)
    {
        public readonly double X = x;
        public readonly double Y = y;
        public readonly double Width = width;
        public readonly double Height = height;
    }

    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string CoreText = "/System/Library/Frameworks/CoreText.framework/CoreText";

    [DllImport(CoreFoundation)] private static extern void CFRelease(nint value);
    [DllImport(CoreFoundation)] private static extern unsafe nint CFDataCreate(nint allocator, byte* bytes, nint length);
    [DllImport(CoreFoundation)] private static extern nint CFRetain(nint value);
    [DllImport(CoreFoundation)] private static extern nint CFArrayGetCount(nint array);
    [DllImport(CoreFoundation)] private static extern nint CFArrayGetValueAtIndex(nint array, nint index);
    [DllImport(CoreGraphics)] private static extern nint CGColorSpaceCreateDeviceRGB();
    [DllImport(CoreGraphics)] private static extern unsafe nint CGBitmapContextCreate(
        byte* data, nuint width, nuint height, nuint bitsPerComponent, nuint bytesPerRow, nint space, uint bitmapInfo);
    [DllImport(CoreGraphics)] private static extern void CGContextSetRGBFillColor(nint c, double r, double g, double b, double a);
    [DllImport(CoreGraphics)] private static extern void CGContextFillRect(nint c, CGRect rect);
    [DllImport(CoreGraphics)] private static extern void CGContextFlush(nint c);
    [DllImport(CoreGraphics)] private static extern void CGContextSetAllowsAntialiasing(nint c, [MarshalAs(UnmanagedType.U1)] bool value);
    [DllImport(CoreGraphics)] private static extern void CGContextSetShouldAntialias(nint c, [MarshalAs(UnmanagedType.U1)] bool value);
    [DllImport(CoreGraphics)] private static extern void CGContextSetAllowsFontSmoothing(nint c, [MarshalAs(UnmanagedType.U1)] bool value);
    [DllImport(CoreGraphics)] private static extern void CGContextSetShouldSmoothFonts(nint c, [MarshalAs(UnmanagedType.U1)] bool value);
    [DllImport(CoreGraphics)] private static extern void CGContextSetAllowsFontSubpixelPositioning(nint c, [MarshalAs(UnmanagedType.U1)] bool value);
    [DllImport(CoreGraphics)] private static extern void CGContextSetShouldSubpixelPositionFonts(nint c, [MarshalAs(UnmanagedType.U1)] bool value);
    [DllImport(CoreGraphics)] private static extern void CGContextSetAllowsFontSubpixelQuantization(nint c, [MarshalAs(UnmanagedType.U1)] bool value);
    [DllImport(CoreGraphics)] private static extern void CGContextSetShouldSubpixelQuantizeFonts(nint c, [MarshalAs(UnmanagedType.U1)] bool value);
    [DllImport(CoreText)] private static extern nint CTFontManagerCreateFontDescriptorsFromData(nint data);
    [DllImport(CoreText)] private static extern nint CTFontCreateWithFontDescriptor(nint descriptor, double size, nint matrix);
    [DllImport(CoreText)] private static extern unsafe void CTFontDrawGlyphs(nint font, ushort* glyphs, CGPoint* positions, nint count, nint context);
}
