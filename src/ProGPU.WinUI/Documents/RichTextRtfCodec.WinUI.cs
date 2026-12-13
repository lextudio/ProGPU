using System;
using System.Collections.Generic;
using System.Numerics;
using Microsoft.UI.Text;
using ProGPU.RichText;
using ProGPU.Text;
using ProGPU.Vector;

namespace Microsoft.UI.Xaml.Documents;

/// <summary>
/// Reflection-free RTF 1.x interchange for the editor's retained styled spans. <see cref="RtfCodec"/> reads and
/// writes the RTF; this type converts between its neutral formats and the WinUI styles.
/// </summary>
public static class RichTextRtfCodec
{
    internal readonly record struct ParagraphSpan(int Start, int Length, RichParagraphFormatState Format)
    {
        public bool IsTableRow { get; init; }
        public float[]? TableCellRightEdges { get; init; }
    }

    internal sealed class DecodedDocument
    {
        public required RichTextSpan[] Spans { get; init; }
        public required ParagraphSpan[] Paragraphs { get; init; }
        public RichTextStyle? DocumentDefaultStyle { get; init; }
        public RichParagraphFormatState? DocumentDefaultParagraphFormat { get; init; }
    }

    public static string Encode(IReadOnlyList<RichTextSpan> spans) => Encode(spans, null);

    internal static string Encode(
        IReadOnlyList<RichTextSpan> spans,
        IReadOnlyList<ParagraphSpan>? paragraphs,
        bool includeFinalEop = false)
    {
        ArgumentNullException.ThrowIfNull(spans);
        var runs = new RichTextRun[spans.Count];
        for (int index = 0; index < runs.Length; index++)
            runs[index] = new RichTextRun(spans[index].Text, ToFormat(spans[index].Style));
        RichTextParagraph[]? ranges = null;
        if (paragraphs is not null)
        {
            ranges = new RichTextParagraph[paragraphs.Count];
            for (int index = 0; index < ranges.Length; index++)
            {
                ParagraphSpan paragraph = paragraphs[index];
                ranges[index] = new RichTextParagraph(paragraph.Start, paragraph.Length, ToFormat(paragraph.Format))
                {
                    IsTableRow = paragraph.IsTableRow,
                    TableCellRightEdges = paragraph.TableCellRightEdges
                };
            }
        }
        return RtfCodec.Encode(runs, ranges, includeFinalEop);
    }

    public static RichTextSpan[] Decode(string? rtf, RichTextStyle defaultStyle) =>
        DecodeDocument(rtf, defaultStyle).Spans;

    internal static DecodedDocument DecodeDocument(string? rtf, RichTextStyle defaultStyle)
    {
        RichTextFormat defaultFormat = ToFormat(defaultStyle) with { EmbeddedObject = null };
        RichTextContent content = RtfCodec.Decode(rtf, defaultFormat);
        var fonts = new Dictionary<string, TtfFont?>(StringComparer.Ordinal);
        RichTextStyle fallback = defaultStyle;
        if (content.DefaultFormat is { } documentDefault)
        {
            // Only the default font and language come from the document.
            if (documentDefault.FontFamily != defaultFormat.FontFamily)
                fallback = fallback with
                {
                    FontName = documentDefault.FontFamily,
                    Font = MatchFont(documentDefault.FontFamily, fonts) ?? fallback.Font
                };
            fallback = fallback with { LanguageTag = documentDefault.LanguageTag };
        }

        var spans = new RichTextSpan[content.Runs.Length];
        for (int index = 0; index < spans.Length; index++)
        {
            RichTextRun run = content.Runs[index];
            // Without a document default the input was not RTF, so the text keeps the caller's style.
            spans[index] = new RichTextSpan(run.Text, content.DefaultFormat is null
                ? defaultStyle
                : ToStyle(run.Format, fallback, content.DefaultFormat, fonts));
        }
        var paragraphs = new ParagraphSpan[content.Paragraphs.Length];
        for (int index = 0; index < paragraphs.Length; index++)
        {
            RichTextParagraph paragraph = content.Paragraphs[index];
            paragraphs[index] = new ParagraphSpan(paragraph.Start, paragraph.Length, ToState(paragraph.Format))
            {
                IsTableRow = paragraph.IsTableRow,
                TableCellRightEdges = paragraph.TableCellRightEdges
            };
        }
        return new DecodedDocument
        {
            Spans = spans,
            Paragraphs = paragraphs,
            DocumentDefaultStyle = content.DefaultFormat is null ? null : fallback,
            DocumentDefaultParagraphFormat = content.DefaultParagraphFormat is { } format ? ToState(format) : null
        };
    }

