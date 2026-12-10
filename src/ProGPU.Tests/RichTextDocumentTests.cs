using ProGPU.RichText;
using Xunit;

namespace ProGPU.Tests;

public sealed class RichTextDocumentTests
{
    private static readonly RichTextFormat Bold = new() { IsBold = true };
    private static readonly RichTextFormat Plain = new();

    [Fact]
    public void NewDocumentIsOneEmptyParagraph()
    {
        var document = new RichTextDocument();
        Assert.Equal("", document.Text);
        Assert.Equal(1, document.ParagraphCount);
        Assert.Equal(0, document.FindParagraph(5));
    }

    [Fact]
    public void LineEndingsBecomeParagraphs()
    {
        var document = new RichTextDocument();
        Assert.Equal(6, document.Replace(0, 0, "a\r\nb\rc\n"));
        Assert.Equal("a\nb\nc\n", document.Text);
        Assert.Equal([0, 2, 4, 6], Enumerable.Range(0, 4).Select(document.GetParagraphStart));
        Assert.Equal([0, 0, 1, 1, 2, 2, 3], Enumerable.Range(0, 7).Select(document.FindParagraph));
    }

    [Fact]
    public void RandomEditsMatchAPlainTextModelAndUndoCompletely()
    {
        var random = new Random(7);
        var document = new RichTextDocument();
        document.History.Limit = int.MaxValue;
        string text = "";
        var states = new List<string> { Describe(document) };
        for (int step = 0; step < 400; step++)
        {
            int start = random.Next(text.Length + 1), length = random.Next(Math.Min(6, text.Length - start) + 1);
            switch (random.Next(4))
            {
                case 0:
                    document.SetFormat(start, length, format => format with { FontSize = step + 1 });
                    break;
                case 1:
                    document.SetParagraphFormat(start, length, format => format.LeftIndent = step);
                    break;
                default:
                    string inserted = string.Concat(Enumerable.Range(0, random.Next(5)).Select(_ => "ab\n"[random.Next(3)]));
                    document.Replace(start, length, inserted);
                    text = text[..start] + inserted + text[(start + length)..];
                    break;
            }
            document.History.BreakTyping();
            Assert.Equal(text, document.Text);
            Assert.Equal(text.Length, document.Length);
            Assert.Equal(text.Split('\n').Length, document.ParagraphCount);
            Assert.Equal(text, string.Concat(document.GetRuns(0, document.Length).Select(run => run.Text)));
            string state = Describe(document);
            if (state != states[^1]) states.Add(state);
        }

        string final = Describe(document);
        string last = final;
        while (document.History.CanUndo)
        {
            document.History.Undo();
            string state = Describe(document);
            if (state == last) continue;
            states.RemoveAt(states.Count - 1);
            Assert.Equal(states[^1], state);
            last = state;
        }
        Assert.Single(states);
        while (document.History.CanRedo) document.History.Redo();
        Assert.Equal(final, Describe(document));
    }

    [Fact]
    public void FormattingSplitsRunsAndReportsMixedValues()
    {
        var document = new RichTextDocument();
        document.Replace(0, 0, "one two");
        document.SetFormat(4, 3, _ => Bold);
        Assert.Equal([new RichTextRun("one ", Plain), new RichTextRun("two", Bold)], document.GetRuns(0, 7));
        Assert.True(document.TryGetUniform(4, 3, format => format.IsBold, out bool bold) && bold);
        Assert.False(document.TryGetUniform(0, 7, format => format.IsBold, out _));
        // Typing continues the text before the caret.
        Assert.False(document.GetInsertionFormat(4).IsBold);
        Assert.True(document.GetInsertionFormat(7).IsBold);
    }

