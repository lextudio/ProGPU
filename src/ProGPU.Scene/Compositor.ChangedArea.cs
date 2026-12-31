using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using ProGPU.Backend;
using ProGPU.Vector;
using Silk.NET.WebGPU;

namespace ProGPU.Scene;

/// <summary>A rectangle of target pixels.</summary>
public readonly record struct ChangedPixelArea(uint X, uint Y, uint Width, uint Height)
{
    public bool IsEmpty => Width == 0 || Height == 0;
}

// Draws a frame only where it differs from the last one. The target is divided into tiles. Every tile holds a hash of
// the primitives that touch it, in the order they are drawn, so a changed, moved, reordered, added or removed primitive
// changes the hash of exactly the tiles it touches. Whatever the compositor cannot judge counts as changed.
public unsafe partial class Compositor
{
    private const int ChangedAreaTileSize = 32;

    // Changes far apart are drawn each for itself: the text of an editor and the line number in the status bar below it.
    private const int MaximumChangedAreas = 4;

    // What covers a whole block of tiles is added to the block, once. The backgrounds of a large window lie many deep, and
    // tile by tile they alone were more visits than a frame may have.
    private const int ChangedAreaBlockTiles = 4;

    // A frame with more tile visits than this costs more to compare than to draw.
    private const int MaximumChangedAreaTileVisits = 1_000_000;

    // After this many frames in a row that change nearly everything (an animation, a scroll), stop comparing for a while.
    private const int ChangedAreaBusyFrames = 8;
    private const int ChangedAreaRestFrames = 15;

    private ulong[] _changedAreaTiles = [];
    private ulong[] _previousChangedAreaTiles = [];
    private ulong[] _changedAreaBlocks = [];
    private ulong[] _changedAreaBrushHashes = [];
    private ulong[] _changedAreaTextStyleHashes = [];
    private readonly Dictionary<nint, ulong> _changedAreaMaskHashes = new();
    private ulong _changedAreaFrameKey;
    private bool _changedAreaTilesValid;
    private bool _changedAreaTilesPending;
    private int _changedAreaBusyFrameCount;
    private int _changedAreaRestFrameCount;
    private ulong _changedAreaUnknownContent;
    private ChangedPixelArea? _primaryPassArea;
    private readonly List<ChangedPixelArea> _changedAreas = new(MaximumChangedAreas);

    private static readonly string s_targetClearShader = ShaderResource.Load(typeof(Shaders), "TargetClear.wgsl");
    private RenderPipeline* _changedAreaClearPipeline;
    private GpuBuffer? _changedAreaClearColor;
    private BindGroup* _changedAreaClearBindGroup;

    /// <summary>
    /// When true, <see cref="RenderScene(Visual, uint, uint, uint, uint, RenderTargetViewport, float, TextureView*)"/>
    /// may leave the parts of its target alone that did not change since the last frame drawn with this property set.
    /// The caller promises that the target is the same texture, untouched, as in that frame; it calls
    /// <see cref="ForgetChangedArea"/> when it is not. Frames drawn with the property off (a capture into another
    /// texture, for example) do not count. Works with one sample per pixel only.
    /// </summary>
    public bool DrawChangedAreaOnly { get; set; }

    /// <summary>
    /// What the last frame drawn with <see cref="DrawChangedAreaOnly"/> covered, in pixels of the target;
    /// null when it was drawn whole.
    /// </summary>
    public ChangedPixelArea? LastChangedArea { get; private set; }

    /// <summary>The parts of <see cref="LastChangedArea"/> that were drawn, from top to bottom. They do not overlap.</summary>
    public IReadOnlyList<ChangedPixelArea> LastChangedAreas => _changedAreas;

    /// <summary>
    /// True while the compositor draws whole frames without comparing them, because the last ones changed nearly
    /// everything. Such a frame does not count as the last one either: it may go to another target.
    /// </summary>
    public bool IsRestingFromChangedArea => _changedAreaRestFrameCount > 0;

    /// <summary>Makes the next frame a whole one: its target does not hold the last frame.</summary>
    public void ForgetChangedArea() => _changedAreaTilesValid = false;

