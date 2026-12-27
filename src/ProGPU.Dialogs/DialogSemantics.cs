using ProGPU.Scene;

namespace OpenAvalon.Dialogs.Hosting;

public enum DialogRole
{
    Text,
    Heading,
    Button,
    RadioButton,
    CheckBox,
    Expander,
    Link,
    ProgressBar,
}

[Flags]
public enum DialogSemanticState
{
    None = 0,
    Enabled = 1,
    Focusable = 2,
    Focused = 4,
    Checked = 8,
    Expanded = 16,

    /// <summary>The button that Enter presses.</summary>
    Default = 32,
}

/// <summary>One thing that a screen reader reads.</summary>
/// <param name="Id">For <see cref="DialogSession.Invoke"/>, or -1 for something without an action. Valid until the layout changes.</param>
/// <param name="Bounds">In the window; outside of it for something that is scrolled away.</param>
/// <param name="Value">How far a progress bar is, from 0 to 1.</param>
public sealed record DialogSemanticNode(
    int Id,
    DialogRole Role,
    string Name,
    string Description,
    Rect Bounds,
    DialogSemanticState State,
    float? Value);
