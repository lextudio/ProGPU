namespace ProGPU.RichText;

/// <summary>
/// One document edit: the characters replaced, and the paragraphs replaced to do it. Both ranges start at the same
/// position before and after the edit.
/// </summary>
public readonly record struct RichTextDocumentChange(
    int Start,
    int OldLength,
    int NewLength,
    int FirstParagraph,
    int OldParagraphCount,
    int NewParagraphCount,
    bool TextChanged)
{
    internal RichTextDocumentChange Reverse() => this with
    {
        OldLength = NewLength,
        NewLength = OldLength,
        OldParagraphCount = NewParagraphCount,
        NewParagraphCount = OldParagraphCount
    };
}
