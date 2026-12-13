using System.Linq;
using ProGPU.Tests.Headless;
using ProGPU.Vector;
using Xunit;

namespace ProGPU.Tests;

/// <summary>
/// Atlas pressure must never terminate a frame: a live set larger than one
/// 512x512 page grows the atlas, and a raster larger than the maximum atlas is
/// skipped instead of making every recovery strategy fail.
/// </summary>
public sealed class PathAtlasOverflowTests
{
    private static PathGeometry[] ListRows(int count) => Enumerable.Range(0, count)
        .Select(index => PrimitivePathGeometry.CreateRectangle(0f, index * 24f, 300f + (index % 7), 20f))
        .ToArray();

    [Fact]
    public void LiveSetLargerThanOneInitialPageGrowsTheAtlas()
    {
        using var atlas = new PathAtlas(HeadlessWindow.Shared.Context, atlasSize: 4096);
        Assert.Equal(512u, atlas.AtlasSize);
        PathGeometry[] rows = ListRows(120);

        PathAtlas.PathInfo[] placed = rows.Select(path => atlas.GetOrCreatePath(path, scale: 1f)).ToArray();
        if (atlas.CapacityExceeded)
        {
            atlas.ResetForRenderRetry();
            placed = rows.Select(path => atlas.GetOrCreatePath(path, scale: 1f)).ToArray();
        }

        Assert.False(atlas.CapacityExceeded);
        Assert.True(atlas.AtlasSize > 512u);
        Assert.All(placed, static info => Assert.True(info.Width > 0 && info.Height > 0));
    }

    [Fact]
    public void RasterBeyondMaximumAtlasIsSkippedWithoutFailingRetry()
    {
        using var atlas = new PathAtlas(HeadlessWindow.Shared.Context, atlasSize: 512);
        PathGeometry[] rows = ListRows(10);
        PathGeometry oversized = PrimitivePathGeometry.CreateRectangle(0f, 0f, 300f, 2400f);
        PathGeometry[] frame = rows.Append(oversized).ToArray();

        PathAtlas.PathInfo[] first = frame.Select(path => atlas.GetOrCreatePath(path, scale: 1f)).ToArray();
        Assert.Equal(0u, first[^1].Width);
        Assert.Equal(1L, atlas.OversizedPathSkipCount);

        // Even when another pressure forces a recovery pass, the oversized path is
        // not part of the packing problem.
        atlas.ResetForRenderRetry();
        PathAtlas.PathInfo[] retried = frame.Select(path => atlas.GetOrCreatePath(path, scale: 1f)).ToArray();

        Assert.False(atlas.CapacityExceeded);
        Assert.Equal(0u, retried[^1].Width);
        Assert.All(retried.Take(rows.Length), static info => Assert.True(info.Width > 0 && info.Height > 0));
    }

    [Fact]
    public void LiveSetBeyondMaximumAtlasDrawsWhatFitsInsteadOfThrowing()
    {
        using var atlas = new PathAtlas(HeadlessWindow.Shared.Context, atlasSize: 512);
        PathGeometry[] rows = ListRows(114);

        _ = rows.Select(path => atlas.GetOrCreatePath(path, scale: 1f)).ToArray();
        Assert.True(atlas.CapacityExceeded);

        atlas.ResetForRenderRetry();
        PathAtlas.PathInfo[] retried = rows.Select(path => atlas.GetOrCreatePath(path, scale: 1f)).ToArray();

        Assert.False(atlas.CapacityExceeded);
        int drawn = retried.Count(static info => info.Width > 0);
        Assert.True(drawn > 0);
        Assert.Equal(rows.Length - drawn, atlas.OverflowPathSkipCount);
    }
}
