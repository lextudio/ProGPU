using ProGPU.RichText;

namespace Microsoft.UI.Xaml.Documents;

/// <summary>Immutable styled span; text storage is shared by undo snapshots.</summary>
public readonly record struct RichTextSpan(string Text, RichTextStyle Style)
    : IStyledTextSpan<RichTextSpan, RichTextStyle>
{
    static RichTextSpan IStyledTextSpan<RichTextSpan, RichTextStyle>.Create(string text, RichTextStyle style) =>
        new(text, style);
}
