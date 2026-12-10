using System.Runtime.InteropServices;
using ProGPU.Backend.Native;
using ProGPU.Fonts.Inter;
using ProGPU.Fonts.Noto;
using ProGPU.RichText;
using ProGPU.RichText.Native;
using ProGPU.Text;
using Xunit;

namespace ProGPU.Tests;

/// <summary>Rich paragraphs through the real native text engine.</summary>
public sealed class NativeRichParagraphFormatterTests : IDisposable
{
    private sealed class NativeFactAttribute : FactAttribute
    {
        public NativeFactAttribute()
        {
            if (!NativeLibrary.TryLoad("progpu_native", typeof(NativeTextShapingContext).Assembly, null, out _))
                Skip = "Requires the progpu_native library on the library path.";
        }
    }

    private static readonly TtfFont Regular = InterFontFamily.Regular;
    private static readonly TtfFont BoldFont = InterFontFamily.Bold;
    private static readonly RichTextFormat Plain = new() { FontSize = 16 };

    private readonly NativeRichParagraphFormatter _formatter = new(new Resolver());
    private readonly RichTextDocument _document = new(Plain);

    public void Dispose() => _formatter.Dispose();

    [NativeFact]
    public void MixedSizesShareOneBaseline()
    {
        NativeRichParagraph paragraph = Format(
            [new("small ", Plain), new("large", Plain with { FontSize = 32, IsBold = true })], 1000);
        RichTextLine line = Assert.Single(paragraph.Lines);
        Assert.Equal(LineHeight(Regular, 32), line.Height, 2);
        Assert.Equal(2, paragraph.GlyphRuns.Count);
        Assert.Same(Regular, paragraph.GlyphRuns[0].Face.Font);
        Assert.Same(BoldFont, paragraph.GlyphRuns[1].Face.Font);
        Assert.Equal(line.Baseline, paragraph.GlyphRuns[0].Baseline, 3);
        Assert.Equal(line.Baseline, paragraph.GlyphRuns[1].Baseline, 3);
        Assert.Equal(paragraph.GlyphRuns[0].X + paragraph.GlyphRuns[0].Width, paragraph.GlyphRuns[1].X, 2);
    }

    [NativeFact]
    public void EmptyParagraphHasTheHeightOfItsFormat()
    {
        NativeRichParagraph paragraph = Format([], 100, new RichParagraphFormat { Alignment = RichTextAlignment.Center });
        RichTextLine line = Assert.Single(paragraph.Lines);
        Assert.Equal(LineHeight(Regular, 16), line.Height, 2);
        Assert.Equal(50, paragraph.GetCaretX(0, default));
        Assert.Equal(default, paragraph.HitTest(0, 30));
    }

    [NativeFact]
    public void FirstLineIndentChangesOnlyTheFirstLine()
    {
        const string Text = "alpha beta gamma delta epsilon zeta eta theta iota kappa";
        foreach (float first in new[] { 40f, -20f })
        {
            NativeRichParagraph paragraph = Format([new(Text, Plain)], 160,
                new RichParagraphFormat { LeftIndent = 30, FirstLineIndent = first, RightIndent = 10 });
            Assert.True(paragraph.Lines.Count > 2);
            Assert.Equal(30 + first, paragraph.Lines[0].Left);
            Assert.All(paragraph.Lines.Skip(1), line => Assert.Equal(30, line.Left));
            Assert.Equal(0, paragraph.Lines[0].Start);
            Assert.Equal(Text.Length, paragraph.Lines[^1].End);
            for (int index = 1; index < paragraph.Lines.Count; index++)
            {
                Assert.Equal(paragraph.Lines[index - 1].End, paragraph.Lines[index].Start);
                Assert.Equal(paragraph.Lines[index - 1].Top + paragraph.Lines[index - 1].Height, paragraph.Lines[index].Top, 3);
            }
            Assert.Equal(Text.Count(c => c != ' '),
                paragraph.GlyphRuns.Sum(run => run.GlyphIndices.Count(glyph => glyph != Regular.GetGlyphIndex(' '))));
        }
    }

    [NativeFact]
    public void AlignmentPlacesTextInsideTheIndents()
    {
        float width = Format([new("text", Plain)], 200).Lines[0].Width;
        Assert.Equal(20, Left(RichTextAlignment.Left), 2);
        Assert.Equal(190 - width, Left(RichTextAlignment.Right), 2);
        Assert.Equal(20 + (170 - width) / 2, Left(RichTextAlignment.Center), 2);

        float Left(RichTextAlignment alignment) => Format([new("text", Plain)], 200,
            new RichParagraphFormat { Alignment = alignment, LeftIndent = 20, RightIndent = 10 }).Lines[0].Left;
    }

