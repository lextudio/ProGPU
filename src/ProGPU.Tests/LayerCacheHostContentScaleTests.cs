using System.Numerics;
using ProGPU.Backend;
using ProGPU.Scene;
using ProGPU.Tests.Headless;
using ProGPU.Vector;
using Silk.NET.WebGPU;
using Xunit;

namespace ProGPU.Tests;

// A mobile host keeps the compositor at scale 1 and scales its root visual by the device scale. Layer caches must
// still rasterise at device resolution, as WPF's BitmapCache does at the device DPI.
public sealed unsafe class LayerCacheHostContentScaleTests
{
    [Fact]
    public void MainPassLayerCacheUsesHostContentScale()
    {
        using var window = new HeadlessWindow(128, 64);
        using var target = CreateTarget(window, 128, 64);
        var (root, cached) = CreateScaledRoot(3f);

        window.Compositor.RenderScene(root, 128, 64, target.ViewPtr);
        Assert.Equal(32u, cached.LayerTexture!.Width);

        window.Compositor.HostContentScale = 3f;
        cached.IsDirty = true;
        window.Compositor.RenderScene(root, 128, 64, target.ViewPtr);
        Assert.Equal(96u, cached.LayerTexture!.Width);
        Assert.Equal(48u, cached.LayerTexture.Height);
    }

    [Fact]
    public void OffscreenPassDoesNotApplyHostContentScaleAgain()
    {
        using var window = new HeadlessWindow(64, 64);
        using var target = CreateTarget(window, 64, 32);
        var cached = new CachedVisual();
        window.Compositor.HostContentScale = 3f;

        window.Compositor.RenderOffscreen(
            cached, width: 32, height: 16, targetTexture: target, padding: 0f, dpiScale: 2f);

        Assert.Equal(64u, cached.LayerTexture!.Width);
        Assert.Equal(32u, cached.LayerTexture.Height);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-2f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void InvalidHostContentScaleFallsBackToOne(float value)
    {
        using var window = new HeadlessWindow(16, 16);
        window.Compositor.HostContentScale = value;
        Assert.Equal(1f, window.Compositor.HostContentScale);
    }

    private static (ContainerVisual Root, CachedVisual Cached) CreateScaledRoot(float scale)
    {
        var root = new ContainerVisual
        {
            Size = new Vector2(128f / scale, 64f / scale),
            Transform = Matrix4x4.CreateScale(scale, scale, 1f)
        };
        var cached = new CachedVisual();
        root.AddChild(cached);
        return (root, cached);
    }

    private static GpuTexture CreateTarget(HeadlessWindow window, uint width, uint height) =>
        new(window.Context, width, height, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding | TextureUsage.CopySrc,
            "Host content scale target");

    private sealed class CachedVisual : DrawingVisual
    {
        public CachedVisual()
        {
            Size = new Vector2(32f, 16f);
            CacheAsLayer = true;
            Context.DrawRectangle(
                new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
                pen: null,
                new Rect(Vector2.Zero, Size));
        }
    }
}
