using ProGPU.RichText;

namespace Microsoft.UI.Xaml.Documents;

public sealed class RichTextBufferSnapshot
{
    internal RichTextBufferSnapshot(StyledTextSnapshot<RichTextSpan> content) => Content = content;

    internal StyledTextSnapshot<RichTextSpan> Content { get; }
    public int Length => Content.Length;
}
