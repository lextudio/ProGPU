using System.Globalization;
using System.Numerics;
using System.Text;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Documents;
using ProGPU.Vector;
using Xunit;

namespace ProGPU.Tests;

/// <summary>
/// Pins what the WinUI rich-text buffer and RTF codec produce. The expected files were captured before the
/// implementation moved to ProGPU.RichText, so they show that the move changed no output.
/// </summary>
public sealed class RichTextInterchangeCharacterizationTests
{
    private static readonly RichTextStyle DefaultStyle = new(null, 12f, FontName: "Probe Sans");

    [Fact]
    public void EncodeOutputIsUnchanged() => AssertMatches("encode.txt", CreateEncodings());

    [Fact]
    public void DecodeOutputIsUnchanged() => AssertMatches("decode.txt", CreateDecodings());

    [Fact]
    public void BufferEditsAreUnchanged() => AssertMatches("buffer.txt", CreateBufferTrace());

    [Fact]
    public void DecodeKeepsFallbackValuesThatRtfCannotExpress()
    {
        var gradient = new LinearGradientBrush(Vector2.Zero, Vector2.One,
            [new GradientStop(Vector4.One, 0f), new GradientStop(Vector4.Zero, 1f)]);
        RichTextStyle fallback = DefaultStyle with { Foreground = gradient, Kerning = 3f, FontWeight = 350 };

        RichTextSpan[] spans = RichTextRtfCodec.Decode(@"{\rtf1 plain{\colortbl;\red255\green0\blue0;}\cf1 red}", fallback);

        Assert.Same(gradient, spans[0].Style.Foreground);
        Assert.Equal(Vector4.UnitX + Vector4.UnitW, Assert.IsType<SolidColorBrush>(spans[1].Style.Foreground).Color);
        Assert.All(spans, span => Assert.Equal((3f, 350), (span.Style.Kerning, span.Style.FontWeight)));
    }

    [Fact]
    public void RunCanSelectTheCallersFontInsteadOfTheDocumentDefault()
    {
        RichTextSpan[] spans = RichTextRtfCodec.Decode(
            @"{\rtf1\deff1{\fonttbl{\f0 Probe Sans;}{\f1 Other;}}x\f0 y}", DefaultStyle);

        Assert.Equal(["Other", "Probe Sans"], spans.Select(span => span.Style.FontName));
    }

