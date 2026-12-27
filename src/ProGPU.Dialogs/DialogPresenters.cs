namespace OpenAvalon.Dialogs.Hosting;

/// <summary>A framework that shows the pages of a program: WPF or Windows Forms.</summary>
public interface IDialogPresenter
{
    /// <summary>True for a window of this framework.</summary>
    bool IsOwner(object owner);

    /// <summary>True while the program uses a window of this framework. It then shows the pages that have no owner.</summary>
    bool HasActiveWindow { get; }

    /// <summary>Shows a page and returns when it is closed. An owner that is not visible counts as none.</summary>
    /// <param name="opening">Gets the session before the window is shown.</param>
    /// <returns>The answer; null if the window or the thread ended without one.</returns>
    DialogButton? ShowModal(DialogPage page, object? owner, Action<DialogSession> opening);
}

/// <summary>The frameworks of the program. Each registers itself when it starts.</summary>
public static class DialogPresenters
{
    private static IDialogPresenter[] s_all = [];

    public static void Register(IDialogPresenter presenter)
    {
        ArgumentNullException.ThrowIfNull(presenter);
        IDialogPresenter[] all, added;
        do
        {
            all = Volatile.Read(ref s_all);
            if (all.Contains(presenter)) return;
            added = [.. all, presenter];
        }
        while (Interlocked.CompareExchange(ref s_all, added, all) != all);
    }

    internal static IDialogPresenter Get(object? owner)
    {
        IDialogPresenter[] all = Volatile.Read(ref s_all);
        if (all.Length == 0) throw new InvalidOperationException("Neither WPF nor Windows Forms of OpenAvalon has been started.");
        if (owner is null) return Array.Find(all, static presenter => presenter.HasActiveWindow) ?? all[^1];
        return Array.Find(all, presenter => presenter.IsOwner(owner))
            ?? throw new ArgumentException("The owner has to be a Window of WPF or a window of Windows Forms.", nameof(owner));
    }
}
