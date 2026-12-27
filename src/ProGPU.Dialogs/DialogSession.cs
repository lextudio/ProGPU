using System.Globalization;
using System.Numerics;
using System.Text;
using ProGPU.Scene;

namespace OpenAvalon.Dialogs.Hosting;

public enum DialogKey
{
    Enter,
    Space,
    Escape,
    Tab,
    Left,
    Right,
    Up,
    Down,
    Home,
    End,
    PageUp,
    PageDown,
    F1,
}

[Flags]
public enum DialogModifiers
{
    None = 0,
    Shift = 1,
    Control = 2,
    Alt = 4,

    /// <summary>The Command key of macOS, which does there what Control does elsewhere.</summary>
    Command = 8,
}

/// <summary>
/// The behavior of a dialog without a window: it takes keys and pointer events in the units of the layout, changes the
/// page, and says when to draw, to resize and to close. All on one thread.
/// </summary>
public sealed class DialogSession : IDisposable
{
    private const float WheelStep = 48;
    private static readonly TimeSpan s_marqueeTime = TimeSpan.FromSeconds(1.8);

    private readonly IDialogStrings _strings;
    private DialogTheme _theme;
    private Vector2 _maximumSize = new(520, 640);
    private DialogLayout? _layout;
    private DialogElement? _focus;
    private DialogElement? _hot;
    private DialogElement? _pressed;
    private bool _pressedByKey;
    private float? _thumbGrip;
    private float? _panGrip;
    private float _scroll;
    private bool _created;
    private bool _disposed;
    private int _navigations;
    private TimeSpan _marquee;

    public DialogSession(DialogPage page, DialogTheme theme, IDialogStrings? strings = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(theme);
        page.Validate();
        _theme = theme;
        _strings = strings ?? DialogStrings.ForCulture(CultureInfo.CurrentUICulture);
        Page = page;
        Attach(page);
    }

    public DialogPage Page { get; private set; }

    /// <summary>The button that closed the dialog; null while it is open. A Cancel button of its own if the page has none.</summary>
    public DialogButton? Result { get; private set; }

    public bool IsOpen => Result is null && !_disposed;

    /// <summary>True when Escape and the close button of the window do something.</summary>
    public bool CanClose => GetCloseButton() is not null || (Page.AllowCancel && !HasCancelButton);

    /// <summary>True once a key was used to move: only then is the focus drawn, as in Windows.</summary>
    public bool ShowsFocus { get; private set; }