    private static string CreateEncodings()
    {
        var red = new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f));
        var blue = new SolidColorBrush(new Vector4(0f, 0.25f, 1f, 1f));
        var png = new RichTextEmbeddedObject(12, 7, 7, VerticalCharacterAlignment.Baseline, "Al {t}",
            [137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3]);
        RichTextSpan[] spans =
        [
            new("Plain \\ {x}\t中\U0001F600", DefaultStyle),
            new("bold\nnext", DefaultStyle with { IsBold = true, Foreground = red, LanguageTag = "en-US" }),
            new("style", DefaultStyle with
            {
                IsItalic = true, IsUnderline = true, UnderlineType = UnderlineType.Wave, Background = blue,
                IsStrikethrough = true, CharacterSpacing = 1.5f, BaselineOffset = -2f, FontName = "Other",
                FlowDirection = FlowDirection.RightToLeft, IsProtected = true, IsHidden = true
            }),
            new("￼", DefaultStyle with { EmbeddedObject = png }),
            new("link", DefaultStyle with { Link = "https://example.test/a b", IsSuperscript = true, IsAllCaps = true }),
            new("\nA\tB\n", DefaultStyle with { IsSubscript = true, IsSmallCaps = true, IsOutline = true, FontSize = 9.5f }),
            new("end", DefaultStyle)
        ];
        string text = string.Concat(spans.Select(span => span.Text));
        var formats = new RichParagraphFormatState[]
        {
            new()
            {
                Alignment = ParagraphAlignment.Center, FirstLineIndent = 12f, LeftIndent = 18f, RightIndent = 4f,
                SpaceBefore = 3f, SpaceAfter = 6f, LineSpacingRule = LineSpacingRule.Multiple, LineSpacing = 1.25f,
                KeepTogether = FormatEffect.On, KeepWithNext = FormatEffect.On, PageBreakBefore = FormatEffect.On
            },
            new()
            {
                Alignment = ParagraphAlignment.Justify, ListType = MarkerType.LowercaseRoman, ListStart = 4,
                ListLevelIndex = 2, RightToLeft = FormatEffect.On, LineSpacingRule = LineSpacingRule.Exactly,
                LineSpacing = 15f, WidowControl = FormatEffect.Off
            },
            new()
            {
                IsTableRow = true, TableCellRightEdges = [60f, 120f, 180f], TableCellColumnSpans = [2, 1],
                TableCellVerticalMergeFlags = [0, 1], TableCellBackgrounds = [red, null], TableBorderBrush = blue
            },
            new() { Alignment = ParagraphAlignment.Right, ListType = MarkerType.Bullet }
        };
        formats[0].Tabs.Add(new RichTextTab(36f, TabAlignment.Decimal, TabLeader.Dots));
        formats[0].Tabs.Add(new RichTextTab(72f, TabAlignment.Right, TabLeader.Equals));
        var paragraphs = new List<RichTextRtfCodec.ParagraphSpan>();
        int start = 0;
        for (int index = 0; index < formats.Length; index++)
        {
            int end = text.IndexOf('\n', start);
            end = end < 0 ? text.Length : end;
            paragraphs.Add(new RichTextRtfCodec.ParagraphSpan(start, end - start, formats[index])
            {
                IsTableRow = formats[index].IsTableRow,
                TableCellRightEdges = formats[index].TableCellRightEdges
            });
            start = end + 1;
        }

        var builder = new StringBuilder();
        builder.AppendLine("[spans]").AppendLine(RichTextRtfCodec.Encode(spans));
        builder.AppendLine("[paragraphs]").AppendLine(RichTextRtfCodec.Encode(spans, paragraphs));
        builder.AppendLine("[final paragraph]").AppendLine(RichTextRtfCodec.Encode(spans, paragraphs, includeFinalEop: true));
        builder.AppendLine("[empty]").AppendLine(RichTextRtfCodec.Encode([]));
        return builder.ToString();
    }

    private static string CreateDecodings()
    {
        var builder = new StringBuilder();
        string[] inputs =
        [
            "",
            "not rtf",
            @"{\rtf1\ansi\deff1\deflang1033\deftab360{\fonttbl{\f0\fnil A;}{\f1\fswiss B C;}}{\colortbl;\red1\green2\blue3;\red255\green255\blue0;}\pard\qc\li720\fi-360\sb120\sl360\slmult1 x\b y\b0\i z\i0\ul u\ulnone\uldb d\par \pard\cf1\highlight2\fs40\f0 \'80\'e9\~\_ \plain p\par}",
            @"{\rtf1\uc1  3?\u-10179?\u-8704?\uc2\u169??{\*\generator skip;}{\info{\title no}}a\line b\tab c\\\{\}}",
            @"{\rtf1{\*\listtable{\list\listtemplateid1{\listlevel\levelnfc23}{\listlevel\levelnfc2}\listid7}}{\*\listoverridetable{\listoverride\listid7\listoverridecount0\ls1}}\pard\ls1\ilvl1 item\par\pard{\pn\pnlvlbody\pnucltr\pnstart3}other}",
            @"{\rtf1{\colortbl;\red9\green8\blue7;}\trowd\rtlrow\clpadl100\clbrdrt\brdrs\brdrw30\brdrcf1\clmgf\clcbpat1\cellx1000\clmrg\cellx2000\clvmgf\cellx3000\intbl one\cell\cell three\cell\row\pard after}",
            @"{\rtf1{\field{\*\fldinst HYPERLINK ""https://example.test/x""}{\fldrslt link}} {\pict\pngblip\picw4\pich5\picwgoal80\pichgoal100 89504e47} tail}",
            @"{\rtf1\pard\tqr\tldot\tx1440\tqdec\tx2880\sl-300\keep\keepn\pagebb\nowidctlpar\rtlpar\rtlch\v\protect\caps\scaps\outl\strike\super s\nosupersub\up6 u\dn4 d\expndtw30 e\lang1041 j}"
        ];
        foreach (string input in inputs)
        {
            builder.Append("> ").AppendLine(input.Length == 0 ? "(empty)" : input);
            RichTextRtfCodec.DecodedDocument document = RichTextRtfCodec.DecodeDocument(input, DefaultStyle);
            foreach (RichTextSpan span in Merge(document.Spans)) AppendSpan(builder, span);
            foreach (RichTextRtfCodec.ParagraphSpan paragraph in document.Paragraphs)
            {
                builder.Append(CultureInfo.InvariantCulture, $"  paragraph {paragraph.Start}+{paragraph.Length} row={paragraph.IsTableRow} edges={Join(paragraph.TableCellRightEdges)}");
                AppendFormat(builder, paragraph.Format);
            }
            if (document.DocumentDefaultStyle is { } style) AppendSpan(builder, new RichTextSpan("(default)", style));
            if (document.DocumentDefaultParagraphFormat is { } format) AppendFormat(builder.Append("  default"), format);
        }
        return builder.ToString();
    }

    // Span boundaries between equal styles are not part of the contract.
    private static List<RichTextSpan> Merge(RichTextSpan[] spans)
    {
        var result = new List<RichTextSpan>();
        foreach (RichTextSpan span in spans)
        {
            if (result.Count > 0 && Describe(result[^1].Style) == Describe(span.Style) && span.Style.EmbeddedObject is null)
                result[^1] = new RichTextSpan(result[^1].Text + span.Text, span.Style);
            else result.Add(span);
        }
        return result;
    }

    private static string CreateBufferTrace()
    {
        var builder = new StringBuilder();
        var buffer = new RichTextBuffer();
        RichTextStyle bold = DefaultStyle with { IsBold = true };
        void Step(string name)
        {
            builder.Append(CultureInfo.InvariantCulture, $"{name}: length={buffer.Length} version={buffer.Version}");
            if (buffer.TryConsumeChange(out var change)) builder.Append(' ').Append(string.Create(CultureInfo.InvariantCulture,
                $"change={change.Start},{change.OldLength},{change.NewLength},{change.TextChanged},{change.RequiresFullProjection}"));
            foreach (RichTextSpan span in buffer.Spans)
                builder.Append(" [").Append(Escape(span.Text)).Append(span.Style.IsBold ? "|b]" : "]");
            builder.AppendLine();
        }
        buffer.TextReplaced += change => builder.Append("  replaced ").Append(change.Start).Append(' ')
            .Append(change.OldLength).Append(' ').Append(change.NewLength).AppendLine();
        buffer.SetText("hello\r\nworld", DefaultStyle); Step("set");
        RichTextBufferSnapshot snapshot = buffer.CreateSnapshot();
        buffer.SetStyle(2, 6, style => style with { IsBold = true }); Step("bold");
        buffer.Insert(3, "XY", bold); Step("insert inside");
        buffer.Insert(0, "start ", DefaultStyle); Step("insert start");
        buffer.Delete(4, 5); Step("delete");
        buffer.Replace(1, 3, [new("a", bold), new("b", DefaultStyle)]); Step("replace");
        buffer.Insert(99, "!", bold);
        buffer.Delete(0, 1); Step("two changes");
        builder.Append("paragraphs");
        for (int index = 0; index <= buffer.Length; index++)
            builder.Append(CultureInfo.InvariantCulture, $" {buffer.FindParagraphStart(index)}-{buffer.FindParagraphEndIncludingSeparator(index)}");
        builder.AppendLine();
        builder.Append("range ").AppendLine(string.Join('|', buffer.GetSpans(1, 4).Select(span => Escape(span.Text))));
        buffer.Restore(snapshot); Step("restore");
        buffer.Reset([new("x", bold), new("y", bold), new("", bold), new("z", DefaultStyle)]); Step("reset");
        return builder.ToString();
    }

    private static void AppendSpan(StringBuilder builder, RichTextSpan span) =>
        builder.Append("  \"").Append(Escape(span.Text)).Append("\" ").AppendLine(Describe(span.Style));

    private static string Describe(RichTextStyle style) => string.Create(CultureInfo.InvariantCulture,
        $"font={style.FontName} size={style.FontSize} fg={Color(style.Foreground)} bg={Color(style.Background)} b={style.IsBold} i={style.IsItalic} u={style.IsUnderline}/{style.UnderlineType} s={style.IsStrikethrough} link={style.Link} sp={style.CharacterSpacing} base={style.BaselineOffset} hide={style.IsHidden} prot={style.IsProtected} caps={style.IsAllCaps}/{style.IsSmallCaps} out={style.IsOutline} lang={style.LanguageTag} sub={style.IsSubscript} sup={style.IsSuperscript} flow={style.FlowDirection} object={Object(style.EmbeddedObject)}");

    private static string Object(RichTextEmbeddedObject? value) => value is null ? "" :
        $"{value.Width}x{value.Height}@{value.Ascent} {value.VerticalAlignment} {value.AlternateText} {Convert.ToHexString(value.Data.Span)}";

    private static void AppendFormat(StringBuilder builder, RichParagraphFormatState format) =>
        builder.AppendLine(CultureInfo.InvariantCulture,
            $" align={format.Alignment} fi={format.FirstLineIndent} li={format.LeftIndent} ri={format.RightIndent} sb={format.SpaceBefore} sa={format.SpaceAfter} line={format.LineSpacingRule}/{format.LineSpacing} keep={format.KeepTogether}/{format.KeepWithNext}/{format.PageBreakBefore}/{format.WidowControl} rtl={format.RightToLeft} list={format.ListType}/{format.ListLevelIndex}/{format.ListStart}/{format.ListStyle}/{format.ListAlignment}/{format.ListTab} tabs={string.Join(';', format.Tabs.Select(tab => string.Create(CultureInfo.InvariantCulture, $"{tab.Position}:{tab.Alignment}:{tab.Leader}")))} deftab={format.DefaultTabStop} row={format.IsTableRow} edges={Join(format.TableCellRightEdges)} pad={format.TableCellPadding} border={format.TableBorderThickness}/{Color(format.TableBorderBrush)} cells={string.Join(';', (format.TableCellBackgrounds ?? []).Select(Color))} spans={string.Join(';', format.TableCellColumnSpans ?? [])} merge={string.Join(';', format.TableCellVerticalMergeFlags ?? [])} style={format.Style}");

    private static string Color(Brush? brush) => brush is SolidColorBrush solid
        ? string.Create(CultureInfo.InvariantCulture, $"{MathF.Round(solid.Color.X * 255f)},{MathF.Round(solid.Color.Y * 255f)},{MathF.Round(solid.Color.Z * 255f)},{solid.Color.W}")
        : "-";

    private static string Join(float[]? values) =>
        values is null ? "-" : string.Join(';', values.Select(value => value.ToString(CultureInfo.InvariantCulture)));

    private static string Escape(string text) => string.Concat(text.Select(character => character switch
    {
        '\n' => "\\n",
        '\r' => "\\r",
        '\t' => "\\t",
        >= ' ' and <= '~' => character.ToString(),
        _ => $"\\u{(int)character:X4}"
    }));

    private static void AssertMatches(string name, string actual)
    {
        using Stream? stream = typeof(RichTextInterchangeCharacterizationTests).Assembly
            .GetManifestResourceStream("RichTextInterchange." + name);
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        Assert.Equal(Normalize(reader.ReadToEnd()), Normalize(actual));
    }

    private static string Normalize(string value) => value.ReplaceLineEndings("\n").TrimEnd();
}