    private static RichTextFormat ToFormat(RichTextStyle style) => new()
    {
        FontFamily = !string.IsNullOrWhiteSpace(style.FontName) ? style.FontName : style.Font?.FamilyName,
        FontSize = style.FontSize,
        Foreground = ToArgb(style.Foreground),
        Background = ToArgb(style.Background),
        IsBold = style.IsBold,
        IsItalic = style.IsItalic,
        IsUnderline = style.IsUnderline,
        Underline = (RichTextUnderline)style.UnderlineType,
        IsStrikethrough = style.IsStrikethrough,
        IsSubscript = style.IsSubscript,
        IsSuperscript = style.IsSuperscript,
        IsHidden = style.IsHidden,
        IsProtected = style.IsProtected,
        IsAllCaps = style.IsAllCaps,
        IsSmallCaps = style.IsSmallCaps,
        IsOutline = style.IsOutline,
        CharacterSpacing = style.CharacterSpacing,
        BaselineOffset = style.BaselineOffset,
        LanguageTag = style.LanguageTag,
        Link = style.Link,
        Direction = (RichTextDirection?)style.FlowDirection,
        EmbeddedObject = style.EmbeddedObject is { } embedded
            ? new RichTextObject(embedded.Width, embedded.Height, embedded.AlternateText, embedded.Data.Span)
            : null
    };

    /// <summary>
    /// Values that RTF cannot express, such as gradients and intermediate font weights, come from
    /// <paramref name="fallback"/>, whose neutral form is <paramref name="fallbackFormat"/>.
    /// </summary>
    private static RichTextStyle ToStyle(
        RichTextFormat format,
        RichTextStyle fallback,
        RichTextFormat fallbackFormat,
        Dictionary<string, TtfFont?> fonts)
    {
        string? family = format.FontFamily == fallbackFormat.FontFamily ? fallback.FontName : format.FontFamily;
        return fallback with
        {
            FontName = family,
            Font = MatchFont(family, fonts) ?? fallback.Font,
            FontSize = format.FontSize,
            Foreground = format.Foreground == fallbackFormat.Foreground ? fallback.Foreground : ToBrush(format.Foreground),
            Background = format.Background == fallbackFormat.Background ? fallback.Background : ToBrush(format.Background),
            IsBold = format.IsBold,
            IsItalic = format.IsItalic,
            IsUnderline = format.IsUnderline,
            UnderlineType = (UnderlineType)format.Underline,
            IsStrikethrough = format.IsStrikethrough,
            IsSubscript = format.IsSubscript,
            IsSuperscript = format.IsSuperscript,
            IsHidden = format.IsHidden,
            IsProtected = format.IsProtected,
            IsAllCaps = format.IsAllCaps,
            IsSmallCaps = format.IsSmallCaps,
            IsOutline = format.IsOutline,
            CharacterSpacing = format.CharacterSpacing,
            BaselineOffset = format.BaselineOffset,
            LanguageTag = format.LanguageTag,
            Link = format.Link,
            FlowDirection = (FlowDirection?)format.Direction,
            EmbeddedObject = format.EmbeddedObject is { } embedded
                ? new RichTextEmbeddedObject(
                    embedded.Width,
                    embedded.Height,
                    embedded.Height,
                    VerticalCharacterAlignment.Baseline,
                    embedded.AlternateText,
                    embedded.Data.Span)
                : fallback.EmbeddedObject
        };
    }

    private static TtfFont? MatchFont(string? family, Dictionary<string, TtfFont?> fonts)
    {
        if (string.IsNullOrWhiteSpace(family)) return null;
        if (!fonts.TryGetValue(family, out TtfFont? font))
            fonts.Add(family, font = FontApi.Manager.MatchFamily(family));
        return font;
    }