    [NativeFact]
    public void LineSpacingRulesChangeHeightAndKeepGlyphsOnTheBaseline()
    {
        float natural = LineHeight(Regular, 16);
        foreach ((RichTextLineSpacing rule, float value, float expected) in new[]
        {
            (RichTextLineSpacing.Single, 0f, natural), (RichTextLineSpacing.Double, 0f, natural * 2),
            (RichTextLineSpacing.AtLeast, 40f, 40f), (RichTextLineSpacing.Exactly, 10f, 10f),
            (RichTextLineSpacing.Multiple, 1.2f, natural * 1.2f)
        })
        {
            NativeRichParagraph paragraph = Format([new("alpha beta gamma", Plain)], 60,
                new RichParagraphFormat { LineSpacingRule = rule, LineSpacing = value });
            Assert.True(paragraph.Lines.Count > 1);
            Assert.All(paragraph.Lines, line => Assert.Equal(expected, line.Height, 2));
            Assert.Equal(expected * paragraph.Lines.Count, paragraph.Height, 1);
            Assert.All(paragraph.GlyphRuns, run =>
            {
                Assert.Equal(paragraph.Lines[run.Line].Top + paragraph.Lines[run.Line].Baseline, run.Baseline, 3);
                Assert.All(run.Positions, position => Assert.Equal(run.Baseline, position.Y, 2));
            });
        }
    }

    [NativeFact]
    public void TabStopsAlignText()
    {
        var format = new RichParagraphFormat { LeftIndent = 10 };
        format.Tabs.AddRange([
            new RichTextTabStop(80), new RichTextTabStop(200, RichTextTabAlignment.Right),
            new RichTextTabStop(300, RichTextTabAlignment.Center), new RichTextTabStop(400, RichTextTabAlignment.Decimal)]);
        const string Text = "a\tleft\tright\tcentre\t12.5";
        NativeRichParagraph paragraph = Format([new(Text, Plain)], 1000, format);
        Assert.Equal(80, X(2), 1);
        Assert.Equal(200, X(12), 1);
        Assert.Equal(300, (X(13) + X(19)) / 2, 1);
        Assert.Equal(400, X(22), 1);

        float X(int position) => paragraph.GetCaretX(0, new RichTextCaret(position));
    }

    [NativeFact]
    public void DefaultTabsAndHangingIndentsAreMeasuredFromTheParagraphEdge()
    {
        NativeRichParagraph paragraph = Format([new("\t\ta\tb", Plain)], 1000, new RichParagraphFormat { LeftIndent = 10 });
        Assert.Equal(36, paragraph.GetCaretX(0, new RichTextCaret(1)), 1);
        Assert.Equal(72, paragraph.GetCaretX(0, new RichTextCaret(2)), 1);
        Assert.Equal(108, paragraph.GetCaretX(0, new RichTextCaret(4)), 1);

        paragraph = Format([new("a\tb", Plain)], 1000, new RichParagraphFormat { LeftIndent = 25, FirstLineIndent = -25 });
        Assert.Equal(25, paragraph.GetCaretX(0, new RichTextCaret(2)), 1);
    }

    [NativeFact]
    public void TabsStaySettledWhenLinesWrap()
    {
        string text = string.Join("\t", Enumerable.Range(1, 40).Select(index => new string('x', index % 7 + 1)));
        NativeRichParagraph paragraph = Format([new(text, Plain)], 200);
        Assert.True(paragraph.Lines.Count > 2);
        for (int line = 0; line < paragraph.Lines.Count; line++)
        {
            for (int position = paragraph.Lines[line].Start + 1; position < paragraph.Lines[line].End; position++)
            {
                if (text[position - 1] != '\t') continue;
                float stop = paragraph.GetCaretX(line, new RichTextCaret(position)) / 36;
                Assert.Equal(MathF.Round(stop), stop, 2);
            }
        }
    }

    [NativeFact]
    public void MarkersHangOrPushTheText()
    {
        NativeRichParagraph hanging = Format([new("text", Plain)], 1000,
            new RichParagraphFormat { LeftIndent = 40, FirstLineIndent = -20 }, "•");
        Assert.Equal(40, hanging.Lines[0].Left, 2);
        Assert.Equal(20, hanging.GlyphRuns[0].X, 1);
        Assert.Equal(hanging.GlyphRuns[1].Baseline, hanging.GlyphRuns[0].Baseline, 2);

        NativeRichParagraph wide = Format([new("text", Plain)], 1000, new RichParagraphFormat(), "1234.");
        Assert.True(wide.Lines[0].Left > wide.GlyphRuns[0].Width);
    }

    [NativeFact]
    public void HiddenTextTakesNoSpaceAndScriptsMoveOffTheBaseline()
    {
        NativeRichParagraph shown = Format([new("ab", Plain)], 1000);
        NativeRichParagraph hidden = Format([new("a", Plain), new("xyz", Plain with { IsHidden = true }), new("b", Plain)], 1000);
        Assert.Equal(shown.Width, hidden.Width, 1);
        Assert.Equal(5, hidden.Lines[0].End);
        Assert.True(hidden.TryMoveVisually(0, new RichTextCaret(1), 1, out RichTextCaret moved));
        Assert.Equal(5, moved.Position);

        NativeRichParagraph script = Format([new("x", Plain), new("2", Plain with { IsSuperscript = true })], 1000);
        Assert.True(script.GlyphRuns[1].Baseline < script.GlyphRuns[0].Baseline);
        Assert.True(script.GlyphRuns[1].FontSize < script.GlyphRuns[0].FontSize);
    }

