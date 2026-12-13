namespace ProGPU.RichText;

/// <summary>One paragraph's range and format. The length leaves out the paragraph break.</summary>
public readonly record struct RichTextParagraph(int Start, int Length, RichParagraphFormat Format)
{
    public bool IsTableRow { get; init; }
    public float[]? TableCellRightEdges { get; init; }
}
