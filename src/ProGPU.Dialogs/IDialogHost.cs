using System.Numerics;
using ProGPU.Scene;

namespace OpenAvalon.Dialogs.Hosting;

/// <param name="Owner">The owner in the terms of the host, or null.</param>
/// <param name="Size">The size of the contents. The host centers the window on the owner or the screen.</param>
public sealed record DialogWindowRequest(object? Owner, string Caption, Vector2 Size, bool CanClose, bool CanMinimize, bool RightToLeft);

/// <summary>What the window of a dialog tells. Coordinates are in the units of the layout, from the top left corner.</summary>
public interface IDialogWindowEvents
{
    /// <summary>Input goes straight to the session.</summary>
    DialogSession Session { get; }

    void Draw(DrawingContext context);

    /// <summary>The close button of the window. False when the window has to stay.</summary>
    bool Closing();

    /// <summary>Control+C, or Command+C on macOS.</summary>
    void Copy();

    /// <summary>The window is gone without <see cref="Closing"/>.</summary>
    void Closed();
}

public interface IDialogWindow
{
    /// <summary>The largest contents that fit on the screen or the surface of the window.</summary>
    Vector2 MaximumSize { get; }

    /// <summary>Shows the window, or changes it if it is shown already.</summary>
    void Update(DialogWindowRequest request);

    void Invalidate();

    /// <summary>
    /// The dialog is over. The host takes the window away when its framework allows it: Windows Forms releases the modal
    /// state of the owner first.
    /// </summary>
    void Close();
}

/// <summary>
/// What a framework gives to a dialog. The message loop, the modal state of the other windows and the life of the window
/// belong to the framework: nothing in this library waits.
/// </summary>
public interface IDialogHost
{
    /// <summary>Makes a window that is not shown yet.</summary>
    IDialogWindow Create(object? owner, IDialogWindowEvents events);

    /// <summary>Runs the nested loop of the framework until <paramref name="isOpen"/> is false or the thread shuts down.</summary>
    void RunModal(IDialogWindow window, Func<bool> isOpen);

    bool SetClipboardText(string text);

    void Beep(DialogIconKind icon);

    /// <summary>What a screen reader can read has changed.</summary>
    void PublishAccessibility(IDialogWindow window, IReadOnlyList<DialogSemanticNode> nodes);
}