    [Fact]
    public void ParagraphFormatsAreCopiesAndFollowTheirText()
    {
        var document = new RichTextDocument();
        document.Replace(0, 0, "a\nb\nc");
        document.SetParagraphFormat(2, 1, format => format.Alignment = RichTextAlignment.Center);
        document.GetParagraph(1).Format.Alignment = RichTextAlignment.Right;
        Assert.Equal(RichTextAlignment.Center, document.GetParagraph(1).Format.Alignment);

        // Enter at the end of a paragraph repeats its format.
        document.Replace(3, 0, "\n");
        Assert.Equal(RichTextAlignment.Center, document.GetParagraph(2).Format.Alignment);
        // Joining keeps the format of the text in front.
        document.Replace(1, 1, "");
        Assert.Equal("ab\n\nc", document.Text);
        Assert.Equal(RichTextAlignment.Undefined, document.GetParagraph(0).Format.Alignment);
        // Removing a whole paragraph leaves the next one as it was.
        document.Replace(0, 3, "");
        Assert.Equal(RichTextAlignment.Center, document.GetParagraph(0).Format.Alignment);
    }

    [Fact]
    public void InsertedContentKeepsItsWholeParagraphs()
    {
        var source = new RichTextDocument();
        source.Replace(0, 0, "x\ny");
        source.SetParagraphFormat(0, 3, format => format.LeftIndent = 20);
        var target = new RichTextDocument();
        target.Replace(0, 0, "ab");
        target.Replace(1, 0, source.GetContent(0, 3));
        Assert.Equal("ax\nyb", target.Text);
        Assert.Equal([0f, 0f], Indents(target));

        target.Load(source.GetContent(0, 3));
        Assert.Equal([20f, 20f], Indents(target));
        Assert.False(target.History.CanUndo);
        target.Replace(3, 0, "\n");
        target.Replace(4, 0, source.GetContent(0, 2));
        Assert.Equal("x\ny\nx\n", target.Text);
        Assert.Equal([20f, 20f, 20f, 20f], Indents(target));
    }

    [Fact]
    public void TypingUndoesAsOneStepUntilItMoves()
    {
        var document = new RichTextDocument();
        foreach (char character in "abc") document.Replace(document.Length, 0, character.ToString());
        document.Replace(0, 0, "x");
        Assert.Equal((0, 0), document.History.Undo());
        Assert.Equal("abc", document.Text);
        Assert.Equal((0, 0), document.History.Undo());
        Assert.Equal("", document.Text);
        Assert.Equal((0, 3), document.History.Redo());
        Assert.Equal("abc", document.Text);
        // New typing must not join the step that redo restored, and it discards the rest.
        document.Replace(3, 0, "d");
        Assert.False(document.History.CanRedo);
        document.History.Undo();
        Assert.Equal("abc", document.Text);
    }

    [Fact]
    public void GroupsUndoTogetherAndTheLimitDropsOldSteps()
    {
        var document = new RichTextDocument();
        document.Replace(0, 0, "abc abc");
        using (document.History.BeginGroup())
        {
            document.Replace(4, 3, "xy");
            using (document.History.BeginGroup()) document.Replace(0, 3, "xy");
            Assert.False(document.History.CanUndo);
        }
        Assert.Equal("xy xy", document.Text);
        document.History.Undo();
        Assert.Equal("abc abc", document.Text);

        document.History.Clear();
        document.History.Limit = 2;
        for (int index = 0; index < 4; index++) document.Replace(0, 0, "new ");
        while (document.History.CanUndo) document.History.Undo();
        Assert.Equal("new new abc abc", document.Text);
    }

    [Fact]
    public void RtfRoundTripKeepsTextAndFormats()
    {
        var document = new RichTextDocument(new RichTextFormat { FontFamily = "Probe" });
        document.Replace(0, 0, "<a>\n\tb 中\U0001F600\n");
        document.SetFormat(1, 1, format => format with { IsBold = true, Foreground = 0xFF0000FF });
        document.SetParagraphFormat(4, 1, format => format.Alignment = RichTextAlignment.Right);
        RichTextContent content = document.GetContent(0, document.Length);

        var copy = new RichTextDocument();
        copy.Load(RtfCodec.Decode(RtfCodec.Encode(content.Runs, content.Paragraphs), RichTextFormat.Default));
        Assert.Equal(document.Text, copy.Text);
        Assert.True(copy.GetFormatAt(1).IsBold);
        Assert.Equal(0xFF0000FF, copy.GetFormatAt(1).Foreground);
        Assert.Equal("Probe", copy.GetFormatAt(0).FontFamily);
        Assert.Equal(RichTextAlignment.Right, copy.GetParagraph(1).Format.Alignment);
    }

