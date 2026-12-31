using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Microsoft.UI.Xaml;
using ProGPU.Backend;
using ProGPU.Fonts.Inter;
using ProGPU.Scene;
using ProGPU.Tests.Headless;
using ProGPU.Vector;
using Silk.NET.WebGPU;
using Xunit;

namespace ProGPU.Tests;

/// <summary>
/// <see cref="Compositor.DrawChangedAreaOnly"/>: a frame drawn over the last one must equal, to the pixel, the frame a
/// second compositor draws from nothing.
/// </summary>
public sealed class ChangedAreaTests
{
    private const uint Size = 320;
    private static readonly CompositorOptions s_oneSample = new() { PrimarySampleCount = 1, EnableGpuHitTesting = false };

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, false)]
    [InlineData(5, false)]
    [InlineData(6, false)]
    [InlineData(7, true)]
    [InlineData(8, true)]
    public void RandomChangesGiveTheSamePictureAsWholeFrames(int seed, bool effects)
    {
        using var kept = new HeadlessWindow(Size, Size, s_oneSample);
        using var whole = new HeadlessWindow(Size, Size, s_oneSample);
        kept.Compositor.DrawChangedAreaOnly = true;
        // Not opaque: what is left of the last frame would shine through.
        kept.Compositor.ClearColor = whole.Compositor.ClearColor = new Vector4(0.1f, 0.2f, 0.3f, 0.5f);
        using var texture = new SharedImage(kept, whole);

        var random = new Random(seed);
        List<Item> items = Enumerable.Range(0, 14).Select(_ => NewItem(random)).ToList();
        if (effects)
        {
            items.Add(NewItem(random) with { Kind = EffectKind });
        }
        int partial = 0;
        for (int step = 0; step < 60; step++)
        {
            string change = Change(random, items, texture);
            kept.Content = new Drawing(items, texture.First);
            whole.Content = new Drawing(items, texture.Second);
            kept.Render();
            whole.Render();
            if (kept.Compositor.LastChangedArea != null)
            {
                partial++;
            }
            AssertSame(whole.ReadPixels(), kept.ReadPixels(), $"seed {seed}, step {step}, {change}, areas {string.Join(", ", kept.Compositor.LastChangedAreas.Select(area => $"{area.X},{area.Y} {area.Width}x{area.Height}"))}, items {string.Join("; ", items.Select(i => $"{i.Kind} {i.Position} {i.Extent:0} t{i.Thickness:0.0}"))}");
        }
        // An effect counts as changed in every compiled frame, and this one covers the window.
        Assert.True(effects || partial > 30, $"Only {partial} of 60 frames were drawn in part.");
    }

    [Fact]
    public void AFrameWithoutChangesDrawsNothing()
    {
        using var window = NewWindow([new Item(1, new Vector2(20, 20), 40, Vector4.One, 2)]);
        Assert.Null(window.Compositor.LastChangedArea);
        window.Render();
        Assert.True(window.Compositor.LastChangedArea is { IsEmpty: true });
    }

    [Fact]
    public void ASmallChangeDrawsOnlyItsTiles()
    {
        List<Item> items = [new Item(0, new Vector2(0, 0), 300, new Vector4(0, 0, 1, 1), 1), new Item(0, new Vector2(100, 100), 10, Vector4.One, 1)];
        using var window = NewWindow(items);
        items[1] = items[1] with { Color = new Vector4(1, 0, 0, 1) };
        window.Content = new Drawing(items, null);
        window.Render();
        Assert.Equal(new ChangedPixelArea(96, 96, 32, 32), window.Compositor.LastChangedArea);
    }

    [Fact]
    public void ALargeWindowWithManyBackgroundsIsStillDrawnInPart()
    {
        const uint Large = 1600;
        List<Item> items = Enumerable.Range(0, 900).Select(i => new Item(0, Vector2.Zero, Large, new Vector4(i / 900f, 0, 1, 1), 1)).ToList();
        items.Add(new Item(0, new Vector2(1000, 1000), 10, Vector4.One, 1));
        using var window = new HeadlessWindow(Large, Large, s_oneSample) { Content = new Drawing(items, null) };
        window.Compositor.DrawChangedAreaOnly = true;
        window.Render();
        items[^1] = items[^1] with { Color = new Vector4(1, 0, 0, 1) };
        window.Content = new Drawing(items, null);
        window.Render();
        Assert.Equal(new ChangedPixelArea(992, 992, 32, 32), window.Compositor.LastChangedArea);
    }

    [Fact]
    public void AShapeThatComesDoesNotChangeTheIconsDrawnAfterIt()
    {
        // The triangles of a tab name a record in the list of gradient stops, which moves with every such shape before it.
        var added = new Item(TabKind, new Vector2(105, 200), 12, Vector4.One, 1);
        Item[] icons = [
            new Item(11, new Vector2(10, 10), 20, Vector4.One, 0),
            new Item(12, new Vector2(200, 10), 20, Vector4.One, 0),
            new Item(TabKind, new Vector2(260, 10), 20, Vector4.One, 0)];
        using var window = NewWindow([.. icons]);
        window.Content = new Drawing([added, .. icons], null);
        window.Render();
        Assert.Equal(new ChangedPixelArea(96, 192, 32, 32), window.Compositor.LastChangedArea);
    }

    [Fact]
    public void ChangesFarApartAreDrawnEachForItself()
    {
        List<Item> items = [
            new Item(0, new Vector2(0, 0), 300, new Vector4(0, 0, 1, 0.5f), 1),
            new Item(0, new Vector2(10, 10), 10, Vector4.One, 1),
            new Item(0, new Vector2(300, 300), 10, Vector4.One, 1)];
        using var window = NewWindow(items);
        items[1] = items[1] with { Color = new Vector4(1, 0, 0, 1) };
        items[2] = items[2] with { Color = new Vector4(0, 1, 0, 1) };
        window.Content = new Drawing(items, null);
        window.Render();
        Assert.Equal(
            [new ChangedPixelArea(0, 0, 32, 32), new ChangedPixelArea(288, 288, 32, 32)],
            window.Compositor.LastChangedAreas);
        using var whole = NewWindow([]);
        whole.Compositor.DrawChangedAreaOnly = false;
        whole.Content = new Drawing(items, null);
        whole.Render();
        AssertSame(whole.ReadPixels(), window.ReadPixels(), "two areas");
    }

    [Fact]
    public void TwoShapesThatChangePlacesInTheOrderAreDrawnAgain()
    {
        List<Item> items = [
            new Item(0, new Vector2(40, 40), 30, new Vector4(1, 0, 0, 1), 1),
            new Item(0, new Vector2(50, 50), 30, new Vector4(0, 1, 0, 1), 1)];
        using var window = NewWindow(items);
        items.Reverse();
        window.Content = new Drawing(items, null);
        window.Render();
        Assert.True(window.Compositor.LastChangedArea is { IsEmpty: false });
        byte[] pixels = window.ReadPixels();
        int middle = (int)(60 * Size + 60) * 4;
        Assert.Equal((255, 0), (pixels[middle], pixels[middle + 1]));
    }

    [Fact]
    public void AForgottenTargetAndAnotherClearColorAreDrawnWhole()
    {
        using var window = NewWindow([new Item(1, new Vector2(20, 20), 40, Vector4.One, 2)]);
        window.Compositor.ForgetChangedArea();
        window.Render();
        Assert.Null(window.Compositor.LastChangedArea);
        window.Compositor.ClearColor = new Vector4(1, 0, 0, 1);
        window.Render();
        Assert.Null(window.Compositor.LastChangedArea);
        window.Render();
        Assert.True(window.Compositor.LastChangedArea is { IsEmpty: true });
    }

    [Fact]
    public void RoundedClipsOutliveACachedLayerOfTheSameFrame()
    {
        using var kept = new HeadlessWindow(Size, Size, s_oneSample);
        using var whole = new HeadlessWindow(Size, Size, s_oneSample);
        kept.Compositor.DrawChangedAreaOnly = true;
        kept.Content = new RoundedClips(hasLayer: true);
        whole.Content = new RoundedClips(hasLayer: false);
        whole.Render();
        byte[] expected = whole.ReadPixels();
        // The second and third frame replay the commands of the first, after its released bind groups are gone.
        for (int frame = 1; frame <= 3; frame++)
        {
            kept.Render();
            AssertSame(expected, kept.ReadPixels(), $"frame {frame}");
        }
        Assert.True(kept.Compositor.Metrics.SceneCacheHit);
        Assert.True(kept.Compositor.Metrics.AnalyticMaskBindGroupCount >= 13, "A bind group of the scene was released.");
    }

    [Fact]
    public void FourSamplesAreAlwaysDrawnWhole()
    {
        using var window = new HeadlessWindow(Size, Size, s_oneSample with { PrimarySampleCount = 4 });
        window.Compositor.DrawChangedAreaOnly = true;
        window.Content = new Drawing([new Item(1, new Vector2(20, 20), 40, Vector4.One, 2)], null);
        window.Render();
        window.Render();
        Assert.Null(window.Compositor.LastChangedArea);
    }

    private static HeadlessWindow NewWindow(List<Item> items)
    {
        var window = new HeadlessWindow(Size, Size, s_oneSample);
        window.Compositor.DrawChangedAreaOnly = true;
        window.Content = new Drawing(items, null);
        window.Render();
        return window;
    }

    private static void AssertSame(byte[] expected, byte[] actual, string context)
    {
        if (expected.AsSpan().SequenceEqual(actual))
        {
            return;
        }
        // The first vertex of a curve is a number the shader interpolates, so the edge of an unchanged curve may differ
        // by a rounding when shapes before it come or go.
        const int Rounding = 2;
        int first = expected.AsSpan().CommonPrefixLength(actual) / 4;
        int count = 0;
        int largest = 0;
        for (int index = 0; index < expected.Length; index++)
        {
            largest = Math.Max(largest, Math.Abs(expected[index] - actual[index]));
        }
        if (largest <= Rounding)
        {
            return;
        }
        for (int index = 0; index < expected.Length; index += 4)
        {
            count += expected.AsSpan(index, 4).SequenceEqual(actual.AsSpan(index, 4)) ? 0 : 1;
        }
        Assert.Fail($"{context}: {count} pixels differ by up to {largest}, the first at {first % Size},{first / Size}.");
    }

    private sealed record Item(int Kind, Vector2 Position, float Extent, Vector4 Color, float Thickness, float Opacity = 1);

    private const int EffectKind = 17;
    private const int TabKind = 18;

    private static Item NewItem(Random random) => new(
        random.Next(EffectKind),
        new Vector2(random.NextSingle() * 260, random.NextSingle() * 260),
        10 + random.NextSingle() * 60,
        new Vector4(random.NextSingle(), random.NextSingle(), random.NextSingle(), 0.4f + random.NextSingle() * 0.6f),
        random.Next(4) == 0 ? Pen.HairlineThickness : 1 + random.NextSingle() * 9,
        random.Next(3) == 0 ? 0.5f : 1);

    private static string Change(Random random, List<Item> items, SharedImage texture)
    {
        int index = random.Next(items.Count);
        switch (random.Next(8))
        {
            case 0:
                items.Insert(index, NewItem(random));
                return "insert";
            case 1 when items.Count > 8:
                Item removed = items[index];
                items.RemoveAt(index);
                return $"remove of {removed}";
            case 2:
                (items[0], items[index]) = (items[index], items[0]);
                return "reorder";
            case 3:
                items[index] = items[index] with { Color = new Vector4(random.NextSingle(), 0.5f, 0.5f, 1) };
                return $"color of kind {items[index].Kind}";
            case 4:
                texture.Write((byte)random.Next(256));
                return "image content";
            case 5:
                return "nothing";
            default:
                items[index] = items[index] with { Position = items[index].Position + new Vector2(random.NextSingle() * 8 - 4, random.NextSingle() * 8 - 4) };
                return $"move of kind {items[index].Kind}";
        }
    }

    /// <summary>One image on the device of each window: written with the same content.</summary>
    private sealed class SharedImage : IDisposable
    {
        public SharedImage(HeadlessWindow first, HeadlessWindow second)
        {
            First = New(first);
            Second = New(second);
            Write(80);
        }

        public GpuTexture First { get; }
        public GpuTexture Second { get; }

        private static GpuTexture New(HeadlessWindow window) => new(
            window.Context, 4, 4, TextureFormat.Rgba8Unorm, TextureUsage.TextureBinding | TextureUsage.CopyDst, "Changed area test image");

        public void Write(byte value)
        {
            byte[] pixels = Enumerable.Range(0, 64).Select(index => index % 4 == 3 ? (byte)255 : (byte)(value + index)).ToArray();
            First.WritePixels<byte>(pixels);
            Second.WritePixels<byte>(pixels);
        }

        public void Dispose()
        {
            First.Dispose();
            Second.Dispose();
        }
    }

    /// <summary>Twelve rounded clips, then a layer that draws nothing, then one more clip.</summary>
    private sealed class RoundedClips : FrameworkElement
    {
        public RoundedClips(bool hasLayer)
        {
            AddChild(new Clips(0, 12));
            if (hasLayer)
            {
                AddChild(new FrameworkElement { Width = 20, Height = 20, CacheAsLayer = true });
            }
            AddChild(new Clips(12, 1));
        }

        private sealed class Clips(int first, int count) : FrameworkElement
        {
            public override void OnRender(DrawingContext context)
            {
                for (int index = first; index < first + count; index++)
                {
                    var rect = new Rect(20 + index % 4 * 40, 20 + index / 4 * 40, 30, 30);
                    context.PushGeometryClip(PrimitivePathGeometry.CreateRoundedRectangle(rect.X, rect.Y, rect.Width, rect.Height, 8, 8));
                    context.DrawRectangle(new SolidColorBrush(new Vector4(1, 0.05f * index, 0, 1)), null, rect);
                    context.PopGeometryClip();
                }
            }
        }
    }

    private sealed class Drawing : FrameworkElement
    {
        private readonly List<Item> _items;
        private readonly GpuTexture? _texture;

        public Drawing(List<Item> items, GpuTexture? texture)
        {
            _items = [.. items.Where(item => item.Kind != EffectKind)];
            _texture = texture;
            foreach (Item item in items.Where(item => item.Kind == EffectKind))
            {
                AddChild(new Drawing([item with { Kind = 1 }], texture)
                {
                    Effect = new BlurEffect { BlurRadius = 4 }
                });
            }
        }

        public override void OnRender(DrawingContext context)
        {
            foreach (Item item in _items)
            {
                Draw(context, item);
            }
        }

        private void Draw(DrawingContext context, Item item)
        {
            var brush = new SolidColorBrush(item.Color) { Opacity = item.Opacity };
            var pen = new Pen(brush, item.Thickness);
            Vector2 p = item.Position;
            float e = item.Extent;
            var rect = new Rect(p.X, p.Y, e, e * 0.7f);
            switch (item.Kind)
            {
                case 0: context.DrawRectangle(brush, null, rect); break;
                case 1: context.DrawRoundedRectangle(brush, pen, rect, 6); break;
                case 2: context.DrawEllipse(brush, pen, p + new Vector2(e / 2), e / 2, e / 3); break;
                case 3: context.DrawLine(pen, p, p + new Vector2(e, e * 0.3f)); break;
                case 4: context.DrawQuadraticBezier(pen, p, p + new Vector2(e, 0), p + new Vector2(e, e)); break;
                case 5: context.DrawCubicBezier(pen, p, p + new Vector2(e, 0), p + new Vector2(0, e), p + new Vector2(e, e)); break;
                case 6: context.DrawPolyline(pen, [p, p + new Vector2(e, e * 0.2f), p + new Vector2(0, e * 0.4f), p + new Vector2(e, e)]); break;
                case 7:
                    context.DrawRectangle(new LinearGradientBrush(new Vector2(rect.X, rect.Y), new Vector2(rect.X + e, rect.Y),
                        [new GradientStop(item.Color, 0), new GradientStop(Vector4.One, 1)]), null, rect);
                    break;
                case 8:
                    context.DrawRectangle(new LinearGradientBrush(new Vector2(rect.X, rect.Y), new Vector2(rect.X + e, rect.Y),
                        [.. Enumerable.Range(0, 12).Select(index => new GradientStop(item.Color * (index % 2 == 0 ? 1 : 0.5f), index / 11f))]), null, rect);
                    break;
                case 9:
                case 10:
                    context.DrawText("Changed " + (int)e, InterFontFamily.Regular, 8 + e / 5, brush, p, isItalic: item.Kind == 10);
                    break;
                case 11: context.DrawPath(brush, item.Thickness > 0 ? pen : null, Path($"M {p.X} {p.Y} L {p.X + e} {p.Y + e} L {p.X} {p.Y + e} Z")); break;
                case TabKind: // a tab: only its upper corners are round
                    context.DrawPath(brush, null, Path($"M 4 0 L {e - 4} 0 A 4 4 0 0 1 {e} 4 L {e} {e} L 0 {e} L 0 4 A 4 4 0 0 1 4 0 Z"), Matrix4x4.CreateTranslation(p.X, p.Y, 0));
                    break;
                case 12: context.DrawPath(brush, null, Path($"M {p.X} {p.Y} C {p.X + e} {p.Y} {p.X} {p.Y + e} {p.X + e} {p.Y + e} Z")); break;
                case 13:
                    context.PushClip(new Rect(p.X, p.Y, e / 2, e / 2));
                    context.DrawEllipse(brush, null, p + new Vector2(e / 2), e / 2, e / 2);
                    context.PopClip();
                    break;
                case 14:
                    if (_texture != null)
                    {
                        context.DrawTexture(_texture, rect);
                    }
                    break;
                case 15:
                    pen.DashArray = [2, 1];
                    pen.StartLineCap = pen.EndLineCap = PenLineCap.Round;
                    context.DrawLine(pen, p, p + new Vector2(e, e));
                    break;
                case 16:
                    context.PushGeometryClip(Path($"M {p.X} {p.Y} L {p.X + e} {p.Y} L {p.X} {p.Y + e} Z"));
                    context.DrawRectangle(brush, null, rect);
                    context.PopGeometryClip();
                    break;
            }
        }

        private static PathGeometry Path(FormattableString data) => PathGeometry.Parse(FormattableString.Invariant(data));
    }
}
