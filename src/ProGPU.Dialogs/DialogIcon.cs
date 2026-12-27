using System.ComponentModel;
using ProGPU.Scene;

namespace OpenAvalon.Dialogs;

public enum DialogIconKind
{
    None,
    Information,
    Warning,
    Error,
    Question,
    Shield,
    ShieldBlueBar,
    ShieldGrayBar,
    ShieldWarningYellowBar,
    ShieldErrorRedBar,
    ShieldSuccessGreenBar,

    /// <summary>A picture of the program.</summary>
    Custom,
}

/// <summary>An icon of a dialog: one that the painter draws, or a picture of the program.</summary>
public sealed class DialogIcon
{
    private DialogIcon(DialogIconKind kind, Action<DrawingContext, Rect>? draw = null)
    {
        Kind = kind;
        Draw = draw;
    }

    public static DialogIcon None { get; } = new(DialogIconKind.None);
    public static DialogIcon Information { get; } = new(DialogIconKind.Information);
    public static DialogIcon Warning { get; } = new(DialogIconKind.Warning);
    public static DialogIcon Error { get; } = new(DialogIconKind.Error);
    public static DialogIcon Question { get; } = new(DialogIconKind.Question);
    public static DialogIcon Shield { get; } = new(DialogIconKind.Shield);
    public static DialogIcon ShieldBlueBar { get; } = new(DialogIconKind.ShieldBlueBar);
    public static DialogIcon ShieldGrayBar { get; } = new(DialogIconKind.ShieldGrayBar);
    public static DialogIcon ShieldWarningYellowBar { get; } = new(DialogIconKind.ShieldWarningYellowBar);
    public static DialogIcon ShieldErrorRedBar { get; } = new(DialogIconKind.ShieldErrorRedBar);
    public static DialogIcon ShieldSuccessGreenBar { get; } = new(DialogIconKind.ShieldSuccessGreenBar);

    /// <summary>A picture that the caller draws into the rectangle it is given.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static DialogIcon FromDrawing(Action<DrawingContext, Rect> draw)
    {
        ArgumentNullException.ThrowIfNull(draw);
        return new DialogIcon(DialogIconKind.Custom, draw);
    }

    public DialogIconKind Kind { get; }

    internal Action<DrawingContext, Rect>? Draw { get; }

    /// <summary>True for the icons that come with a colored bar behind the heading.</summary>
    internal bool HasBar => Kind is >= DialogIconKind.ShieldBlueBar and <= DialogIconKind.ShieldSuccessGreenBar;
}
