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
}