    private static RichParagraphFormat ToFormat(RichParagraphFormatState state)
    {
        var format = new RichParagraphFormat
        {
            Alignment = (RichTextAlignment)state.Alignment,
            RightToLeft = (RichTextToggle)state.RightToLeft,
            FirstLineIndent = state.FirstLineIndent,
            LeftIndent = state.LeftIndent,
            RightIndent = state.RightIndent,
            SpaceBefore = state.SpaceBefore,
            SpaceAfter = state.SpaceAfter,
            LineSpacingRule = (RichTextLineSpacing)state.LineSpacingRule,
            LineSpacing = state.LineSpacing,
            DefaultTabStop = state.DefaultTabStop,
            ListType = (RichTextMarker)state.ListType,
            ListLevelIndex = state.ListLevelIndex,
            ListStart = state.ListStart,
            KeepTogether = (RichTextToggle)state.KeepTogether,
            KeepWithNext = (RichTextToggle)state.KeepWithNext,
            PageBreakBefore = (RichTextToggle)state.PageBreakBefore,
            WidowControl = (RichTextToggle)state.WidowControl,
            IsTableRow = state.IsTableRow,
            TableCellRightEdges = state.TableCellRightEdges,
            TableCellPadding = state.TableCellPadding,
            TableBorderThickness = state.TableBorderThickness,
            TableBorderColor = ToArgb(state.TableBorderBrush),
            TableCellBackgrounds = state.TableCellBackgrounds is { } backgrounds
                ? Array.ConvertAll(backgrounds, ToArgb)
                : null,
            TableCellColumnSpans = state.TableCellColumnSpans,
            TableCellVerticalMergeFlags = state.TableCellVerticalMergeFlags
        };
        foreach (RichTextTab tab in state.Tabs)
            format.Tabs.Add(new RichTextTabStop(
                tab.Position, (RichTextTabAlignment)tab.Alignment, (RichTextTabLeader)tab.Leader));
        return format;
    }

    private static RichParagraphFormatState ToState(RichParagraphFormat format)
    {
        var state = new RichParagraphFormatState
        {
            Alignment = (ParagraphAlignment)format.Alignment,
            RightToLeft = (FormatEffect)format.RightToLeft,
            FirstLineIndent = format.FirstLineIndent,
            LeftIndent = format.LeftIndent,
            RightIndent = format.RightIndent,
            SpaceBefore = format.SpaceBefore,
            SpaceAfter = format.SpaceAfter,
            LineSpacingRule = (LineSpacingRule)format.LineSpacingRule,
            LineSpacing = format.LineSpacing,
            DefaultTabStop = format.DefaultTabStop,
            ListType = (MarkerType)format.ListType,
            ListLevelIndex = format.ListLevelIndex,
            ListStart = format.ListStart,
            KeepTogether = (FormatEffect)format.KeepTogether,
            KeepWithNext = (FormatEffect)format.KeepWithNext,
            PageBreakBefore = (FormatEffect)format.PageBreakBefore,
            WidowControl = (FormatEffect)format.WidowControl,
            IsTableRow = format.IsTableRow,
            TableCellRightEdges = format.TableCellRightEdges,
            TableCellPadding = format.TableCellPadding,
            TableBorderThickness = format.TableBorderThickness,
            TableBorderBrush = ToBrush(format.TableBorderColor),
            TableCellBackgrounds = format.TableCellBackgrounds is { } backgrounds
                ? Array.ConvertAll(backgrounds, ToBrush)
                : null,
            TableCellColumnSpans = format.TableCellColumnSpans,
            TableCellVerticalMergeFlags = format.TableCellVerticalMergeFlags
        };
        foreach (RichTextTabStop tab in format.Tabs)
            state.Tabs.Add(new RichTextTab(tab.Position, (TabAlignment)tab.Alignment, (TabLeader)tab.Leader));
        return state;
    }

    private static uint? ToArgb(Brush? brush)
    {
        if (brush is not SolidColorBrush solid) return null;
        Vector4 color = Vector4.Clamp(solid.Color, Vector4.Zero, Vector4.One) * 255f;
        return (uint)MathF.Round(color.W) << 24 | (uint)MathF.Round(color.X) << 16 |
            (uint)MathF.Round(color.Y) << 8 | (uint)MathF.Round(color.Z);
    }

    private static Brush? ToBrush(uint? color) => color is { } argb
        ? new SolidColorBrush(new Vector4(
            (byte)(argb >> 16) / 255f, (byte)(argb >> 8) / 255f, (byte)argb / 255f, (argb >> 24) / 255f))
        : null;
}