    public DialogTheme Theme
    {
        get => _theme;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _theme = value;
            OnPageChanged(changesLayout: true);
        }
    }

    /// <summary>The largest size of the contents, from the work area of the screen or the surface.</summary>
    public Vector2 MaximumSize
    {
        get => _maximumSize;
        set
        {
            if (_maximumSize == value) return;
            _maximumSize = value;
            OnPageChanged(changesLayout: true);
        }
    }

    /// <summary>The size that the contents need now.</summary>
    public Vector2 Size => Layout.Size;

    /// <summary>True while the progress bar moves by itself and <see cref="Advance"/> is needed for each picture.</summary>
    public bool IsAnimating => IsOpen && Page.ProgressBar?.State == DialogProgressState.Marquee;

    /// <summary>Something looks different.</summary>
    public event EventHandler? Invalidated;

    /// <summary><see cref="Size"/>, the title or what the window allows may have changed.</summary>
    public event EventHandler? LayoutChanged;

    /// <summary>Raised once, after <see cref="Result"/> is set.</summary>
    public event EventHandler? Closed;

    internal DialogLayout Layout => _layout ??= CreateLayout();

    internal float Scroll => _scroll;

    /// <summary>The element with the focus. The first layout gives it to the default button.</summary>
    private DialogElement? Focus
    {
        get
        {
            _ = Layout;
            return _focus;
        }
    }

    internal float MarqueePhase => (float)(_marquee / s_marqueeTime);

    internal bool IsFocused(DialogElement element) => element.IsSame(Focus);

    internal bool IsHot(DialogElement element) => element.IsSame(_hot);

    internal bool IsPressed(DialogElement element) =>
        element.IsSame(_pressed) && (_pressedByKey || element.IsSame(_hot));

    /// <summary>The button that Enter presses: the one with the focus, else the default button of the page.</summary>
    internal bool IsDefault(DialogElement element) =>
        element.Kind == DialogElementKind.Button && element.IsSame(GetEnterElement());

    /// <summary>Tells the page that the window is there. The host calls it once, after the window is shown.</summary>
    public void NotifyShown()
    {
        if (_created || !IsOpen) return;
        _created = true;
        Page.RaiseCreated();
    }

    /// <summary>Shows another page in the same window. A click that led here does not close the dialog.</summary>
    public void Navigate(DialogPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (!IsOpen) throw new InvalidOperationException("The dialog is closed.");
        page.Validate();
        DialogPage previous = Page;
        _navigations++;
        Detach(previous);
        Page = page;
        Attach(page);
        _hot = _pressed = null;
        _thumbGrip = null;
        _scroll = 0;
        _marquee = TimeSpan.Zero;
        OnPageChanged(changesLayout: true);
        if (!_created) return;
        previous.RaiseDestroyed();
        // The page of the event may have been left by a handler of the old one.
        if (IsOpen && ReferenceEquals(Page, page)) page.RaiseCreated();
    }

    /// <summary>The close button of the window. False when the dialog has to stay open.</summary>
    public bool RequestClose()
    {
        if (!IsOpen) return true;
        if (GetCloseButton() is { } button) Click(button);
        else if (Page.AllowCancel && !HasCancelButton)
        {
            int navigations = _navigations;
            if (Page.RaiseCancelling() && IsOpen && navigations == _navigations) Close(new DialogButton(DialogCommand.Cancel));
        }
        return !IsOpen;
    }

    /// <summary>Clicks a button of the page, as the user would.</summary>
    public void Click(DialogButton button)
    {
        ArgumentNullException.ThrowIfNull(button);
        if (!IsOpen || !button.CanClick) return;
        bool isFallback = ReferenceEquals(button, Layout.FallbackButton);
        if (!isFallback && !ReferenceEquals(button.Page, Page)) return;
        int navigations = _navigations;
        button.RaiseClick();
        if (!IsOpen || navigations != _navigations) return;
        if (button.Command == DialogCommand.Help) Page.RaiseHelpRequest();
        else if (button.AllowClose) Close(button);
    }

    /// <summary>Moves what moves by itself. The host calls it before each picture while <see cref="IsAnimating"/>.</summary>
    public void Advance(TimeSpan elapsed)
    {
        if (!IsAnimating) return;
        _marquee = TimeSpan.FromTicks((_marquee + elapsed).Ticks % s_marqueeTime.Ticks);
        Invalidate();
    }

    /// <summary>
    /// A key that is not a character. True if the dialog used it. A repeated key moves and scrolls, but it does not press
    /// anything: the Enter key that opened the dialog may still be down.
    /// </summary>
    public bool KeyDown(DialogKey key, DialogModifiers modifiers = DialogModifiers.None, bool isRepeat = false)
    {
        if (!IsOpen || (modifiers & (DialogModifiers.Alt | DialogModifiers.Control | DialogModifiers.Command)) != 0) return false;
        switch (key)
        {
            case DialogKey.Enter:
                if (isRepeat || GetEnterElement() is not { } element) return false;
                Activate(element);
                return true;
            case DialogKey.Space:
                if (isRepeat || Focus is not { Enabled: true } focused) return false;
                _pressed = focused;
                _pressedByKey = true;
                Invalidate();
                return true;
            case DialogKey.Escape:
                return !isRepeat && CanClose && RequestClose();
            case DialogKey.F1:
                if (!isRepeat) Page.RaiseHelpRequest();
                return true;
            case DialogKey.Tab:
                MoveFocus((modifiers & DialogModifiers.Shift) != 0 ? -1 : 1);
                return true;
            case DialogKey.Left:
                return MoveInGroup(Page.RightToLeft ? 1 : -1);
            case DialogKey.Right:
                return MoveInGroup(Page.RightToLeft ? -1 : 1);
            case DialogKey.Up:
                return (Focus is { InViewport: true } && MoveInGroup(-1)) || ScrollBy(-WheelStep / 2) || MoveInGroup(-1);
            case DialogKey.Down:
                return (Focus is { InViewport: true } && MoveInGroup(1)) || ScrollBy(WheelStep / 2) || MoveInGroup(1);
            case DialogKey.PageUp:
                return ScrollBy(-Layout.Viewport.Height * 0.9f);
            case DialogKey.PageDown:
                return ScrollBy(Layout.Viewport.Height * 0.9f);
            case DialogKey.Home:
                return ScrollBy(float.NegativeInfinity);
            case DialogKey.End:
                return ScrollBy(float.PositiveInfinity);
            default:
                return false;
        }
    }

    /// <summary>Space presses a button when it is released, and only if it went down in this dialog.</summary>
    public void KeyUp(DialogKey key)
    {
        if (key != DialogKey.Space || !_pressedByKey) return;
        DialogElement? element = _pressed;
        ReleasePress();
        if (IsOpen && element is not null) Activate(element);
    }

    /// <summary>
    /// A key that is a character, with or without Alt: an access key. A host calls this once for each press, with the
    /// character of the key and not with what Alt makes of it. True if the dialog used it.
    /// </summary>
    public bool CharacterDown(char character, DialogModifiers modifiers = DialogModifiers.None, bool isRepeat = false)
    {
        if (!IsOpen || (modifiers & (DialogModifiers.Control | DialogModifiers.Command)) != 0 || isRepeat) return false;
        char key = char.ToUpperInvariant(character);
        DialogElement[] matches = [.. Layout.Elements.Where(element => element.AccessKey == key && key != '\0' && element.Enabled)];
        if (matches.Length == 0) return false;
        ShowsFocus = true;
        if (matches.Length == 1)
        {
            SetFocus(matches[0]);
            Activate(matches[0]);
            return true;
        }
        // The same key twice only moves the focus from one to the next.
        int current = Array.FindIndex(matches, IsFocused);
        SetFocus(matches[(current + 1) % matches.Length]);
        return true;
    }

    public void PointerMove(Vector2 point)
    {
        if (!IsOpen) return;
        if (_thumbGrip is { } grip)
        {
            Rect track = GetScrollTrack();
            float room = track.Height - GetScrollThumb().Height;
            if (room > 0) SetScroll((point.Y - grip - track.Y) / room * Layout.MaximumScroll);
            return;
        }
        if (_panGrip is { } held)
        {
            SetScroll(held - point.Y);
            return;
        }
        DialogElement? hot = HitTest(point);
        if (hot is null ? _hot is null : hot.IsSame(_hot)) return;
        _hot = hot;
        Invalidate();
    }

    public void PointerLeave()
    {
        if (_hot is null) return;
        _hot = null;
        Invalidate();
    }

    /// <summary>The main button or a finger goes down.</summary>
    /// <param name="isTouch">A finger that goes down beside the elements of a long text moves the text.</param>
    public void PointerDown(Vector2 point, bool isTouch = false)
    {
        if (!IsOpen) return;
        if (Layout.MaximumScroll > 0 && GetScrollTrack() is var track && point.X >= track.X - 4 && track.Contains(point with { X = track.X }))
        {
            Rect thumb = GetScrollThumb();
            if (point.Y >= thumb.Y && point.Y <= thumb.Bottom) _thumbGrip = point.Y - thumb.Y;
            else ScrollBy(point.Y < thumb.Y ? -Layout.Viewport.Height * 0.9f : Layout.Viewport.Height * 0.9f);
            return;
        }
        PointerMove(point);
        if (_hot is null && isTouch && Layout.MaximumScroll > 0 && Layout.Viewport.Contains(point)) _panGrip = point.Y + _scroll;
        if (_hot is null || !_hot.Enabled) return;
        _pressed = _hot;
        _pressedByKey = false;
        SetFocus(_hot);
        Invalidate();
    }

    public void PointerUp(Vector2 point)
    {
        if (_thumbGrip is not null || _panGrip is not null)
        {
            _thumbGrip = _panGrip = null;
            return;
        }
        PointerMove(point);
        if (_pressed is null || _pressedByKey) return;
        DialogElement element = _pressed;
        bool inside = element.IsSame(_hot);
        ReleasePress();
        if (IsOpen && inside) Activate(element);
    }

    /// <summary>The pointer or the keyboard went to another window: nothing stays pressed.</summary>
    public void CancelInput()
    {
        _thumbGrip = _panGrip = null;
        if (_pressed is not null) ReleasePress();
        PointerLeave();
    }

    /// <summary>Scrolls a text that is higher than the dialog; positive steps go down. True if it moved.</summary>
    public bool Wheel(float steps) => IsOpen && ScrollBy(steps * WheelStep);

    /// <summary>
    /// The text that Ctrl+C copies: a message box in the format of a message box of Windows, any other page in that of a
    /// task dialog.
    /// </summary>
    public string GetClipboardText()
    {
        const string line = "---------------------------";
        var text = new StringBuilder();
        string[] buttons = [.. Layout.Elements
            .Where(static element => element.Kind is DialogElementKind.Button or DialogElementKind.CommandLink)
            .Select(static element => element.Name)];
        if (Page.IsMessageBox)
        {
            AppendLine(text, line);
            AppendLine(text, Page.Caption);
            AppendLine(text, line);
            AppendLine(text, Page.Text);
            AppendLine(text, line);
            AppendLine(text, string.Concat(buttons.Select(static button => button + "   ")));
            AppendLine(text, line);
            return text.ToString();
        }

        AppendSection("Window Title", Page.Caption);
        AppendSection("Main Instruction", Page.Heading);
        AppendSection("Content", GetPlainText(Page.Text));
        if (Page.Expander is { Expanded: true } expander) AppendSection("Expanded Information", GetPlainText(expander.Text));
        foreach (DialogRadioButton radio in Page.RadioButtons)
            AppendLine(text, (radio.Checked ? "(o) " : "( ) ") + DialogMarkup.RemoveAccessKey(radio.Text));
        if (Page.RadioButtons.Count != 0) AppendLine(text, string.Empty);
        var row = new List<string>();
        foreach (DialogElement element in Layout.Elements)
        {
            if (element.Kind == DialogElementKind.Expander) row.Insert(0, (Page.Expander!.Expanded ? "[^] " : "[V] ") + element.Name);
            else if (element.Kind == DialogElementKind.Verification) row.Add((Page.Verification!.Checked ? "[X] " : "[ ] ") + element.Name);
        }
        row.AddRange(buttons.Select(static button => $"[{button}]"));
        AppendLine(text, string.Join(' ', row));
        if (Page.Footnote is { Text.Length: > 0 } footnote)
        {
            AppendLine(text, string.Empty);
            AppendSection("Footer", GetPlainText(footnote.Text));
        }
        return text.ToString().TrimEnd('\r', '\n') + "\r\n";

        void AppendSection(string name, string content)
        {
            if (content.Length == 0) return;
            AppendLine(text, $"[{name}]");
            AppendLine(text, content);
            AppendLine(text, string.Empty);
        }

        static void AppendLine(StringBuilder text, string content) =>
            text.Append(content.ReplaceLineEndings("\r\n")).Append("\r\n");
    }

    /// <summary>What a screen reader is told about the dialog, in the order in which it is read.</summary>
    public IReadOnlyList<DialogSemanticNode> GetSemantics()
    {
        var nodes = new List<DialogSemanticNode>();
        foreach (DialogTextBlock text in Layout.Texts.Where(static text => text.Element is null))
        {
            nodes.Add(new DialogSemanticNode(-1, text.Kind == DialogTextKind.Heading ? DialogRole.Heading : DialogRole.Text,
                text.Layout.Text, string.Empty, ToWindow(text.Box, text.InViewport), DialogSemanticState.Enabled, null));
        }
        if (Page.ProgressBar is { State: not DialogProgressState.None } progress)
        {
            bool isMarquee = progress.State is DialogProgressState.Marquee or DialogProgressState.MarqueePaused;
            nodes.Add(new DialogSemanticNode(-1, DialogRole.ProgressBar, string.Empty, string.Empty,
                ToWindow(Layout.Progress, inViewport: true), DialogSemanticState.Enabled, isMarquee ? null : progress.Fraction));
        }
        for (int i = 0; i < Layout.Elements.Count; i++)
        {
            DialogElement element = Layout.Elements[i];
            DialogSemanticState state = element.Enabled ? DialogSemanticState.Enabled | DialogSemanticState.Focusable : 0;
            if (IsFocused(element)) state |= DialogSemanticState.Focused;
            if (IsDefault(element)) state |= DialogSemanticState.Default;
            if (element.Part is DialogRadioButton { Checked: true } or DialogCheckBox { Checked: true }) state |= DialogSemanticState.Checked;
            if (element.Part is DialogExpander { Expanded: true }) state |= DialogSemanticState.Expanded;
            DialogRole role = element.Kind switch
            {
                DialogElementKind.Radio => DialogRole.RadioButton,
                DialogElementKind.Verification => DialogRole.CheckBox,
                DialogElementKind.Expander => DialogRole.Expander,
                DialogElementKind.Link => DialogRole.Link,
                _ => DialogRole.Button,
            };
            nodes.Add(new DialogSemanticNode(i, role, element.Name, (element.Part as DialogButton)?.Description ?? string.Empty,
                ToWindow(element.Bounds, element.InViewport), state, null));
        }
        return nodes;
    }

    /// <summary>Does what a screen reader asks for: the default action of an element. False if there is none.</summary>
    public bool Invoke(int elementId)
    {
        if (!IsOpen || (uint)elementId >= (uint)Layout.Elements.Count || !Layout.Elements[elementId].Enabled) return false;
        DialogElement element = Layout.Elements[elementId];
        SetFocus(element);
        Activate(element);
        return true;
    }

    /// <summary>Gives an element the focus, for a screen reader. False if it cannot have it.</summary>
    public bool SetFocus(int elementId)
    {
        if (!IsOpen || (uint)elementId >= (uint)Layout.Elements.Count || !Layout.Elements[elementId].Enabled) return false;
        DialogElement element = Layout.Elements[elementId];
        if (IsFocused(element)) return true;
        ShowsFocus = true;
        SetFocus(element);
        Invalidate();
        return true;
    }

    /// <summary>Ends the dialog without an answer if it is still open: its window or the dispatcher is gone.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        bool wasOpen = IsOpen;
        _disposed = true;
        if (wasOpen) End();
    }

    internal Rect GetScrollTrack() => new(
        Page.RightToLeft ? 4 : Layout.Viewport.Width - 12, 4, 8, MathF.Max(0, Layout.Viewport.Height - 8));

    internal Rect GetScrollThumb()
    {
        Rect track = GetScrollTrack();
        if (Layout.MaximumScroll <= 0) return track;
        float height = MathF.Min(track.Height, MathF.Max(24, track.Height * Layout.Viewport.Height / Layout.ContentHeight));
        return track with { Y = track.Y + (track.Height - height) * _scroll / Layout.MaximumScroll, Height = height };
    }

    private static string GetPlainText(DialogPage page, string text) =>
        page.EnableLinks ? DialogMarkup.ParseLinks(text).Text : text;

    private string GetPlainText(string text) => GetPlainText(Page, text);

    private bool HasCancelButton => Page.Buttons.Any(static button => button.Command == DialogCommand.Cancel);

    private DialogButton? GetCloseButton()
    {
        DialogButton? button = Page.CloseButton ??
            Page.Buttons.FirstOrDefault(static button => button.Command == DialogCommand.Cancel);
        return button is { CanClick: true } ? button : null;
    }

    private Rect ToWindow(Rect rect, bool inViewport) => inViewport ? rect with { Y = rect.Y - _scroll } : rect;

    private DialogLayout CreateLayout()
    {
        DialogLayout layout = DialogLayout.Create(Page, _theme, _strings, _maximumSize);
        _scroll = Math.Clamp(_scroll, 0, layout.MaximumScroll);
        _focus = layout.Elements.FirstOrDefault(element => element.IsSame(_focus)) ?? GetFirstFocus(layout);
        return layout;
    }

    private DialogElement? GetFirstFocus(DialogLayout layout) =>
        layout.Elements.FirstOrDefault(element => element.Part is DialogButton button &&
            ReferenceEquals(button, Page.DefaultButton) && button.CanClick)
        ?? layout.Elements.FirstOrDefault(static element =>
            element.Kind is DialogElementKind.Button or DialogElementKind.CommandLink && element.Enabled);

    private DialogElement? GetEnterElement()
    {
        if (Layout.Elements.FirstOrDefault(IsFocused) is { Kind: DialogElementKind.Button or DialogElementKind.CommandLink
            or DialogElementKind.Link or DialogElementKind.Expander } focused)
            return focused.Enabled ? focused : null;
        return GetFirstFocus(Layout);
    }

    private void Attach(DialogPage page)
    {
        page.Session = this;
        page.Changed += OnPageChanged;
    }

    private void Detach(DialogPage page)
    {
        page.Changed -= OnPageChanged;
        page.Session = null;
    }

    private void OnPageChanged(bool changesLayout)
    {
        if (changesLayout)
        {
            _layout = null;
            LayoutChanged?.Invoke(this, EventArgs.Empty);
        }
        Invalidate();
    }

    private void Invalidate() => Invalidated?.Invoke(this, EventArgs.Empty);

    /// <summary>Ends the dialog with an answer and without a click, for a program that closes it itself.</summary>
    /// <param name="result">Becomes <see cref="Result"/>. It does not have to be a button of the page.</param>
    public void Close(DialogButton result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!IsOpen) return;
        Result = result;
        End();
    }

    private void End()
    {
        _pressed = _hot = null;
        Detach(Page);
        if (_created) Page.RaiseDestroyed();
        Closed?.Invoke(this, EventArgs.Empty);
    }

    private void Activate(DialogElement element)
    {
        if (!element.Enabled) return;
        switch (element.Kind)
        {
            case DialogElementKind.Button:
            case DialogElementKind.CommandLink:
                Click((DialogButton)element.Part!);
                break;
            case DialogElementKind.Radio:
                ((DialogRadioButton)element.Part!).Checked = true;
                break;
            case DialogElementKind.Verification:
                var box = (DialogCheckBox)element.Part!;
                box.Checked = !box.Checked;
                break;
            case DialogElementKind.Expander:
                var expander = (DialogExpander)element.Part!;
                expander.Expanded = !expander.Expanded;
                break;
            case DialogElementKind.Link:
                Page.RaiseLinkClicked(element.Href);
                break;
        }
    }

    private void ReleasePress()
    {
        _pressed = null;
        _pressedByKey = false;
        Invalidate();
    }

    private DialogElement? HitTest(Vector2 point)
    {
        bool inViewport = Layout.Viewport.Contains(point) && point.Y < Layout.Viewport.Bottom;
        Vector2 local = inViewport ? point with { Y = point.Y + _scroll } : point;
        return Layout.Elements.LastOrDefault(element => element.InViewport == inViewport && element.Contains(local));
    }

    /// <summary>The Tab key: one stop for each element, but only one for all radio buttons.</summary>
    private void MoveFocus(int step)
    {
        ShowsFocus = true;
        DialogElement? radio = Layout.Elements.FirstOrDefault(static element => element.Part is DialogRadioButton { Checked: true, Enabled: true })
            ?? Layout.Elements.FirstOrDefault(static element => element.Kind == DialogElementKind.Radio && element.Enabled);
        DialogElement[] stops = [.. Layout.Elements.Where(element => element.Enabled &&
            (element.Kind != DialogElementKind.Radio || ReferenceEquals(element, IsRadio(Focus) ? FindFocus() : radio)))];
        if (stops.Length == 0) return;
        int index = Array.FindIndex(stops, IsFocused);
        SetFocus(stops[index < 0 ? 0 : (index + step + stops.Length) % stops.Length]);
        Invalidate();

        static bool IsRadio(DialogElement? element) => element?.Kind == DialogElementKind.Radio;
        DialogElement? FindFocus() => Layout.Elements.FirstOrDefault(IsFocused);
    }

    /// <summary>The arrow keys: from button to button, or from one radio button, which gets checked, to the next.</summary>
    private bool MoveInGroup(int step)
    {
        DialogElement? focus = Layout.Elements.FirstOrDefault(IsFocused);
        DialogElementKind kind = focus?.Kind ?? DialogElementKind.Button;
        DialogElement[] group = [.. Layout.Elements.Where(element => element.Kind == kind && element.Enabled)];
        if (group.Length == 0) return false;
        ShowsFocus = true;
        int index = Array.FindIndex(group, IsFocused);
        DialogElement next = group[index < 0 ? 0 : (index + step + group.Length) % group.Length];
        SetFocus(next);
        if (kind == DialogElementKind.Radio) Activate(next);
        Invalidate();
        return true;
    }

    private void SetFocus(DialogElement element)
    {
        if (!element.Enabled) return;
        _focus = element;
        if (element.InViewport && Layout.MaximumScroll > 0)
        {
            Rect bounds = element.Bounds;
            if (bounds.Y < _scroll) SetScroll(bounds.Y - 4);
            else if (bounds.Bottom > _scroll + Layout.Viewport.Height) SetScroll(bounds.Bottom + 4 - Layout.Viewport.Height);
        }
        Invalidate();
    }

    private bool ScrollBy(float distance)
    {
        float before = _scroll;
        SetScroll(_scroll + distance);
        return before != _scroll;
    }

    private void SetScroll(float value)
    {
        value = Math.Clamp(value, 0, Layout.MaximumScroll);
        if (value == _scroll) return;
        _scroll = value;
        Invalidate();
    }
}
