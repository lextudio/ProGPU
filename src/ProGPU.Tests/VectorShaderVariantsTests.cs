using System.Numerics;
using ProGPU.Backend;
using ProGPU.Scene;
using ProGPU.Tests.Headless;
using ProGPU.Vector;
using Silk.NET.WebGPU;
using Xunit;

namespace ProGPU.Tests;

public sealed class VectorShaderVariantsTests
{
    [Fact]
    public void EveryVariantFindsItsBranchesInTheSharedSource()
    {
        for (int value = 0; value <= (int)VectorShaderFeatures.All; value++)
        {
            var features = (VectorShaderFeatures)value;
            string source = VectorShaderVariants.GetSource(features);
            int cuts = (features.HasFlag(VectorShaderFeatures.ProceduralBrushes) ? 0 : 3) +
                (features.HasFlag(VectorShaderFeatures.CapsAndJoins) ? 0 : 2) +
                (features.HasFlag(VectorShaderFeatures.SpecialShapes) ? 0 : 4);
            Assert.Equal(cuts, source.Split("if (false) {").Length - 1);
        }

        Assert.Same(Shaders.VectorShader, VectorShaderVariants.GetSource(VectorShaderFeatures.All));
    }

    [Theory]
    [InlineData(0f, VectorShaderFeatures.None)]
    [InlineData(1003f, VectorShaderFeatures.None)]
    [InlineData(204f, VectorShaderFeatures.None)]
    [InlineData(1026f, VectorShaderFeatures.None)]
    [InlineData(22f, VectorShaderFeatures.CapsAndJoins)]
    [InlineData(1123f, VectorShaderFeatures.CapsAndJoins)]
    [InlineData(218f, VectorShaderFeatures.SpecialShapes)]
    [InlineData(1125f, VectorShaderFeatures.SpecialShapes)]
    [InlineData(40f, VectorShaderFeatures.All)]
    public void ShapesNeedTheirBranch(float encoded, VectorShaderFeatures expected) =>
        Assert.Equal(expected, VectorShaderVariants.ForShape(encoded));

    // Each scene needs more of the shader than the one before; a compositor with the whole shader must draw the same.
    [Fact]
    public unsafe void GrowingVariantsDrawWhatTheWholeShaderDraws()
    {
        byte[][] variants = Draw(precompile: false, out string[] keys);
        byte[][] whole = Draw(precompile: true, out _);

        Assert.Equal(["Vector_Without7", "Vector_Without5", "Vector_Without4"], keys);
        for (int scene = 0; scene < whole.Length; scene++)
        {
            Assert.Contains(whole[scene], value => value is > 0 and < 255);
            Assert.Equal(whole[scene], variants[scene]);
        }
    }

    private static unsafe byte[][] Draw(bool precompile, out string[] keys)
    {
        using var context = new WgpuContext();
        context.Initialize(null);
        using var compositor = new Compositor(context, TextureFormat.Rgba8Unorm,
            CompositorOptions.Default with { EnableGpuHitTesting = false, PrecompileBasePipelines = precompile });
        using var target = new GpuTexture(context, 64, 64, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "Vector shader variants test");
        var visual = new DrawingVisual { Size = new Vector2(64f, 64f) };
        GradientStop[] stops = [new(new Vector4(1f, 0f, 0f, 1f), 0f), new(new Vector4(0f, 0f, 1f, 1f), 1f)];
        var black = new SolidColorBrush(new Vector4(0f, 0f, 0f, 1f));
        var pixels = new List<byte[]>();
        var drawn = new List<string>();
        for (int scene = 0; scene < 3; scene++)
        {
            switch (scene)
            {
                case 0:
                    visual.Context.DrawRectangle(new LinearGradientBrush(Vector2.Zero, new Vector2(64f, 0f), stops), null, new Rect(0f, 0f, 64f, 20f));
                    visual.Context.DrawEllipse(black, null, new Vector2(14f, 32f), 9f, 7f);
                    visual.Context.DrawLine(new Pen(black, 3f), new Vector2(30f, 24f), new Vector2(60f, 40f));
                    break;
                case 1:
                    var path = new PathGeometry();
                    var figure = new PathFigure { StartPoint = new Vector2(6f, 44f) };
                    figure.Segments.Add(new LineSegment(new Vector2(20f, 58f)));
                    figure.Segments.Add(new LineSegment(new Vector2(34f, 44f)));
                    path.Figures.Add(figure);
                    visual.Context.DrawPath(null, new Pen(black, Pen.HairlineThickness), path);
                    break;
                case 2:
                    visual.Context.DrawRectangle(new PerlinNoiseBrush(false, new Vector2(0.1f, 0.1f), 2, 3f, Vector2.Zero), null, new Rect(40f, 42f, 20f, 20f));
                    break;
            }

            compositor.RenderScene(visual, 64, 64, target.ViewPtr);
            pixels.Add(target.ReadPixels());
            drawn.Add(compositor.GeneralVectorShaderKey);
        }

        keys = [.. drawn];
        return [.. pixels];
    }
}
