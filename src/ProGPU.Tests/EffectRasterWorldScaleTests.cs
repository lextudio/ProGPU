using System.Numerics;
using ProGPU.Scene;
using Xunit;

namespace ProGPU.Tests;

public class EffectRasterWorldScaleTests
{
    [Fact]
    public void IdentityAndDownscaleKeepTheCompositorDpi()
    {
        Assert.Equal(1f, Compositor.MeasureEffectRasterWorldScale(Matrix4x4.Identity));
        Assert.Equal(1f, Compositor.MeasureEffectRasterWorldScale(Matrix4x4.CreateScale(0.5f)));
        Assert.Equal(1f, Compositor.MeasureEffectRasterWorldScale(Matrix4x4.CreateTranslation(40, -7, 0)));
    }

    [Fact]
    public void DeviceScaleRootsAreKeptExactly()
    {
        Assert.Equal(2.625f, Compositor.MeasureEffectRasterWorldScale(Matrix4x4.CreateScale(2.625f, 2.625f, 1f)));
        Assert.Equal(3f, Compositor.MeasureEffectRasterWorldScale(
            Matrix4x4.CreateTranslation(12, 30, 0) * Matrix4x4.CreateScale(3f, 3f, 1f)));
    }

    [Fact]
    public void TheLargerAxisRoundedUpToAnEighthAndCapped()
    {
        Assert.Equal(2.125f, Compositor.MeasureEffectRasterWorldScale(Matrix4x4.CreateScale(1.5f, 2.1f, 1f)));
        Assert.Equal(8f, Compositor.MeasureEffectRasterWorldScale(Matrix4x4.CreateScale(40f, 40f, 1f)));
    }

    [Fact]
    public void RotationDoesNotChangeTheScale()
    {
        var rotated = Matrix4x4.CreateRotationZ(0.7f) * Matrix4x4.CreateScale(2f, 2f, 1f);
        Assert.Equal(2f, Compositor.MeasureEffectRasterWorldScale(rotated));
    }

    [Fact]
    public void NonFiniteTransformsFallBackToTheCompositorDpi()
    {
        var broken = Matrix4x4.Identity;
        broken.M11 = float.NaN;
        Assert.Equal(1f, Compositor.MeasureEffectRasterWorldScale(broken));
    }
}
