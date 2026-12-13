namespace ProGPU.Backend.Native;

/// <summary>
/// Finds the hit-test boxes and caret stops of one line in the arrays of a whole paragraph. Pass the resulting slices
/// to <see cref="NativeTextInteractionInterop"/>.
/// </summary>
public sealed class NativeTextLineIndex
{
    private readonly int[] _boxEnds;
    private readonly int[] _caretEnds;

    /// <summary>Both arrays must be in line order, as the native engine returns them.</summary>
    public NativeTextLineIndex(int lineCount, ReadOnlySpan<NativeTextClusterBox> boxes, ReadOnlySpan<NativeTextCaretStop> carets)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(lineCount);
        _boxEnds = new int[lineCount];
        _caretEnds = new int[lineCount];
        int box = 0, caret = 0;
        for (int line = 0; line < lineCount; line++)
        {
            while (box < boxes.Length && boxes[box].LineIndex == line) box++;
            while (caret < carets.Length && carets[caret].LineIndex == line) caret++;
            _boxEnds[line] = box;
            _caretEnds[line] = caret;
        }
        IsComplete = box == boxes.Length && caret == carets.Length;
    }

    /// <summary>Whether every box and caret stop belongs to one of the lines.</summary>
    public bool IsComplete { get; }

    public Range GetBoxes(int line) => GetRange(_boxEnds, line);
    public Range GetCarets(int line) => GetRange(_caretEnds, line);

    private static Range GetRange(int[] ends, int line)
    {
        if ((uint)line >= (uint)ends.Length) throw new ArgumentOutOfRangeException(nameof(line));
        return (line == 0 ? 0 : ends[line - 1])..ends[line];
    }
}
