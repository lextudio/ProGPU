using System;
using System.Numerics;
using System.Runtime.InteropServices;
using ProGPU.Backend;
using Silk.NET.WebGPU;
using ProGPU.Scene;
using ProGPU.Tests.Headless;
using ProGPU.Vector;
using Xunit;

namespace ProGPU.Tests;

/// <summary>
/// The hit-test cache writes triangle fills without building a path for each one, and the compositor keeps the last
/// index when a frame hit-tests the same content again.
/// </summary>
public sealed class GpuHitTestIndexReuseTests
{
    private static readonly Brush White = new SolidColorBrush(Vector4.One);

    private static RenderCommand Quad(Vector2 p1, Vector2 p2, Vector2 p3, Vector2 p4, bool withPaths) => new()
    {
        Type = RenderCommandType.FillQuad,
        HitTestId = 7,
        Position = p1,
        Position2 = p2,
        Position3 = p3,
        Position4 = p4,
        Brush = White,
        GeometryCache = withPaths
            ? RenderCommandGeometryCache.ForFillPaths(
                RenderCommandGeometryCache.CreateTrianglePath(p1, p2, p3),
                RenderCommandGeometryCache.CreateTrianglePath(p1, p3, p4))
            : null
    };

    private static GpuHitTestIndex Index(RenderCommand command, Matrix4x4 transform)
    {
        using var builder = new GpuRenderCommandHitTestCacheBuilder();
        builder.AddCommand(command, transform);
        return builder.BuildIndex();
    }

    [Theory]
    [InlineData(0f, 0f, 10f, 0f, 2f, 2f, 0f, 10f)]
    [InlineData(-3.5f, 1.25f, 40f, -7f, 12f, 30f, -20f, 9f)]
    // The second triangle ends where it starts (p4 == p1), so its figure gets no closing edge.
    [InlineData(0f, 0f, 10f, 0f, 2f, 2f, 0f, 0f)]
    public void TriangleFillsMatchTheCompiledTrianglePath(float x1, float y1, float x2, float y2, float x3, float y3, float x4, float y4)
    {
        var p1 = new Vector2(x1, y1);
        var p2 = new Vector2(x2, y2);
        var p3 = new Vector2(x3, y3);
        var p4 = new Vector2(x4, y4);
        var transform = Matrix4x4.CreateScale(1.5f) * Matrix4x4.CreateTranslation(3f, -2f, 0f);

        var direct = Index(Quad(p1, p2, p3, p4, withPaths: false), transform);
        var compiled = Index(Quad(p1, p2, p3, p4, withPaths: true), transform);

        Assert.Equal(2, direct.PrimitiveSpan.Length);
        Assert.True(MemoryMarshal.AsBytes(direct.PrimitiveSpan).SequenceEqual(MemoryMarshal.AsBytes(compiled.PrimitiveSpan)));
        Assert.True(MemoryMarshal.AsBytes(direct.PathSegmentSpan).SequenceEqual(MemoryMarshal.AsBytes(compiled.PathSegmentSpan)));
    }

    [Fact]
    public void DescribesOnlyAnIndexOfTheSameContent()
    {
        using var builder = new GpuRenderCommandHitTestCacheBuilder();
        var quad = Quad(new Vector2(0, 0), new Vector2(10, 0), new Vector2(10, 10), new Vector2(0, 10), withPaths: false);
        builder.AddCommand(quad, Matrix4x4.Identity);
        var index = builder.BuildIndex();

        Assert.False(builder.Describes(null));
        Assert.True(builder.Describes(index));

        builder.Clear();
        builder.AddCommand(quad, Matrix4x4.Identity);
        Assert.True(builder.Describes(index));

        builder.Clear();
        builder.AddCommand(quad, Matrix4x4.CreateTranslation(1f, 0f, 0f));
        Assert.False(builder.Describes(index));

        builder.Clear();
        Assert.False(builder.Describes(index));
    }

    [Fact]
    public unsafe void CompositorPublishesTheLastIndexAgainForTheSameHitContent()
    {
        using var window = new HeadlessWindow(40, 40);
        using var target = new GpuTexture(
            window.Context,
            40,
            40,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "GPU Hit Test Reuse Target");
        using var compositor = new Compositor(window.Context, TextureFormat.Rgba8Unorm);
        var visual = new DrawingVisual();
        visual.Context.DrawRectangle(new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)), null, new Rect(0f, 0f, 20f, 20f));

        compositor.RenderScene(visual, 32, 32, target.ViewPtr);
        var index = compositor.LastHitTestIndex;
        var deviceIndex = compositor.LastHitTestDeviceIndex;
        Assert.NotNull(index);
        Assert.NotNull(deviceIndex);

        // A new size compiles the scene again; its hit-test content is the same.
        compositor.RenderScene(visual, 36, 36, target.ViewPtr);
        Assert.Same(index, compositor.LastHitTestIndex);
        Assert.Same(deviceIndex, compositor.LastHitTestDeviceIndex);
        Assert.True(compositor.TryHitTestPoint(new Vector2(10f, 10f), out var hit) && hit.HasHit);

        visual.Context.Clear();
        visual.Context.DrawRectangle(new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)), null, new Rect(0f, 0f, 30f, 30f));
        compositor.RenderScene(visual, 40, 40, target.ViewPtr);
        Assert.NotNull(compositor.LastHitTestIndex);
        Assert.NotSame(index, compositor.LastHitTestIndex);
        Assert.NotSame(deviceIndex, compositor.LastHitTestDeviceIndex);
        Assert.True(compositor.TryHitTestPoint(new Vector2(25f, 25f), out hit) && hit.HasHit);
    }
}