    /// <summary>Finds the area to draw. Null: draw the whole frame.</summary>
    private ChangedPixelArea? FindChangedArea(bool reusedCompiledScene, bool wavefrontEnabled)
    {
        _changedAreas.Clear();
        bool hadTiles = _changedAreaTilesValid;
        _changedAreaTilesValid = false;

        if (_changedAreaRestFrameCount > 0)
        {
            _changedAreaRestFrameCount--;
            return null;
        }
        if (Options.PrimarySampleCount != 1 || wavefrontEnabled || _hasGpuTransformsInFrame ||
            PreserveTarget || DamageRect.HasValue)
        {
            return null;
        }

        uint width = CurrentCanvasPixelWidthUInt;
        uint height = CurrentCanvasPixelHeightUInt;
        int columns = (int)((width + ChangedAreaTileSize - 1) / ChangedAreaTileSize);
        int rows = (int)((height + ChangedAreaTileSize - 1) / ChangedAreaTileSize);
        int tileCount = columns * rows;

        ulong frameKey = MixHash(MixHash(MixHash(17, width), height), BitConverter.SingleToUInt32Bits(_currentDpiScale));
        frameKey = MixHash(MixHash(frameKey, CurrentCanvasPixelXUInt), CurrentCanvasPixelYUInt);
        frameKey = MixHash(MixHash(frameKey, _atlas.Generation), _pathAtlas.Generation);
        frameKey = HashValue(frameKey, ClearColor);
        bool comparable = hadTiles && frameKey == _changedAreaFrameKey;
        _changedAreaFrameKey = frameKey;

        (_previousChangedAreaTiles, _changedAreaTiles) = (_changedAreaTiles, _previousChangedAreaTiles);
        if (_changedAreaTiles.Length < tileCount)
        {
            _changedAreaTiles = new ulong[tileCount];
        }
        Span<ulong> tiles = _changedAreaTiles.AsSpan(0, tileCount);
        tiles.Clear();
        if (!HashFrameTiles(tiles, columns, rows, width, height, reusedCompiledScene))
        {
            return null;
        }
        _changedAreaTilesValid = true;
        if (!comparable)
        {
            return null;
        }

        ReadOnlySpan<ulong> previous = _previousChangedAreaTiles.AsSpan(0, tileCount);
        // Bands of rows, so they never share a pixel: what is drawn twice would be blended twice.
        Span<(int Left, int Top, int Right, int Bottom)> bands = stackalloc (int, int, int, int)[MaximumChangedAreas];
        int bandCount = 0;
        for (int row = 0; row < rows; row++)
        {
            ReadOnlySpan<ulong> now = tiles.Slice(row * columns, columns);
            ReadOnlySpan<ulong> before = previous.Slice(row * columns, columns);
            int first = now.CommonPrefixLength(before);
            if (first == columns)
            {
                continue;
            }
            int last = columns - 1;
            while (now[last] == before[last])
            {
                last--;
            }
            if (bandCount > 0)
            {
                ref (int Left, int Top, int Right, int Bottom) band = ref bands[bandCount - 1];
                bool touches = band.Bottom == row - 1 && first <= band.Right + 1 && last >= band.Left - 1;
                if (touches || bandCount == MaximumChangedAreas)
                {
                    band = (Math.Min(band.Left, first), band.Top, Math.Max(band.Right, last), row);
                    continue;
                }
            }
            bands[bandCount++] = (first, row, last, row);
        }
        if (bandCount == 0)
        {
            _changedAreaBusyFrameCount = 0;
            return new ChangedPixelArea(CurrentCanvasPixelXUInt, CurrentCanvasPixelYUInt, 0, 0);
        }

        uint left = uint.MaxValue, right = 0;
        ulong pixels = 0;
        foreach ((int bandLeft, int bandTop, int bandRight, int bandBottom) in bands[..bandCount])
        {
            uint x = (uint)(bandLeft * ChangedAreaTileSize);
            uint y = (uint)(bandTop * ChangedAreaTileSize);
            uint areaWidth = Math.Min(width, (uint)((bandRight + 1) * ChangedAreaTileSize)) - x;
            uint areaHeight = Math.Min(height, (uint)((bandBottom + 1) * ChangedAreaTileSize)) - y;
            _changedAreas.Add(new ChangedPixelArea(CurrentCanvasPixelXUInt + x, CurrentCanvasPixelYUInt + y, areaWidth, areaHeight));
            left = Math.Min(left, x);
            right = Math.Max(right, x + areaWidth);
            pixels += (ulong)areaWidth * areaHeight;
        }
        if (pixels * 4 >= (ulong)width * height * 3)
        {
            _changedAreas.Clear();
            // Nearly everything: a cleared target and the recorded bundle are cheaper.
            if (++_changedAreaBusyFrameCount >= ChangedAreaBusyFrames)
            {
                _changedAreaBusyFrameCount = 0;
                _changedAreaRestFrameCount = ChangedAreaRestFrames;
            }
            return null;
        }
        _changedAreaBusyFrameCount = 0;
        uint top = _changedAreas[0].Y;
        return new ChangedPixelArea(
            CurrentCanvasPixelXUInt + left, top, right - left, _changedAreas[^1].Y + _changedAreas[^1].Height - top);
    }