    [Fact]
    public void LineBreakInsideAParagraphDoesNotRepeatItsMarker()
    {
        var document = new RichTextDocument();
        document.Load(new RichTextContent
        {
            Runs = [new RichTextRun("a\nb\nc", Plain)],
            Paragraphs =
            [
                new RichTextParagraph(0, 3, new RichParagraphFormat { ListType = RichTextMarker.Bullet, LeftIndent = 18 }),
                new RichTextParagraph(4, 1, new RichParagraphFormat { ListType = RichTextMarker.Bullet })
            ]
        });
        Assert.Equal([RichTextMarker.Bullet, RichTextMarker.None, RichTextMarker.Bullet],
            Enumerable.Range(0, 3).Select(index => document.GetParagraph(index).Format.ListType));
        Assert.Equal(18, document.GetParagraph(1).Format.LeftIndent);
    }

    private static float[] Indents(RichTextDocument document) =>
        [.. Enumerable.Range(0, document.ParagraphCount).Select(index => document.GetParagraph(index).Format.LeftIndent)];

    private static string Describe(RichTextDocument document) =>
        string.Join("|", document.GetRuns(0, document.Length).Select(run => $"{run.Text}:{run.Format.FontSize}")) + "/" +
        string.Join(",", Indents(document)) + "/" + document.GetFormatAt(document.Length).FontSize;

    [Theory]
    [InlineData(@"{\rtf1\ansi\ansicpg936 \'d6\'d0\'ce\'c4}", "\u4E2D\u6587")]
    [InlineData(@"{\rtf1\ansi\ansicpg936 a\'81@b}", "a\u4E02b")]
    [InlineData(@"{\rtf1\ansi\ansicpg936 a\'81\}b}", "a\u4E87b")]
    [InlineData(@"{\rtf1\ansi\ansicpg936\uc2\u20013\'d6\'d0!}", "\u4E2D!")]
    [InlineData(@"{\rtf1\ansi\ansicpg1252{\fonttbl{\f0\fcharset0 A;}{\f1\fcharset204 B;}}\'e9\f1\'e9\f0\'80}", "\u00E9\u0439\u20AC")]
    [InlineData(@"{\rtf1\ansi\ansicpg99999 \'e9}", "\u00E9")]
    [InlineData(@"{\rtf1\ansi\ansicpg936 a\'d6\par b}", "a\nb")]
    public void RtfBytesUseTheCodePageOfTheirFont(string rtf, string expected) =>
        Assert.Equal(expected, string.Concat(RtfCodec.Decode(rtf, RichTextFormat.Default).Runs.Select(run => run.Text)));

    [Fact]
    public void RtfFontNamesSkipTheirMetadataAndDecodeTheirCharset()
    {
        RichTextContent content = RtfCodec.Decode(
            @"{\rtf1\deff0{\fonttbl{\f0\froman\fcharset0{\*\panose 02020603050405020304}Times New Roman{\*\falt Other};}" +
            @"{\f1\fnil\fcharset134 \'cb\'ce\'cc\'e5;}{\f2 \u23435?\u20307?;}}a\f1 b\f2\b c}", RichTextFormat.Default);

        Assert.Equal(["Times New Roman", "\u5B8B\u4F53", "\u5B8B\u4F53"], content.Runs.Select(run => run.Format.FontFamily));
    }

    [Fact]
    public void HistoryStepsKeepTheLabelTheyWereRecordedUnder()
    {
        var document = new RichTextDocument();
        document.History.Label = "type";
        document.Replace(0, 0, "a");
        document.Replace(1, 0, "b");
        document.History.Label = "paste";
        document.Replace(2, 0, "c");

        Assert.Equal("paste", document.History.UndoLabel);
        document.History.Undo();
        Assert.Equal(("ab", "type", "paste"), (document.Text, document.History.UndoLabel, document.History.RedoLabel));
        document.History.Undo();
        Assert.Equal(("", null, "type"), (document.Text, document.History.UndoLabel, document.History.RedoLabel));
    }
}
