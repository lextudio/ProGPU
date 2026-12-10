namespace ProGPU.RichText;

/// <summary>
/// Mutable paragraph format. Lengths are in points. <see cref="RichTextDocument"/> copies formats on the way in and
/// out, so changing an instance never changes a document.
/// </summary>
public sealed class RichParagraphFormat
{
    public RichTextAlignment Alignment { get; set; } = RichTextAlignment.Undefined;
    public RichTextToggle RightToLeft { get; set; } = RichTextToggle.Undefined;

    /// <summary>Indent of the first line relative to <see cref="LeftIndent"/>; negative values hang.</summary>
    public float FirstLineIndent { get; set; }

    public float LeftIndent { get; set; }
    public float RightIndent { get; set; }
    public float SpaceBefore { get; set; }
    public float SpaceAfter { get; set; }
    public RichTextLineSpacing LineSpacingRule { get; set; } = RichTextLineSpacing.Single;
    public float LineSpacing { get; set; }
    public float DefaultTabStop { get; set; } = 36f;
    public List<RichTextTabStop> Tabs { get; } = [];

    public RichTextMarker ListType { get; set; }
    public int ListLevelIndex { get; set; }
    public int ListStart { get; set; } = 1;

    public RichTextToggle KeepTogether { get; set; }
    public RichTextToggle KeepWithNext { get; set; }
    public RichTextToggle PageBreakBefore { get; set; }
    public RichTextToggle WidowControl { get; set; } = RichTextToggle.On;

    /// <summary>True when the paragraph is a table row whose cells are separated by tab characters.</summary>
    public bool IsTableRow { get; set; }

    public float[]? TableCellRightEdges { get; set; }
    public float TableCellPadding { get; set; } = 8f;
    public float TableBorderThickness { get; set; } = 1f;
    public uint? TableBorderColor { get; set; }
    public uint?[]? TableCellBackgrounds { get; set; }
    public int[]? TableCellColumnSpans { get; set; }
    public byte[]? TableCellVerticalMergeFlags { get; set; }

    public RichParagraphFormat Clone()
    {
        var clone = new RichParagraphFormat
        {
            Alignment = Alignment,
            RightToLeft = RightToLeft,
            FirstLineIndent = FirstLineIndent,
            LeftIndent = LeftIndent,
            RightIndent = RightIndent,
            SpaceBefore = SpaceBefore,
            SpaceAfter = SpaceAfter,
            LineSpacingRule = LineSpacingRule,
            LineSpacing = LineSpacing,
            DefaultTabStop = DefaultTabStop,
            ListType = ListType,
            ListLevelIndex = ListLevelIndex,
            ListStart = ListStart,
            KeepTogether = KeepTogether,
            KeepWithNext = KeepWithNext,
            PageBreakBefore = PageBreakBefore,
            WidowControl = WidowControl,
            IsTableRow = IsTableRow,
            TableCellRightEdges = (float[]?)TableCellRightEdges?.Clone(),
            TableCellPadding = TableCellPadding,
            TableBorderThickness = TableBorderThickness,
            TableBorderColor = TableBorderColor,
            TableCellBackgrounds = (uint?[]?)TableCellBackgrounds?.Clone(),
            TableCellColumnSpans = (int[]?)TableCellColumnSpans?.Clone(),
            TableCellVerticalMergeFlags = (byte[]?)TableCellVerticalMergeFlags?.Clone()
        };
        clone.Tabs.AddRange(Tabs);
        return clone;
    }
}
