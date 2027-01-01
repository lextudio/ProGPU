using System.Numerics;
using ProGPU.Backend;
using ProGPU.Scene;
using ProGPU.Vector;
using Silk.NET.WebGPU;
using Xunit;

namespace ProGPU.Tests;

public sealed class GradientRectPipelineTests
{
    private const uint Size = 192;

    private static readonly GradientStop[] TwoStops = [new(new Vector4(1f, 0.2f, 0f, 1f), 0.1f), new(new Vector4(0f, 0.3f, 1f, 0.5f), 0.8f)];
    private static readonly GradientStop[] ThreeStops = [.. TwoStops, new(new Vector4(0f, 1f, 0f, 1f), 0.95f)];
    private static readonly GradientStop[] EqualOffsets = [new(new Vector4(1f, 0f, 0f, 1f), 0.5f), new(new Vector4(0f, 0f, 1f, 1f), 0.5f)];

    public static TheoryData<string> Scenes => new(
        "pad", "reflect", "repeat", "decal", "linear colours", "three stops", "three stops, linear colours", "equal offsets", "one stop",
        "no length", "opacity", "brush transform", "rotated", "scaled", "fractional edges", "aliased", "stroke", "opacity mask", "multiply");

    [Theory]
    [MemberData(nameof(Scenes))]
    public void DrawsWhatTheGeneralShaderDraws(string scene)
    {
        byte[] general = Draw(scene, float.PositiveInfinity, out bool usedByGeneral);
        byte[] special = Draw(scene, 0f, out bool used);

        Assert.False(usedByGeneral);
        Assert.Equal(scene != "stroke", used);
        Assert.Contains(general, static value => value is > 0 and < 255);
        int largest = 0;
        for (int i = 0; i < general.Length; i++) largest = Math.Max(largest, Math.Abs(general[i] - special[i]));
        // The interpolated coordinates may round to the neighbouring value.
        Assert.InRange(largest, 0, 1);
    }

    [Fact]
    public void SmallRectanglesStayInTheGeneralBatch()
    {
        Draw("small", null, out bool used);
        Assert.False(used);
        Draw("pad", null, out used);
        Assert.True(used);
    }

    private static unsafe byte[] Draw(string scene, float? minimumArea, out bool used)
    {
        using var context = new WgpuContext();
        context.Initialize(null);
        using var compositor = new Compositor(context, TextureFormat.Rgba8Unorm, CompositorOptions.Default with { EnableGpuHitTesting = false });
        if (minimumArea is { } area) compositor.MinimumGradientRectArea = area;
        using var target = new GpuTexture(context, Size, Size, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "Gradient rectangle test");
        var visual = new DrawingVisual { Size = new Vector2(Size) };
        Record(visual.Context, scene);
        compositor.RenderScene(visual, Size, Size, target.ViewPtr);
        used = compositor.DrawsGradientRects;
        return target.ReadPixels();
    }

    private static void Record(DrawingContext context, string scene)
    {
        var brush = new LinearGradientBrush(new Vector2(40f, 30f), new Vector2(120f, 90f), scene switch
        {
            "three stops" or "three stops, linear colours" => ThreeStops,
            "equal offsets" => EqualOffsets,
            "one stop" => [TwoStops[1]],
            _ => TwoStops
        })
        {
            SpreadMethod = scene switch
            {
                "reflect" => GradientSpreadMethod.Reflect,
                "repeat" => GradientSpreadMethod.Repeat,
                "decal" => GradientSpreadMethod.Decal,
                _ => GradientSpreadMethod.Pad
            },
            ColorInterpolationMode = scene.EndsWith("linear colours", StringComparison.Ordinal)
                ? GradientColorInterpolationMode.ScRgbLinearInterpolation
                : GradientColorInterpolationMode.SRgbLinearInterpolation
        };
        if (scene == "no length") brush.EndPoint = brush.StartPoint;
        if (scene == "opacity") brush.Opacity = 0.4f;
        if (scene == "brush transform") brush.CoordinateTransform = Matrix4x4.CreateRotationZ(0.5f) * Matrix4x4.CreateTranslation(9f, -14f, 0f);

        var backdrop = new SolidColorBrush(new Vector4(0.9f, 0.8f, 0.3f, 1f));
        context.DrawRectangle(backdrop, null, new Rect(0f, 0f, Size, 100f));
        var rect = scene == "small" ? new Rect(20f, 20f, 60f, 60f) : new Rect(12f, 16f, 160f, 150f);
        switch (scene)
        {
            case "rotated":
                context.DrawRectangle(brush, null, rect, Matrix4x4.CreateRotationZ(0.2f) * Matrix4x4.CreateTranslation(20f, -12f, 0f));
                break;
            case "scaled":
                context.DrawRectangle(brush, null, new Rect(10f, 12f, 90f, 80f), Matrix4x4.CreateScale(1.75f, 1.6f, 1f));
                break;
            case "fractional edges":
                context.DrawRectangle(brush, null, new Rect(12.3f, 16.6f, 150.45f, 140.2f));
                break;
            case "aliased":
                context.Commands.Add(new RenderCommand { Type = RenderCommandType.DrawRect, Rect = new Rect(12.3f, 16.6f, 150.45f, 140.2f), Brush = brush, IsEdgeAliased = true });
                break;
            case "stroke":
                context.DrawRectangle(brush, new Pen(backdrop, 5f), rect);
                break;
            case "opacity mask":
                context.PushOpacityMask(new LinearGradientBrush(Vector2.Zero, new Vector2(Size, 0f),
                    [new(new Vector4(1f, 1f, 1f, 1f), 0f), new(new Vector4(1f, 1f, 1f, 0f), 1f)]), rect);
                context.DrawRectangle(brush, null, rect);
                context.PopOpacityMask();
                break;
            case "multiply":
                context.PushBlendMode(GpuBlendMode.Multiply);
                context.DrawRectangle(brush, null, rect);
                context.PopBlendMode();
                break;
            default:
                context.DrawRectangle(brush, null, rect);
                break;
        }
    }
}
