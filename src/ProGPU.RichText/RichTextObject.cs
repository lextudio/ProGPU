namespace ProGPU.RichText;

/// <summary>Immutable encoded picture that stands for one U+FFFC character.</summary>
public sealed class RichTextObject
{
    private readonly byte[] _data;

    public RichTextObject(int width, int height, string? alternateText, ReadOnlySpan<byte> data)
    {
        Width = width;
        Height = height;
        AlternateText = alternateText ?? string.Empty;
        _data = data.ToArray();
    }

    public int Width { get; }
    public int Height { get; }
    public string AlternateText { get; }
    public ReadOnlyMemory<byte> Data => _data;
}
