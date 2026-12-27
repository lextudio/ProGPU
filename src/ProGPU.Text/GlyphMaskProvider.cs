using System;

namespace ProGPU.Text;

/// <summary>
/// One glyph mask request. The atlas has already chosen the raster box from the
/// font's own outline bounds, so layout, advances, glyph ids and placement stay
/// with ProGPU; a provider only fills coverage inside that box.
/// </summary>
/// <param name="Font">Font face that owns <paramref name="GlyphIndex"/>.</param>
/// <param name="GlyphIndex">Glyph id from ProGPU shaping, never re-mapped.</param>
/// <param name="PixelSize">Em size in physical pixels (DPI already applied).</param>
/// <param name="SubpixelX">Horizontal pen phase in pixels, in [0, 1).</param>
/// <param name="OriginX">Left edge of the box relative to the pen, in pixels.</param>
/// <param name="OriginY">Top edge of the box relative to the baseline, y down.</param>
/// <param name="Width">Box width in pixels.</param>
/// <param name="Height">Box height in pixels.</param>
/// <param name="LightInk">
/// True when the text is light on a dark background. Native rasterizers weight
/// light and dark ink differently, so the two get separate masks.
/// </param>
public readonly record struct GlyphMaskRequest(
    TtfFont Font,
    ushort GlyphIndex,
    float PixelSize,
    float SubpixelX,
    int OriginX,
    int OriginY,
    uint Width,
    uint Height,
    bool LightInk = false);

/// <summary>Coverage of a ClearType glyph; the box is relative to the pen and the baseline, in pixels, y down.</summary>
public readonly record struct ClearTypeGlyphMask(int OriginX, int OriginY, uint Width, uint Height, byte[] Rgba);

/// <summary>How the text shader turns provider coverage into alpha.</summary>
public enum GlyphMaskEncoding : byte
{
    /// <summary>The bytes are alpha already; the shader applies nothing.</summary>
    Final,

    /// <summary>
    /// DirectWrite's grayscale coverage; the shader applies DirectWrite's contrast and gamma for the text color.
    /// One mask serves every color, so no separate mask is made for light ink.
    /// </summary>
    DirectWriteGrayscale
}

/// <summary>
/// Supplies glyph coverage from another rasterizer (for example the operating
/// system's). ProGPU keeps the atlas, cache, upload, tinting and compositing; its
/// own rasterizer remains the default and the fallback for any request a
/// provider declines.
/// </summary>
public interface IGlyphMaskProvider
{
    /// <summary>
    /// Returns false to leave the request on ProGPU's rasterizer. Called before
    /// any work is done, so it must be cheap.
    /// </summary>
    bool CanRasterize(TtfFont font, ushort glyphIndex, float pixelSize);

    /// <summary>
    /// Writes top-down, row-major A8 coverage of exactly
    /// <c>Width * Height</c> bytes. Coverage must already be in the encoding
    /// the text shader expects. Returns false to fall back to ProGPU.
    /// </summary>
    bool TryRasterize(in GlyphMaskRequest request, Span<byte> coverage);

    /// <summary>What the bytes of <see cref="TryRasterize"/> mean to the text shader.</summary>
    GlyphMaskEncoding Encoding => GlyphMaskEncoding.Final;

    /// <summary>True when <see cref="TryRasterizeClearType"/> can answer. The compositor then takes ClearType text from
    /// here, on opaque targets only; elsewhere such text is grayscale.</summary>
    bool SupportsClearType => false;

    /// <summary>True when text without a mode of its own is ClearType.</summary>
    bool ClearTypeByDefault => false;

    /// <summary>
    /// Makes a glyph with separate coverage for red, green and blue in a box of the provider's choice, as RGBA bytes
    /// with alpha 255. Returns false for grayscale instead.
    /// </summary>
    bool TryRasterizeClearType(
        TtfFont font, ushort glyphIndex, float pixelSize, float subpixelX, out ClearTypeGlyphMask mask)
    {
        mask = default;
        return false;
    }
}
