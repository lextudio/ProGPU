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
/// <see cref="CanRasterize"/> only rejects requests it cannot represent. A variable-font
/// instance is drawn at its <see cref="TtfFont.VariationSettings"/> (user-space axis
/// coordinates), which CoreText maps through the font's own <c>avar</c> as ProGPU does.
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
            if (descriptor == 0)
                descriptor = FindFaceInFile(font);
            if (descriptor != 0 && font.IsVariableFont)
            {
                nint varied = ApplyVariations(descriptor, GetAxisCoordinates(font));
                CFRelease(descriptor);
                descriptor = varied;
            }
            _descriptors[font] = descriptor;
        }

        nint ctFont = descriptor == 0
            ? 0
            : CTFontCreateWithFontDescriptor(descriptor, pixelSize, 0);
        _ctFonts[(font, pixelSize)] = ctFont;
        return ctFont;
    }

    // CoreText refuses to load some system faces from memory (the reserved UI fonts such as
    // PingFang UI, which LibreWPF uses as a CJK fallback), but loads them from their file. Pick
    // the file's descriptor with the same PostScript name, glyph count and em size.
    private static unsafe nint FindFaceInFile(TtfFont font)
    {
        string? path = font.FilePath;
        string name = font.PostScriptName;
        if (path is null || string.IsNullOrEmpty(name)) return 0;
        byte[] pathBytes = System.Text.Encoding.UTF8.GetBytes(path);
        nint url;
        fixed (byte* bytes = pathBytes)
        {
            url = CFURLCreateFromFileSystemRepresentation(0, bytes, pathBytes.Length, false);
        }
        if (url == 0) return 0;
        nint descriptors = CTFontManagerCreateFontDescriptorsFromURL(url);
        CFRelease(url);
        if (descriptors == 0) return 0;
        nint match = 0;
        nint count = CFArrayGetCount(descriptors);
        for (nint index = 0; index < count && match == 0; index++)
        {
            nint candidate = CFArrayGetValueAtIndex(descriptors, index);
            nint probe = CTFontCreateWithFontDescriptor(candidate, 12, 0);
            if (probe == 0) continue;
            if (CTFontGetGlyphCount(probe) == font.NumGlyphs &&
                CTFontGetUnitsPerEm(probe) == font.UnitsPerEm &&
                PostScriptNameEquals(probe, name))
            {
                match = candidate;
                CFRetain(match);
            }
            CFRelease(probe);
        }
        CFRelease(descriptors);
        return match;
    }

    private static unsafe bool PostScriptNameEquals(nint ctFont, string expected)
    {
        nint name = CTFontCopyPostScriptName(ctFont);
        if (name == 0) return false;
        try
        {
            nint length = CFStringGetLength(name);
            if (length != expected.Length) return false;
            Span<char> chars = length <= 256 ? stackalloc char[(int)length] : new char[length];
            fixed (char* buffer = chars)
            {
                CFStringGetCharacters(name, new CFRange(0, length), buffer);
            }
            return chars.SequenceEqual(expected);
        }
        finally
        {
            CFRelease(name);
        }
    }

    // The default instance has no settings, but CoreText does not necessarily draw a font loaded
    // from data at its fvar defaults (SF Pro comes out at its lightest weight), so every axis is
    // always given explicitly.
    private static IReadOnlyList<FontVariationSetting> GetAxisCoordinates(TtfFont font)
    {
        if (font.VariationSettings.Count != 0) return font.VariationSettings;
        IReadOnlyList<FontVariationAxis> axes = font.VariationAxes;
        var defaults = new FontVariationSetting[axes.Count];
        for (int index = 0; index < axes.Count; index++)
            defaults[index] = new FontVariationSetting(axes[index].Tag, axes[index].Default);
        return defaults;
    }

    private static unsafe nint ApplyVariations(nint descriptor, IReadOnlyList<FontVariationSetting> settings)
    {
        nint current = descriptor;
        CFRetain(current);
        for (int index = 0; index < settings.Count; index++)
        {
            FontVariationSetting setting = settings[index];
            if (setting.Tag.Length != 4) continue;
            int tag = (setting.Tag[0] << 24) | (setting.Tag[1] << 16) | (setting.Tag[2] << 8) | setting.Tag[3];
            nint number = CFNumberCreate(0, KCFNumberSInt32Type, &tag);
            if (number == 0) continue;
            nint next = CTFontDescriptorCreateCopyWithVariation(current, number, setting.Value);
            CFRelease(number);
            if (next == 0) continue;
            CFRelease(current);
            current = next;
        }
        return current;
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
    private const nint KCFNumberSInt32Type = 3;
    [StructLayout(LayoutKind.Sequential)]
    private readonly struct CFRange(nint location, nint length)
    {
        public readonly nint Location = location;
        public readonly nint Length = length;
    }
    [DllImport(CoreFoundation)] private static extern unsafe nint CFURLCreateFromFileSystemRepresentation(
        nint allocator, byte* buffer, nint length, [MarshalAs(UnmanagedType.U1)] bool isDirectory);
    [DllImport(CoreFoundation)] private static extern nint CFStringGetLength(nint value);
    [DllImport(CoreFoundation)] private static extern unsafe void CFStringGetCharacters(nint value, CFRange range, char* buffer);
    [DllImport(CoreText)] private static extern nint CTFontManagerCreateFontDescriptorsFromURL(nint url);
    [DllImport(CoreText)] private static extern nint CTFontCopyPostScriptName(nint font);
    [DllImport(CoreText)] private static extern nint CTFontGetGlyphCount(nint font);
    [DllImport(CoreText)] private static extern uint CTFontGetUnitsPerEm(nint font);
    [DllImport(CoreFoundation)] private static extern unsafe nint CFNumberCreate(nint allocator, nint type, int* value);
    [DllImport(CoreText)] private static extern nint CTFontDescriptorCreateCopyWithVariation(nint original, nint variationIdentifier, double variationValue);
    [DllImport(CoreText)] private static extern nint CTFontManagerCreateFontDescriptorsFromData(nint data);
    [DllImport(CoreText)] private static extern nint CTFontCreateWithFontDescriptor(nint descriptor, double size, nint matrix);
    [DllImport(CoreText)] private static extern unsafe void CTFontDrawGlyphs(nint font, ushort* glyphs, CGPoint* positions, nint count, nint context);
}
