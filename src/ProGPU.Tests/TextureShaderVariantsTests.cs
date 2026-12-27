using System.Numerics;
using ProGPU.Backend;
using ProGPU.Scene;
using Silk.NET.WebGPU;
using Xunit;

namespace ProGPU.Tests;

public sealed class TextureShaderVariantsTests
{
    [Fact]
    public void EveryVariantFindsItsBranchesInBothShaders()
    {
        foreach (bool unmasked in new[] { false, true })
        {
            for (int value = 0; value <= (int)TextureShaderFeatures.All; value++)
            {
                var features = (TextureShaderFeatures)value;
                string source = TextureShaderVariants.GetSource(features, unmasked);
                int cuts = (features.HasFlag(TextureShaderFeatures.ExplicitFant) ? 0 : 2) +
                    (features.HasFlag(TextureShaderFeatures.Bicubic) ? 0 : 1) +
                    (features.HasFlag(TextureShaderFeatures.AtlasColors) ? 0 : 1);
                Assert.Equal(cuts, source.Split("if (false) {").Length - 1);
            }
        }
    }

    // Each scene needs more of the shader than the one before; a compositor with the whole shader must draw the same.
    [Fact]
    public void GrowingVariantsDrawWhatTheWholeShaderDraws()
    {
        byte[][] variants = Draw(precompile: false, out string[] names);
        byte[][] whole = Draw(precompile: true, out _);

        Assert.Equal(["_Without7", "_Without5", "_Without4", ""], names);
        for (int scene = 0; scene < whole.Length; scene++)
        {
            Assert.Contains(whole[scene], value => value is > 0 and < 255);
            Assert.Equal(whole[scene], variants[scene]);
            if (scene > 0) Assert.NotEqual(whole[scene - 1], whole[scene]);
        }
    }

    private static unsafe byte[][] Draw(bool precompile, out string[] names)
    {
        using var context = new WgpuContext();
        context.Initialize(null);
        using var compositor = new Compositor(context, TextureFormat.Rgba8Unorm,
            CompositorOptions.Default with { EnableGpuHitTesting = false, PrecompileBasePipelines = precompile });
        using var target = new GpuTexture(context, 64, 64, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "Image shader variants target");
        using var image = new GpuTexture(context, 32, 32, TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst, "Image shader variants image", alphaMode: GpuTextureAlphaMode.Straight);
        var source = new byte[32 * 32 * 4];
        for (int i = 0; i < source.Length; i += 4)
        {
            int x = i / 4 % 32, y = i / 128;
            (source[i], source[i + 1], source[i + 2], source[i + 3]) = ((byte)(x * 8), (byte)(y * 8), (byte)((x ^ y) * 8), 255);
        }

        image.WritePixels<byte>(source);
        var all = new Rect(0f, 0f, 32f, 32f);
        var visual = new DrawingVisual { Size = new Vector2(64f, 64f) };
        var pixels = new List<byte[]>();
        var drawn = new List<string>();
        for (int scene = 0; scene < 4; scene++)
        {
            switch (scene)
            {
                case 0:
                    visual.Context.DrawTexture(image, new Rect(2f, 2f, 25f, 25f));
                    break;
                case 1:
                    visual.Context.DrawTexture(image, new Rect(32f, 2f, 28f, 28f), all, Matrix4x4.Identity, TextureSamplingMode.Cubic);
                    break;
                case 2:
                    visual.Context.DrawTexture(image, new Rect(2f, 34f, 11f, 11f), all, Matrix4x4.Identity,
                        TextureSamplingMode.Linear, new Vector2(-256f, 0.5f));
                    break;
                case 3:
                    visual.Context.Commands.Add(new RenderCommand
                    {
                        Type = RenderCommandType.DrawTexture,
                        Texture = image,
                        TextureSamplingMode = TextureSamplingMode.Linear,
                        TexturePatches = [new TexturePatch(all, new Rect(32f, 34f, 24f, 24f), Matrix3x2.Identity,
                            new Vector4(1f, 0.5f, 0f, 1f), VertexColorBlendMode.Modulate)],
                    });
                    break;
            }

            compositor.RenderScene(visual, 64, 64, target.ViewPtr);
            pixels.Add(target.ReadPixels());
            drawn.Add(compositor.TextureShaderSuffix);
        }

        names = [.. drawn];
        return [.. pixels];
    }
}
