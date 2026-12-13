namespace ProGPU.RichText;

/// <summary>
/// One buffer edit. <paramref name="RequiresFullProjection"/> is true when the edit replaced the whole content or
/// merged several edits, so the range alone does not describe it.
/// </summary>
public readonly record struct StyledTextChange(
    int Start,
    int OldLength,
    int NewLength,
    bool TextChanged,
    bool RequiresFullProjection);