    /// <summary>Adds every primitive of the frame to the tiles it touches. False when the frame cannot be judged.</summary>
    private bool HashFrameTiles(Span<ulong> tiles, int columns, int rows, uint width, uint height, bool reusedCompiledScene)
    {
        HashBrushesAndMasks();
        ReadOnlySpan<VectorVertex> vectorVertices = CollectionsMarshal.AsSpan(_vectorVerticesList);
        ReadOnlySpan<uint> vectorIndices = CollectionsMarshal.AsSpan(_vectorIndicesList);
        ReadOnlySpan<VectorVertex> textureVertices = CollectionsMarshal.AsSpan(_textureVerticesList);
        ReadOnlySpan<uint> textureIndices = CollectionsMarshal.AsSpan(_textureIndicesList);
        ReadOnlySpan<GlyphInstance> glyphs = CollectionsMarshal.AsSpan(_textVerticesList);
        ReadOnlySpan<GpuGradientStop> stops = CollectionsMarshal.AsSpan(_activeGradientStops);
        float scale = _currentDpiScale;
        int visits = 0;
        int blockColumns = (columns + ChangedAreaBlockTiles - 1) / ChangedAreaBlockTiles;
        int blockRows = (rows + ChangedAreaBlockTiles - 1) / ChangedAreaBlockTiles;
        if (_changedAreaBlocks.Length < blockColumns * blockRows)
        {
            _changedAreaBlocks = new ulong[blockColumns * blockRows];
        }
        ulong[] blocks = _changedAreaBlocks;
        blocks.AsSpan(0, blockColumns * blockRows).Clear();

        foreach (ref readonly CompositorDrawCall drawCall in CollectionsMarshal.AsSpan(_drawCalls))
        {
            // Charts, static buffers and extensions draw what the compositor does not see, and some read the picture
            // around them (a backdrop blur).
            if (drawCall.Type is not (DrawCallType.Vector or DrawCallType.Text or DrawCallType.Texture) ||
                drawCall.HasImageEffect || !drawCall.RasterOperation.Equals(default(GpuRasterOperation)))
            {
                return false;
            }

            float clipLeft = 0, clipTop = 0, clipRight = width, clipBottom = height;
            ulong state = MixHash(MixHash(3, (ulong)drawCall.Type), (ulong)drawCall.BlendMode);
            if (drawCall.ClipRect is { } clip)
            {
                state = HashValue(state, new Vector4(clip.X, clip.Y, clip.Width, clip.Height));
                clipLeft = MathF.Max(clipLeft, clip.X * scale);
                clipTop = MathF.Max(clipTop, clip.Y * scale);
                clipRight = MathF.Min(clipRight, (clip.X + clip.Width) * scale);
                clipBottom = MathF.Min(clipBottom, (clip.Y + clip.Height) * scale);
                if (!(clipRight > clipLeft && clipBottom > clipTop))
                {
                    continue;
                }
            }
            state = MixHash(state, HashMask(in drawCall, reusedCompiledScene));

            if (drawCall.Type == DrawCallType.Text)
            {
                foreach (ref readonly GlyphInstance glyph in glyphs.Slice((int)drawCall.IndexStart, (int)drawCall.IndexCount))
                {
                    GlyphInstance copy = glyph;
                    ulong hash = state;
                    if (copy.BrushIndex >= 0 && (int)copy.BrushIndex < _activeTextStyles.Count)
                    {
                        hash = MixHash(hash, _changedAreaTextStyleHashes[(int)copy.BrushIndex]);
                        copy.BrushIndex = 0; // styles are renumbered when another text comes or goes
                    }
                    copy.Padding = 0;
                    hash = HashValue(hash, copy);
                    GetGlyphBounds(in glyph, scale, out Vector2 low, out Vector2 high);
                    AddToTiles(tiles, hash, low * scale, high * scale);
                }
            }
            else
            {
                bool vector = drawCall.Type == DrawCallType.Vector;
                if (!vector)
                {
                    if (!IsTextureBindable(drawCall.Texture))
                    {
                        continue; // the pass does not draw it either
                    }
                    state = MixHash(state, HashTexture(drawCall.Texture!, reusedCompiledScene));
                    state = MixHash(MixHash(state, (ulong)drawCall.TextureSamplingMode), drawCall.TextureMaxAnisotropy);
                    state = MixHash(MixHash(state, (ulong)drawCall.TextureAddressModeU), (ulong)drawCall.TextureAddressModeV);
                    state = MixHash(state, (ulong)drawCall.TextureAlphaMode);
                }
                ReadOnlySpan<VectorVertex> vertices = vector ? vectorVertices : textureVertices;
                ReadOnlySpan<uint> indices = (vector ? vectorIndices : textureIndices)
                    .Slice((int)drawCall.IndexStart, (int)drawCall.IndexCount);
                while (indices.Length >= 3)
                {
                    // Two triangles that share vertices are one quad.
                    int count = indices.Length >= 6 && (indices[3] == indices[0] || indices[3] == indices[2]) ? 6 : 3;
                    ulong hash = state;
                    var low = new Vector2(float.PositiveInfinity);
                    var high = new Vector2(float.NegativeInfinity);
                    foreach (uint index in indices[..count])
                    {
                        VectorVertex vertex = vertices[(int)index];
                        if (vector)
                        {
                            AddVectorBounds(ref vertex, index, scale, ref low, ref high);
                        }
                        else
                        {
                            low = Vector2.Min(low, vertex.Position);
                            high = Vector2.Max(high, vertex.Position);
                        }
                        int brush = (int)MathF.Round(vertex.BrushIndex);
                        if (vector && (uint)brush < (uint)_activeBrushes.Count)
                        {
                            hash = MixHash(hash, _changedAreaBrushHashes[brush]);
                            vertex.BrushIndex = 0; // brushes are renumbered when another one comes or goes
                        }
                        if (vector && HasTriangleTransform(in vertex))
                        {
                            // Names two records of the stops by index; they are renumbered as well.
                            int record = (int)vertex.StrokeThickness - 2;
                            if (record + 2 <= stops.Length)
                            {
                                hash = HashBytes(hash, MemoryMarshal.AsBytes(stops.Slice(record, 2)));
                                vertex.StrokeThickness = 2f;
                            }
                        }
                        hash = HashValue(hash, vertex);
                    }
                    AddToTiles(tiles, hash, low * scale, high * scale);
                    indices = indices[count..];
                }
            }
            if (visits > MaximumChangedAreaTileVisits)
            {
                return false;
            }

            void AddToTiles(Span<ulong> tiles, ulong hash, Vector2 low, Vector2 high)
            {
                // One pixel more on each side than what the rasterizer can touch. Not a number: everywhere.
                float left = low.X >= clipLeft ? low.X - 1 : clipLeft;
                float top = low.Y >= clipTop ? low.Y - 1 : clipTop;
                float right = high.X <= clipRight ? high.X + 1 : clipRight;
                float bottom = high.Y <= clipBottom ? high.Y + 1 : clipBottom;
                if (left > right || top > bottom)
                {
                    return;
                }
                int firstColumn = Math.Clamp((int)(left / ChangedAreaTileSize), 0, columns - 1);
                int lastColumn = Math.Clamp((int)(right / ChangedAreaTileSize), 0, columns - 1);
                int firstRow = Math.Clamp((int)(top / ChangedAreaTileSize), 0, rows - 1);
                int lastRow = Math.Clamp((int)(bottom / ChangedAreaTileSize), 0, rows - 1);

                // The blocks inside; one that the window cuts off counts as whole.
                int firstBlockColumn = (firstColumn + ChangedAreaBlockTiles - 1) / ChangedAreaBlockTiles;
                int endBlockColumn = lastColumn == columns - 1 ? blockColumns : (lastColumn + 1) / ChangedAreaBlockTiles;
                int firstBlockRow = (firstRow + ChangedAreaBlockTiles - 1) / ChangedAreaBlockTiles;
                int endBlockRow = lastRow == rows - 1 ? blockRows : (lastRow + 1) / ChangedAreaBlockTiles;
                if (firstBlockColumn >= endBlockColumn || firstBlockRow >= endBlockRow)
                {
                    AddToRows(tiles, hash, firstRow, lastRow, firstColumn, lastColumn);
                    return;
                }

                visits += (endBlockColumn - firstBlockColumn) * (endBlockRow - firstBlockRow);
                for (int row = firstBlockRow; row < endBlockRow; row++)
                {
                    foreach (ref ulong block in blocks.AsSpan(row * blockColumns + firstBlockColumn, endBlockColumn - firstBlockColumn))
                    {
                        block = MixHash(block, hash);
                    }
                }

                // And the tiles around them.
                int top0 = firstBlockRow * ChangedAreaBlockTiles, bottom0 = Math.Min(rows, endBlockRow * ChangedAreaBlockTiles) - 1;
                int left0 = firstBlockColumn * ChangedAreaBlockTiles, right0 = Math.Min(columns, endBlockColumn * ChangedAreaBlockTiles) - 1;
                AddToRows(tiles, hash, firstRow, top0 - 1, firstColumn, lastColumn);
                AddToRows(tiles, hash, top0, bottom0, firstColumn, left0 - 1);
                AddToRows(tiles, hash, top0, bottom0, right0 + 1, lastColumn);
                AddToRows(tiles, hash, bottom0 + 1, lastRow, firstColumn, lastColumn);
            }

            void AddToRows(Span<ulong> tiles, ulong hash, int firstRow, int lastRow, int firstColumn, int lastColumn)
            {
                if (firstRow > lastRow || firstColumn > lastColumn)
                {
                    return;
                }

                visits += (lastColumn - firstColumn + 1) * (lastRow - firstRow + 1);
                for (int row = firstRow; row <= lastRow; row++)
                {
                    ReadOnlySpan<ulong> blockRow = blocks.AsSpan(row / ChangedAreaBlockTiles * blockColumns, blockColumns);
                    Span<ulong> tileRow = tiles.Slice(row * columns, columns);
                    for (int column = firstColumn; column <= lastColumn; column++)
                    {
                        // With what the block holds by now, so that the order of the two counts.
                        tileRow[column] = MixHash(MixHash(tileRow[column], blockRow[column / ChangedAreaBlockTiles]), hash);
                    }
                }
            }
        }

        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < columns; column++)
            {
                ref ulong tile = ref tiles[row * columns + column];
                tile = MixHash(tile, blocks[row / ChangedAreaBlockTiles * blockColumns + column / ChangedAreaBlockTiles]);
            }
        }
        return true;
    }

    private void HashBrushesAndMasks()
    {
        ReadOnlySpan<GpuBrush> brushes = CollectionsMarshal.AsSpan(_activeBrushes);
        ReadOnlySpan<GpuGradientStop> stops = CollectionsMarshal.AsSpan(_activeGradientStops);
        if (_changedAreaBrushHashes.Length < brushes.Length)
        {
            _changedAreaBrushHashes = new ulong[Math.Max(brushes.Length, _changedAreaBrushHashes.Length * 2)];
        }
        for (int index = 0; index < brushes.Length; index++)
        {
            GpuBrush brush = brushes[index];
            ulong hash = 5;
            // Long gradients keep their stops in a list of their own.
            if (brush.StopCount > 0 && (ulong)brush.StopOffset + brush.StopCount <= (ulong)stops.Length)
            {
                hash = HashBytes(hash, MemoryMarshal.AsBytes(stops.Slice((int)brush.StopOffset, (int)brush.StopCount)));
                brush.StopOffset = 0;
            }
            _changedAreaBrushHashes[index] = HashValue(hash, brush);
        }

        ReadOnlySpan<GpuTextStyle> styles = CollectionsMarshal.AsSpan(_activeTextStyles);
        if (_changedAreaTextStyleHashes.Length < styles.Length)
        {
            _changedAreaTextStyleHashes = new ulong[Math.Max(styles.Length, _changedAreaTextStyleHashes.Length * 2)];
        }
        for (int index = 0; index < styles.Length; index++)
        {
            _changedAreaTextStyleHashes[index] = HashValue(7, styles[index]);
        }

        _changedAreaMaskHashes.Clear();
        foreach (MaskBindGroupResource mask in _analyticMasksToReturnToPool)
        {
            _changedAreaMaskHashes[mask.BindGroupPtr] = HashValue(11, mask.SamplingUniforms);
        }
        foreach (MaskBindGroupResource mask in _compiledSceneAnalyticMaskResources)
        {
            _changedAreaMaskHashes[mask.BindGroupPtr] = HashValue(11, mask.SamplingUniforms);
        }
    }

    private ulong HashMask(in CompositorDrawCall drawCall, bool reusedCompiledScene)
    {
        if (drawCall.MaskBindGroupOverride != 0)
        {
            return _changedAreaMaskHashes.TryGetValue(drawCall.MaskBindGroupOverride, out ulong hash)
                ? hash
                : ++_changedAreaUnknownContent;
        }
        if (drawCall.MaskTexture == null)
        {
            return 0;
        }
        // Drawn anew for every compiled scene, into a pooled texture.
        return reusedCompiledScene
            ? MixHash(13, drawCall.MaskTexture.Id)
            : ++_changedAreaUnknownContent;
    }

    private ulong HashTexture(GpuTexture texture, bool reusedCompiledScene)
    {
        // The generation tells about writes through the texture and about the compositor's own offscreen passes.
        // Not about the owner of an imported texture, nor about compute shaders (effects), which run on a compile.
        if (texture.IsExternallyOwned ||
            (!reusedCompiledScene && (texture.Usage & TextureUsage.StorageBinding) != 0))
        {
            return ++_changedAreaUnknownContent;
        }
        return MixHash(MixHash(19, texture.Id), texture.Generation);
    }

    /// <summary>
    /// Adds what the vertex shader makes of a vertex, as vs_main in Vector.wgsl: strokes, curves, caps and joins are
    /// widened there. A shape this method does not know covers everything, so any change of it draws the whole frame.
    /// </summary>
    private static void AddVectorBounds(ref VectorVertex vertex, uint index, float scale, ref Vector2 low, ref Vector2 high)
    {
        float encoded = vertex.ShapeType >= 1000f ? vertex.ShapeType - 1000f : vertex.ShapeType;
        // -1: one device pixel; less: a width that ignores the transform.
        float stroke = vertex.StrokeThickness;
        float thickness = stroke == -1f ? 1f / scale : stroke < -1f ? -stroke - 1f : stroke;
        Vector2 from = vertex.Position;
        Vector2 to = from;
        float padding = 0f;
        switch (encoded < 95f ? (int)MathF.Round(encoded) : -1)
        {
            case 0 or 1 or 2 or 4 or 7 or 12 or 13 or 14 or 15 or 16 or 17 or 21 or 25:
                break;
            case 3: // a line; its miter reaches four half widths
                padding = thickness * 2f + 3f;
                break;
            case 5 or 6: // a curve stays inside its control points
                from = Vector2.Min(Vector2.Min(from, vertex.TexCoord), vertex.ShapeSize);
                to = Vector2.Max(Vector2.Max(to, vertex.TexCoord), vertex.ShapeSize);
                if (encoded > 5.5f)
                {
                    var last = new Vector2(vertex.Color.X, vertex.Color.Y);
                    from = Vector2.Min(from, last);
                    to = Vector2.Max(to, last);
                }
                padding = thickness + 3f;
                vertex.CornerRadius = index - vertex.CornerRadius; // holds its first vertex, which moves with the list
                break;
            case 19 or 20: // a point and the offset of its corner
                from = Vector2.Min(from, from + vertex.TexCoord);
                to = Vector2.Max(to, to + vertex.TexCoord);
                padding = 1f;
                break;
            case 22: // a cap; holds its first vertex too
                padding = thickness + 3f;
                vertex.ShapeSize.X = index - vertex.ShapeSize.X;
                break;
            case 23: // a join; likewise
                padding = thickness * (MathF.Max(vertex.Color.Y, 1f) + 1f) + 3f;
                vertex.Color.Z = index - vertex.Color.Z;
                break;
            default:
                from = new Vector2(float.NegativeInfinity);
                to = new Vector2(float.PositiveInfinity);
                break;
        }
        low = Vector2.Min(low, from - new Vector2(padding));
        high = Vector2.Max(high, to + new Vector2(padding));
    }

    private static void GetGlyphBounds(in GlyphInstance glyph, float scale, out Vector2 low, out Vector2 high)
    {
        // As text_glyph_vertex in TextGlyphGeometryCommon.wgsl.
        float ratio = glyph.ScaleBoldItalicUseMvp.X;
        float skew = glyph.ScaleBoldItalicUseMvp.Z;
        float left = glyph.BearSize.X / scale * ratio + glyph.ScaleBoldItalicUseMvp.Y;
        float top = glyph.BearSize.Y / scale * ratio;
        float right = left + glyph.BearSize.Z / scale * ratio;
        float bottom = top + glyph.BearSize.W / scale * ratio;
        Vector2 a = (left - top * skew) * glyph.BasisX + top * glyph.BasisY;
        Vector2 b = (right - top * skew) * glyph.BasisX + top * glyph.BasisY;
        Vector2 c = (right - bottom * skew) * glyph.BasisX + bottom * glyph.BasisY;
        Vector2 d = (left - bottom * skew) * glyph.BasisX + bottom * glyph.BasisY;
        low = glyph.SnappedLogicalPos + Vector2.Min(Vector2.Min(a, b), Vector2.Min(c, d));
        high = glyph.SnappedLogicalPos + Vector2.Max(Vector2.Max(a, b), Vector2.Max(c, d));
    }

    private static ulong MixHash(ulong hash, ulong value)
    {
        hash = (hash ^ value) * 0x9E3779B97F4A7C15UL;
        return hash ^ (hash >> 32);
    }

    private static ulong HashValue<T>(ulong hash, in T value) where T : unmanaged =>
        HashBytes(hash, MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in value)));

    private static ulong HashBytes(ulong hash, ReadOnlySpan<byte> bytes)
    {
        foreach (ulong part in MemoryMarshal.Cast<byte, ulong>(bytes))
        {
            hash = MixHash(hash, part);
        }
        for (int index = bytes.Length & ~7; index < bytes.Length; index++)
        {
            hash = MixHash(hash, bytes[index]);
        }
        return hash;
    }

    /// <summary>Overwrites the area of the open primary pass with the clear color: a pass clears its whole target only.</summary>
    private void ClearPrimaryPassArea(RenderPassEncoder* pass, ChangedPixelArea area)
    {
        if (_changedAreaClearPipeline == null)
        {
            ShaderModule* shader = _pipelineCache.GetOrCreateShader("ChangedAreaClear", s_targetClearShader, "Changed Area Clear");
            _changedAreaClearPipeline = _pipelineCache.GetOrCreateRenderPipeline(
                "ChangedAreaClear", shader, "vs_target_clear", "fs_target_clear", RenderFormat, enableBlend: false);
            _changedAreaClearColor = new GpuBuffer(
                _context, (uint)sizeof(Vector4), BufferUsage.Uniform | BufferUsage.CopyDst, "Changed Area Clear Color");
            BindGroupLayout* layout = _context.Api.RenderPipelineGetBindGroupLayout(_changedAreaClearPipeline, 0);
            var entry = new BindGroupEntry
            {
                Binding = 0,
                Buffer = _changedAreaClearColor.BufferPtr,
                Size = _changedAreaClearColor.Size
            };
            var descriptor = new BindGroupDescriptor { Layout = layout, EntryCount = 1, Entries = &entry };
            _changedAreaClearBindGroup = _context.Api.DeviceCreateBindGroup(_context.Device, &descriptor);
            _context.Api.BindGroupLayoutRelease(layout);
        }
        _changedAreaClearColor!.WriteSingle(ClearColor);
        _context.Api.RenderPassEncoderSetScissorRect(pass, area.X, area.Y, area.Width, area.Height);
        _context.Api.RenderPassEncoderSetPipeline(pass, _changedAreaClearPipeline);
        _context.Api.RenderPassEncoderSetBindGroup(pass, 0, _changedAreaClearBindGroup, 0, null);
        _context.Api.RenderPassEncoderDraw(pass, 3, 1, 0, 0);
    }

    private void DisposeChangedArea()
    {
        if (_changedAreaClearBindGroup != null)
        {
            QueueBindGroupRelease((nint)_changedAreaClearBindGroup);
            _changedAreaClearBindGroup = null;
        }
        _changedAreaClearColor?.Dispose();
        _changedAreaClearColor = null;
        _changedAreaClearPipeline = null; // the pipeline cache owns it
    }
}
