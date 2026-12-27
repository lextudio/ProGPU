using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace ProGPU.Text;

/// <summary>
/// Windows glyph coverage from DirectWrite, so text has the shapes Direct2D and WinUI draw. Only glyph pixels come
/// from DirectWrite: glyph ids, advances and placement are ProGPU's.
/// </summary>
/// <remarks>
/// The coverage is DirectWrite's own, before its color-dependent correction
/// (<see cref="GlyphMaskEncoding.DirectWriteGrayscale"/>); the text shader applies that with the color of the text.
/// Rendering and grid-fit mode are the ones DirectWrite recommends for the font and size. The host decides when this
/// provider is used; on other systems <see cref="IsSupported"/> is false and it declines every request.
/// </remarks>
public sealed unsafe class DirectWriteGlyphMaskProvider : IGlyphMaskProvider, IDisposable
{
    private readonly record struct RenderingModes(int Rendering, int GridFit);

    private readonly Dictionary<TtfFont, nint> _faces = new();
    private readonly Dictionary<(TtfFont Font, float Size), RenderingModes> _modes = new();
    private readonly object _gate = new();
    private void* _factory;
    private void* _factory6;
    private void* _loader;
    private void* _parameters;
    private bool _initialized;
    private bool _disposed;

    /// <summary>Smallest em size, in physical pixels, sent to DirectWrite.</summary>
    public float MinPixelSize { get; init; } = 6f;

    /// <summary>Largest em size, in physical pixels, sent to DirectWrite.</summary>
    public float MaxPixelSize { get; init; } = 96f;

