using ProGPU.Scene;

namespace OpenAvalon.Dialogs.Hosting;

/// <summary>Shows a page in a window of a framework and waits for the answer in the loop of that framework.</summary>
public sealed class Dialog : IDialogWindowEvents
{
    private readonly IDialogHost _host;
    private readonly object? _owner;
    private IDialogWindow? _window;

    private Dialog(IDialogHost host, object? owner, DialogSession session)
    {
        _host = host;
        _owner = owner;
        Session = session;
    }

    public DialogSession Session { get; }

    /// <returns>The button that closed the dialog; null if its window or the thread ended without an answer.</returns>
    /// <param name="shown">Gets the session before the window is shown, for a framework that navigates or closes it.</param>
    public static DialogButton? ShowModal(IDialogHost host, DialogPage page, DialogTheme theme, object? owner = null,
        IDialogStrings? strings = null, Action<DialogSession>? shown = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        using var session = new DialogSession(page, theme, strings);
        return new Dialog(host, owner, session).Run(shown);
    }

    private DialogButton? Run(Action<DialogSession>? shown)
    {
        IDialogWindow window = _window = _host.Create(_owner, this);
        try
        {
            Session.MaximumSize = window.MaximumSize;
            Session.LayoutChanged += (_, _) => UpdateWindow();
            Session.Invalidated += (_, _) => OnInvalidated();
            shown?.Invoke(Session);
            if (!Session.IsOpen) return Session.Result;
            UpdateWindow();
            _host.Beep(Session.Page.Icon.Kind);
            Session.NotifyShown();
            OnInvalidated();
            if (Session.IsOpen) _host.RunModal(window, () => Session.IsOpen);
            return Session.Result;
        }
        finally
        {
            Session.Dispose();
            _window = null;
            window.Close();
        }
    }

    void IDialogWindowEvents.Draw(DrawingContext context) => DialogPainter.Draw(context, Session);

    bool IDialogWindowEvents.Closing() => Session.RequestClose();

    void IDialogWindowEvents.Copy() => _host.SetClipboardText(Session.GetClipboardText());

    void IDialogWindowEvents.Closed() => Session.Dispose();

    private void UpdateWindow()
    {
        if (_window is null || !Session.IsOpen) return;
        DialogPage page = Session.Page;
        _window.Update(new DialogWindowRequest(_owner, page.Caption, Session.Size, Session.CanClose, page.AllowMinimize, page.RightToLeft));
    }

    private void OnInvalidated()
    {
        if (_window is null || !Session.IsOpen) return;
        _window.Invalidate();
        _host.PublishAccessibility(_window, Session.GetSemantics());
    }
}