    [NativeFact]
    public void FallbackFacesKeepSurrogatesAndCombiningMarksWhole()
    {
        NativeRichParagraph paragraph = Format([new("a中é\U0001F600b", Plain)], 1000);
        Assert.Contains(paragraph.GlyphRuns, run => !ReferenceEquals(run.Face.Font, Regular));
        var caret = new RichTextCaret(0);
        var positions = new List<int> { 0 };
        while (paragraph.TryMoveVisually(0, caret, 1, out caret)) positions.Add(caret.Position);
        Assert.Equal([0, 1, 2, 4, 6, 7], positions);
    }

    [NativeFact]
    public void RightToLeftParagraphStartsAtTheRight()
    {
        const string Text = "אבג abc";
        NativeRichParagraph paragraph = Format([new(Text, Plain)], 300,
            new RichParagraphFormat { RightToLeft = RichTextToggle.On, LeftIndent = 20 });
        Assert.True(paragraph.IsRightToLeft);
        Assert.Equal(280, paragraph.GetCaretX(0, new RichTextCaret(0)), 1);
        Assert.True(paragraph.GetCaretX(0, new RichTextCaret(2)) < paragraph.GetCaretX(0, new RichTextCaret(1)));
        var rectangles = new List<RichTextRectangle>();
        // Hebrew and the start of the Latin word are apart on screen.
        paragraph.AddSelection(0, 1, 5, rectangles);
        Assert.Equal(2, rectangles.Count);
    }

    [NativeFact]
    public void DocumentCaretsRoundTripAcrossStyledWrappedParagraphs()
    {
        _document.Replace(0, 0, "The quick brown \U0001F600 fox\n\n\tjumps over the lazy dog\nאב mixed גד\n");
        _document.SetFormat(4, 11, format => format with { FontSize = 24, IsBold = true });
        _document.SetParagraphFormat(25, 1, format => format.Alignment = RichTextAlignment.Right);
        using var layout = new RichTextDocumentLayout(_document, _formatter) { Width = 120, Scale = 96f / 72f };
        Assert.True(layout.LineCount > 6);
        for (int line = 1; line < layout.LineCount; line++)
            Assert.Equal(layout.GetLine(line - 1).Top + layout.GetLine(line - 1).Height, layout.GetLine(line).Top, 2);

        for (int position = 0; position <= _document.Length; position++)
        {
            if (position < _document.Length && char.IsLowSurrogate(_document.Text[position])) continue;
            RichTextRectangle bounds = layout.GetCaretBounds(new RichTextCaret(position));
            RichTextCaret hit = layout.HitTest(bounds.X, bounds.Y + bounds.Height / 2);
            Assert.Equal(bounds, layout.GetCaretBounds(hit));
        }

        IReadOnlyList<RichTextRectangle> all = layout.GetSelectionRectangles(0, _document.Length);
        // The empty last paragraph has nothing to select.
        Assert.Equal(layout.LineCount - 1, all.Select(rectangle => rectangle.Y).Distinct().Count());
    }

    [NativeFact]
    public void UnwrappedTextKeepsOneLinePerParagraph()
    {
        _document.Replace(0, 0, new string('\u4E2D', 400) + "\ny");
        using var layout = new RichTextDocumentLayout(_document, _formatter) { Width = 100, WordWrap = false };
        Assert.Equal(2, layout.LineCount);
        Assert.True(layout.ContentWidth > 2000);
        layout.WordWrap = true;
        Assert.InRange(layout.LineCount, 21, 200);
        Assert.InRange(layout.ContentWidth, 50, 100.5f);
    }

    private NativeRichParagraph Format(RichTextRun[] runs, float width, RichParagraphFormat? format = null, string? marker = null) =>
        _formatter.Format(new RichParagraphRequest
        {
            Runs = runs,
            EndFormat = Plain,
            Format = format ?? new RichParagraphFormat(),
            Marker = marker,
            Width = width
        });

    private static float LineHeight(TtfFont font, float size) =>
        (font.Ascender - font.Descender + font.LineGap) * size / font.UnitsPerEm;

    private sealed class Resolver : IRichTextFontResolver
    {
        public RichTextFontFace Resolve(RichTextFormat format) => new(format.IsBold ? BoldFont : Regular);

        public RichTextFontFace? ResolveFallback(RichTextFormat format, RichTextFontFace requested, int codePoint) =>
            NotoFontFamily.Japanese is { } font && font.HasGlyph((uint)codePoint) ? new RichTextFontFace(font) : null;
    }
}
