using System.Numerics;
using ProGPU.Fonts.Inter;
using ProGPU.Scene;
using ProGPU.Tests.Headless;
using ProGPU.Text;
using ProGPU.Vector;
using Xunit;

namespace ProGPU.Tests;

public sealed class DirectWriteTextRenderTests
{
    // Black text of a partly covered pixel is darker with DirectWrite's correction than white text is light, so the
    // two are no mirror images; the original transfer draws both alike. The expected values are the published formula.
    [Theory]
    [InlineData(0f)]
    [InlineData(1f)]
    public void GrayscaleCoverageIsCorrectedForTheColorOfTheText(float ink)
    {
        using var window = new HeadlessWindow(32, 32, CompositorOptions.Default with { EnableGpuHitTesting = false });
        window.Compositor.ClearColor = new Vector4(1f - ink, 1f - ink, 1f - ink, 1f);
        window.Compositor.Atlas.MaskProvider = new HalfCoverage();
        window.Content = new Glyph(new Vector4(ink, ink, ink, 1f));

        window.Render();

        byte[] pixels = window.ReadPixels();
        int center = (16 * 32 + 12) * 4;
        int alpha = ink == 0f ? 255 - pixels[center] : pixels[center];
        Assert.InRange(alpha, ink == 0f ? 116 : 174, ink == 0f ? 120 : 178);
    }

    [Fact]
    public void DirectWriteDrawsTheGlyphOnWindowsOnly()
    {
        using var provider = new DirectWriteGlyphMaskProvider();
        TtfFont font = InterFontFamily.Regular;
        var coverage = new byte[24 * 24];
        var request = new GlyphMaskRequest(font, font.GetGlyphIndex('H'), 16f, 0f, -4, -18, 24, 24);

        bool drawn = provider.TryRasterize(request, coverage);

        Assert.Equal(DirectWriteGlyphMaskProvider.IsSupported, provider.CanRasterize(font, request.GlyphIndex, 16f));
        Assert.Equal(DirectWriteGlyphMaskProvider.IsSupported, drawn);
        Assert.Equal(drawn, coverage.Max() > 200);
    }

    // Coverage is full for red, half for green and none for blue: each color has an alpha of its own. The half is the
    // published formula with ClearType's contrast.
    [Fact]
    public void ClearTypeCoversEveryColorByItself()
    {
        byte[] pixel = DrawClearType(TextRenderingMode.Auto, Vector4.One, new HalfCoverage { ClearType = true });

        Assert.Equal(0, pixel[0]);
        Assert.InRange(pixel[1], 152, 156);
        Assert.Equal(255, pixel[2]);
        Assert.Equal(255, pixel[3]);
    }

    [Theory]
    [InlineData(TextRenderingMode.Grayscale, 1f, true)]
    [InlineData(TextRenderingMode.Auto, 1f, false)]
    [InlineData(TextRenderingMode.Auto, 0f, true)]
    [InlineData(TextRenderingMode.ClearType, 0f, true)]
    public void TextIsGrayscaleWhenAskedForOrWithoutAnOpaqueBackground(TextRenderingMode mode, float backgroundAlpha, bool byDefault)
    {
        byte[] pixel = DrawClearType(mode, new Vector4(backgroundAlpha), new HalfCoverage { ClearType = byDefault });

        int alpha = backgroundAlpha == 0f ? pixel[3] : 255 - pixel[0];
        Assert.InRange(alpha, 116, 120);
        Assert.Equal(pixel[0], pixel[1]);
        Assert.Equal(pixel[0], pixel[2]);
    }

    [Fact]
    public void AnotherProviderRedrawsTheSameScene()
    {
        using var window = new HeadlessWindow(32, 32, CompositorOptions.Default with { EnableGpuHitTesting = false });
        window.Compositor.ClearColor = Vector4.One;
        window.Content = new Glyph(new Vector4(0f, 0f, 0f, 1f), TextRenderingMode.Auto);
        var pictures = new List<byte[]>();
        foreach (IGlyphMaskProvider? provider in new IGlyphMaskProvider?[] { new HalfCoverage { ClearType = true }, new HalfCoverage(), null, new HalfCoverage { ClearType = true } })
        {
            window.Compositor.Atlas.MaskProvider = provider;
            window.Render();
            pictures.Add(window.ReadPixels());
        }

        Assert.Equal(pictures[0], pictures[3]);
        Assert.NotEqual(pictures[0], pictures[1]);
        Assert.NotEqual(pictures[1], pictures[2]);
    }

    private static byte[] DrawClearType(TextRenderingMode mode, Vector4 background, IGlyphMaskProvider provider)
    {
        using var window = new HeadlessWindow(32, 32, CompositorOptions.Default with { EnableGpuHitTesting = false });
        window.Compositor.ClearColor = background;
        window.Compositor.Atlas.MaskProvider = provider;
        window.Content = new Glyph(new Vector4(0f, 0f, 0f, 1f), mode);
        window.Render();
        return window.ReadPixels().AsSpan((16 * 32 + 12) * 4, 4).ToArray();
    }

    private sealed class HalfCoverage : IGlyphMaskProvider
    {
        public bool ClearType { get; init; }
        public bool SupportsClearType => true;
        public bool ClearTypeByDefault => ClearType;
        public bool TryRasterizeClearType(TtfFont font, ushort glyphIndex, float pixelSize, float subpixelX, out ClearTypeGlyphMask mask)
        {
            var rgba = new byte[20 * 20 * 4];
            for (int i = 0; i < rgba.Length; i += 4) (rgba[i], rgba[i + 1], rgba[i + 3]) = (255, 128, 255);
            mask = new ClearTypeGlyphMask(-2, -16, 20, 20, rgba);
            return true;
        }

        public GlyphMaskEncoding Encoding => GlyphMaskEncoding.DirectWriteGrayscale;
        public bool CanRasterize(TtfFont font, ushort glyphIndex, float pixelSize) => true;
        public bool TryRasterize(in GlyphMaskRequest request, Span<byte> coverage)
        {
            coverage.Fill(128);
            return true;
        }
    }

    private sealed class Glyph(Vector4 color, TextRenderingMode mode = TextRenderingMode.Grayscale) : Microsoft.UI.Xaml.FrameworkElement
    {
        public override void OnRender(DrawingContext context) =>
            context.DrawGlyphRun([InterFontFamily.Regular.GetGlyphIndex('H')], [Vector2.Zero], InterFontFamily.Regular,
                16f, new SolidColorBrush(color), new Vector2(6f, 22f), textRenderingMode: mode);
    }
}
