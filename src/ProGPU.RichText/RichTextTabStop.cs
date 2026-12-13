namespace ProGPU.RichText;

/// <summary>A tab stop, positioned in points from the paragraph edge.</summary>
public readonly record struct RichTextTabStop(
    float Position,
    RichTextTabAlignment Alignment = RichTextTabAlignment.Left,
    RichTextTabLeader Leader = RichTextTabLeader.Spaces);