    /// <summary>In-memory fonts need Windows 10 version 1703 (IDWriteFactory5).</summary>
    public static bool IsSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063);

    public bool SupportsClearType => IsSupported;

    /// <summary>True to draw text without a mode of its own with ClearType, as WPF does.</summary>
    public bool ClearTypeByDefault { get; init; }

    /// <summary>Whether the user has ClearType on in Windows; WPF draws grayscale by default when it is off.</summary>
    public static bool IsClearTypeEnabledInWindows
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            int smoothing = 0, type = 0;
            return SystemParametersInfoW(0x004A, 0, &smoothing, 0) != 0 && smoothing != 0 && // SPI_GETFONTSMOOTHING
                SystemParametersInfoW(0x200A, 0, &type, 0) != 0 && type == 2; // SPI_GETFONTSMOOTHINGTYPE, ClearType
        }
    }

    public GlyphMaskEncoding Encoding => GlyphMaskEncoding.DirectWriteGrayscale;

    public bool CanRasterize(TtfFont font, ushort glyphIndex, float pixelSize) =>
        !_disposed &&
        IsSupported &&
        pixelSize >= MinPixelSize &&
        pixelSize <= MaxPixelSize &&
        !font.HasColorLayers(glyphIndex);

    public bool TryRasterize(in GlyphMaskRequest request, Span<byte> coverage)
    {
        int width = checked((int)request.Width);
        int height = checked((int)request.Height);
        if (coverage.Length < width * height) return false;

        lock (_gate)
        {
            if (_disposed || !Initialize()) return false;
            var face = (void*)GetFace(request.Font);
            if (face == null) return false;
            RenderingModes modes = GetModes(request.Font, face, request.PixelSize);

            ushort glyph = request.GlyphIndex;
            float advance = 0f;
            var run = new GlyphRun { Face = face, EmSize = request.PixelSize, Count = 1, Indices = &glyph, Advances = &advance };
            void* analysis;
            // IDWriteFactory2::CreateGlyphRunAnalysis
            if (((delegate* unmanaged[Stdcall]<void*, GlyphRun*, void*, int, int, int, int, float, float, void**, int>)Slot(_factory, 30))(
                    _factory, &run, null, modes.Rendering, MeasuringNatural, modes.GridFit, AntialiasGrayscale,
                    request.SubpixelX, 0f, &analysis) < 0)
                return false;
            try
            {
                var box = new Box
                {
                    Left = request.OriginX, Top = request.OriginY,
                    Right = request.OriginX + width, Bottom = request.OriginY + height
                };
                fixed (byte* pixels = coverage)
                {
                    // IDWriteGlyphRunAnalysis::CreateAlphaTexture; grayscale uses the one-byte texture type.
                    return ((delegate* unmanaged[Stdcall]<void*, int, Box*, byte*, uint, int>)Slot(analysis, 4))(
                        analysis, TextureOneByte, &box, pixels, (uint)(width * height)) >= 0;
                }
            }
            finally
            {
                Release(analysis);
            }
        }
    }

    public bool TryRasterizeClearType(
        TtfFont font, ushort glyphIndex, float pixelSize, float subpixelX, out ClearTypeGlyphMask mask)
    {
        mask = default;
        lock (_gate)
        {
            if (_disposed || !Initialize()) return false;
            var face = (void*)GetFace(font);
            if (face == null) return false;
            RenderingModes modes = GetModes(font, face, pixelSize);
            ushort glyph = glyphIndex;
            float advance = 0f;
            var run = new GlyphRun { Face = face, EmSize = pixelSize, Count = 1, Indices = &glyph, Advances = &advance };
            void* analysis;
            if (((delegate* unmanaged[Stdcall]<void*, GlyphRun*, void*, int, int, int, int, float, float, void**, int>)Slot(_factory, 30))(
                    _factory, &run, null, modes.Rendering, MeasuringNatural, modes.GridFit, AntialiasClearType,
                    subpixelX, 0f, &analysis) < 0)
                return false;
            try
            {
                Box box;
                // IDWriteGlyphRunAnalysis::GetAlphaTextureBounds
                if (((delegate* unmanaged[Stdcall]<void*, int, Box*, int>)Slot(analysis, 3))(analysis, TextureClearType, &box) < 0 ||
                    box.Right <= box.Left || box.Bottom <= box.Top)
                    return false;
                int width = box.Right - box.Left, height = box.Bottom - box.Top;
                var coverage = new byte[checked(width * height * 3)];
                fixed (byte* pixels = coverage)
                {
                    if (((delegate* unmanaged[Stdcall]<void*, int, Box*, byte*, uint, int>)Slot(analysis, 4))(
                            analysis, TextureClearType, &box, pixels, (uint)coverage.Length) < 0)
                        return false;
                }
                // IDWriteRenderingParams::GetPixelGeometry; 2 is a screen with blue at the left.
                bool blueFirst = ((delegate* unmanaged[Stdcall]<void*, int>)Slot(_parameters, 6))(_parameters) == 2;
                var rgba = new byte[width * height * 4];
                for (int source = 0, target = 0; source < coverage.Length; source += 3, target += 4)
                {
                    rgba[target] = coverage[blueFirst ? source + 2 : source];
                    rgba[target + 1] = coverage[source + 1];
                    rgba[target + 2] = coverage[blueFirst ? source : source + 2];
                    rgba[target + 3] = 255;
                }
                mask = new ClearTypeGlyphMask(box.Left, box.Top, (uint)width, (uint)height, rgba);
                return true;
            }
            finally
            {
                Release(analysis);
            }
        }
    }

    private bool Initialize()
    {
        if (_initialized) return _parameters != null;
        _initialized = true;
        if (!IsSupported) return false;
        Guid iid = Factory5Id;
        void* factory;
        if (DWriteCreateFactory(0, &iid, &factory) < 0) return false;
        _factory = factory;
        _factory6 = Query(factory, Factory6Id);
        void* loader;
        // IDWriteFactory5::CreateInMemoryFontFileLoader, then IDWriteFactory::RegisterFontFileLoader
        if (((delegate* unmanaged[Stdcall]<void*, void**, int>)Slot(factory, 44))(factory, &loader) < 0) return false;
        if (((delegate* unmanaged[Stdcall]<void*, void*, int>)Slot(factory, 13))(factory, loader) < 0)
        {
            Release(loader);
            return false;
        }
        _loader = loader;
        void* parameters;
        // IDWriteFactory::CreateRenderingParams
        if (((delegate* unmanaged[Stdcall]<void*, void**, int>)Slot(factory, 10))(factory, &parameters) < 0) return false;
        _parameters = parameters;
        return true;
    }

    private RenderingModes GetModes(TtfFont font, void* face, float size)
    {
        if (_modes.TryGetValue((font, size), out RenderingModes modes)) return modes;
        int rendering = 0, gridFit = 0;
        void* face2 = Query(face, FontFace2Id);
        if (face2 != null)
        {
            // IDWriteFontFace2::GetRecommendedRenderingMode
            if (((delegate* unmanaged[Stdcall]<void*, float, float, float, void*, int, int, int, void*, int*, int*, int>)Slot(face2, 34))(
                    face2, size, 96f, 96f, null, 0, 0, MeasuringNatural, _parameters, &rendering, &gridFit) < 0)
                rendering = gridFit = 0;
            Release(face2);
        }
        // The analysis takes neither "default" nor "aliased" for grayscale nor "outline".
        if (rendering is < 2 or > 5) rendering = NaturalSymmetric;
        return _modes[(font, size)] = new RenderingModes(rendering, gridFit);
    }

    private nint GetFace(TtfFont font)
    {
        if (_faces.TryGetValue(font, out nint cached)) return cached;
        return _faces[font] = (nint)CreateFace(font);
    }

    private void* CreateFace(TtfFont font)
    {
        ReadOnlySpan<byte> data = font.FontData.Span;
        void* file = null;
        fixed (byte* bytes = data)
        {
            // IDWriteInMemoryFontFileLoader::CreateInMemoryFontFileReference; without an owner DirectWrite copies the data.
            if (((delegate* unmanaged[Stdcall]<void*, void*, void*, uint, void*, void**, int>)Slot(_loader, 4))(
                    _loader, _factory, bytes, (uint)data.Length, null, &file) < 0)
                return null;
        }
        try
        {
            void* face = null;
            if (font.VariationSettings.Count != 0)
                return CreateVariedFace(file, font);
            int supported, fileType, faceType;
            uint count;
            // IDWriteFontFile::Analyze, then IDWriteFactory::CreateFontFace
            if (((delegate* unmanaged[Stdcall]<void*, int*, int*, int*, uint*, int>)Slot(file, 5))(file, &supported, &fileType, &faceType, &count) < 0 ||
                supported == 0 || (uint)font.FaceIndex >= count)
                return null;
            return ((delegate* unmanaged[Stdcall]<void*, int, uint, void**, uint, int, void**, int>)Slot(_factory, 9))(
                _factory, faceType, 1, &file, (uint)font.FaceIndex, 0, &face) < 0 ? null : face;
        }
        finally
        {
            Release(file);
        }
    }

    private void* CreateVariedFace(void* file, TtfFont font)
    {
        if (_factory6 == null) return null;
        var values = new AxisValue[font.VariationSettings.Count];
        for (int index = 0; index < values.Length; index++)
        {
            FontVariationSetting setting = font.VariationSettings[index];
            if (setting.Tag.Length != 4) return null;
            values[index] = new AxisValue
            {
                Tag = (uint)(setting.Tag[0] | setting.Tag[1] << 8 | setting.Tag[2] << 16 | setting.Tag[3] << 24),
                Value = setting.Value
            };
        }
        void* reference;
        void* face;
        fixed (AxisValue* axes = values)
        {
            // IDWriteFactory6::CreateFontFaceReference with axis values
            if (((delegate* unmanaged[Stdcall]<void*, void*, uint, int, AxisValue*, uint, void**, int>)Slot(_factory6, 48))(
                    _factory6, file, (uint)font.FaceIndex, 0, axes, (uint)values.Length, &reference) < 0)
                return null;
        }
        // IDWriteFontFaceReference1::CreateFontFace
        int result = ((delegate* unmanaged[Stdcall]<void*, void**, int>)Slot(reference, 17))(reference, &face);
        Release(reference);
        return result < 0 ? null : face;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (nint face in _faces.Values) Release((void*)face);
            _faces.Clear();
            _modes.Clear();
            if (_loader != null)
                ((delegate* unmanaged[Stdcall]<void*, void*, int>)Slot(_factory, 14))(_factory, _loader); // UnregisterFontFileLoader
            Release(_loader);
            Release(_parameters);
            Release(_factory6);
            Release(_factory);
            _loader = _parameters = _factory6 = _factory = null;
        }
    }

    private const int MeasuringNatural = 0;
    private const int AntialiasClearType = 0;
    private const int AntialiasGrayscale = 1;
    private const int TextureOneByte = 0;
    private const int TextureClearType = 1;
    private const int NaturalSymmetric = 5;

    private static readonly Guid Factory5Id = new("958DB99A-BE2A-4F09-AF7D-65189803D1D3");
    private static readonly Guid Factory6Id = new("F3744D80-21F7-42EB-B35D-995BC72FC223");
    private static readonly Guid FontFace2Id = new("D8B768FF-64BC-4E66-982B-EC8E87F693F7");

    private struct GlyphRun
    {
        public void* Face;
        public float EmSize;
        public uint Count;
        public ushort* Indices;
        public float* Advances;
        public void* Offsets;
        public int IsSideways;
        public uint BidiLevel;
    }

    private struct Box { public int Left, Top, Right, Bottom; }

    private struct AxisValue { public uint Tag; public float Value; }

    private static void* Slot(void* instance, int index) => (*(void***)instance)[index];

    private static void* Query(void* instance, Guid iid)
    {
        void* result;
        return ((delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)Slot(instance, 0))(instance, &iid, &result) < 0 ? null : result;
    }

    private static void Release(void* instance)
    {
        if (instance != null) ((delegate* unmanaged[Stdcall]<void*, uint>)Slot(instance, 2))(instance);
    }

    [DllImport("dwrite.dll", ExactSpelling = true)]
    private static extern int DWriteCreateFactory(int factoryType, Guid* iid, void** factory);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int SystemParametersInfoW(uint action, uint parameter, int* value, uint flags);
}
