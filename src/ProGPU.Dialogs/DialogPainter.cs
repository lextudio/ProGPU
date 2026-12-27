using System.Numerics;
using ProGPU.Scene;
using ProGPU.Text;
using ProGPU.Vector;

namespace OpenAvalon.Dialogs.Hosting;

/// <summary>Draws a session. The context has the units of the layout; its transform brings them to pixels.</summary>
public static class DialogPainter
{
    public static void Draw(DrawingContext context, DialogSession session)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(session);
        DialogLayout layout = session.Layout;
        DialogTheme theme = session.Theme;
        Fill(context, theme.CommandArea, new Rect(0, 0, layout.Size.X, layout.Size.Y));
        Fill(context, theme.Window, layout.Viewport);

        context.PushClip(layout.Viewport);
        DrawIcon(context, theme, session.Page.Icon, Offset(layout.Icon, session), layout, session);
        DrawProgress(context, session, Offset(layout.Progress, session));
        DrawElements(context, session, inViewport: true);
        context.PopClip();

        foreach (float y in layout.Separators) Fill(context, theme.Separator, new Rect(0, y, layout.Size.X, 1));
        if (session.Page.Footnote is { } footnote && layout.FootnoteIcon.Width != 0)
            DrawSymbol(context, theme, footnote.Icon, layout.FootnoteIcon);
        DrawElements(context, session, inViewport: false);

        if (layout.MaximumScroll > 0)
            context.DrawRoundedRectangle(Brush(theme.ScrollThumb), null, session.GetScrollThumb(), theme.IsHighContrast ? 0 : 4);
    }

    private static SolidColorBrush Brush(Vector4 color) => new(color);

    private static void Fill(DrawingContext context, Vector4 color, Rect rect) => context.DrawRectangle(Brush(color), null, rect);

    private static Rect Offset(Rect rect, DialogSession session) => rect with { Y = rect.Y - session.Scroll };

    private static void DrawElements(DrawingContext context, DialogSession session, bool inViewport)
    {
        DialogLayout layout = session.Layout;
        foreach (DialogElement element in layout.Elements)
        {
            if (element.InViewport != inViewport) continue;
            Rect bounds = inViewport ? Offset(element.Bounds, session) : element.Bounds;
            switch (element.Kind)
            {
                case DialogElementKind.Button: DrawButton(context, session, element, bounds); break;
                case DialogElementKind.CommandLink: DrawCommandLink(context, session, element, bounds); break;
                case DialogElementKind.Radio: DrawRadio(context, session, element, bounds); break;
                case DialogElementKind.Verification: DrawCheckBox(context, session, element, bounds); break;
                case DialogElementKind.Expander: DrawExpander(context, session, element, bounds); break;
            }
            if (session.ShowsFocus && session.IsFocused(element) && element.Kind is not DialogElementKind.Button)
                DrawFocus(context, session.Theme, Inflate(bounds, element.Kind == DialogElementKind.CommandLink ? -2 : 2));
        }
        foreach (DialogTextBlock text in layout.Texts)
        {
            if (text.InViewport == inViewport) DrawText(context, session, text);
        }
    }

    private static Rect Inflate(Rect rect, float by) => new(rect.X - by, rect.Y - by, rect.Width + 2 * by, rect.Height + 2 * by);

    private static float Radius(DialogTheme theme) => theme.IsHighContrast ? 0 : 4;

    /// <summary>A border of one unit that lies inside of the rectangle and on whole pixels.</summary>
    private static void DrawBox(DrawingContext context, DialogTheme theme, Vector4 fill, Vector4 border, Rect rect, float thickness = 1)
        => context.DrawRoundedRectangle(Brush(fill), new Pen(Brush(border), thickness), Inflate(rect, -thickness / 2), Radius(theme));

    private static void DrawFocus(DrawingContext context, DialogTheme theme, Rect rect) =>
        context.DrawRoundedRectangle(null, new Pen(Brush(theme.Focus), theme.IsHighContrast ? 2 : 1.5f), rect, Radius(theme));

    private static void DrawButton(DrawingContext context, DialogSession session, DialogElement element, Rect bounds)
    {
        DialogTheme theme = session.Theme;
        bool isDefault = element.Enabled && session.IsDefault(element);
        Vector4 fill = !element.Enabled ? theme.ButtonDisabled
            : isDefault ? theme.Accent
            : session.IsPressed(element) ? theme.ButtonPressed
            : session.IsHot(element) ? theme.ButtonHover
            : theme.Button;
        if (isDefault && !theme.IsHighContrast)
        {
            float shade = session.IsPressed(element) ? 0.18f : session.IsHot(element) ? 0.09f : 0;
            fill = Vector4.Lerp(fill, theme.Window with { W = 1 }, shade);
        }
        DrawBox(context, theme, fill, isDefault ? fill : element.Enabled ? theme.ButtonBorder : theme.Separator, bounds);
        if (session.ShowsFocus && session.IsFocused(element)) DrawFocus(context, theme, Inflate(bounds, 2.5f));
        if (element.Part is DialogButton { ShowShield: true } && GetText(session, element) is { } text)
        {
            TextBounds row = text.Layout.GetSelectionRectangles(0, text.Layout.Text.Length).FirstOrDefault();
            float x = text.Box.X + (session.Page.RightToLeft ? row.Right + 6 : row.X - 22);
            DrawSymbol(context, theme, DialogIcon.Shield, new Rect(x, bounds.Y + (bounds.Height - 16) / 2, 16, 16));
        }
    }

    private static DialogTextBlock? GetText(DialogSession session, DialogElement element) =>
        session.Layout.Texts.FirstOrDefault(text => ReferenceEquals(text.Element, element));

    private static void DrawCommandLink(DrawingContext context, DialogSession session, DialogElement element, Rect bounds)
    {
        DialogTheme theme = session.Theme;
        Vector4 fill = session.IsPressed(element) ? theme.ButtonPressed
            : session.IsHot(element) && element.Enabled ? theme.ButtonHover
            : theme.Button;
        DrawBox(context, theme, fill, session.IsFocused(element) && element.Enabled ? theme.Accent : theme.ButtonBorder, bounds);
        if (element.Part is DialogButton { ShowShield: true })
        {
            float shieldX = session.Page.RightToLeft ? bounds.Right - 28 : bounds.X + 12;
            DrawSymbol(context, theme, DialogIcon.Shield, new Rect(shieldX, bounds.Y + 12, 16, 16));
            return;
        }
        // An arrow in the direction of reading.
        float direction = session.Page.RightToLeft ? -1 : 1;
        float start = session.Page.RightToLeft ? bounds.Right - 13 : bounds.X + 13;
        float y = bounds.Y + 20;
        var pen = new Pen(Brush(element.Enabled ? theme.IsHighContrast ? theme.Text : theme.Accent : theme.DisabledText), 1.75f)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        var tip = new Vector2(start + 14 * direction, y);
        context.DrawLine(pen, new Vector2(start, y), tip);
        context.DrawLine(pen, new Vector2(tip.X - 5 * direction, y - 5), tip);
        context.DrawLine(pen, new Vector2(tip.X - 5 * direction, y + 5), tip);
    }

    private static Rect GetMark(DialogSession session, Rect bounds)
    {
        float x = session.Page.RightToLeft ? bounds.Right - DialogLayout.CheckSize : bounds.X;
        return new Rect(x, bounds.Y + 4, DialogLayout.CheckSize, DialogLayout.CheckSize);
    }

    private static void DrawRadio(DrawingContext context, DialogSession session, DialogElement element, Rect bounds)
    {
        DialogTheme theme = session.Theme;
        Rect mark = GetMark(session, bounds);
        Vector2 center = mark.Position + mark.Size / 2;
        bool isChecked = ((DialogRadioButton)element.Part!).Checked;
        Vector4 color = element.Enabled ? theme.Accent : theme.DisabledText;
        Vector4 fill = session.IsHot(element) && element.Enabled ? theme.ButtonHover : theme.Button;
        context.DrawEllipse(Brush(isChecked ? color : fill), new Pen(Brush(isChecked ? color : theme.ButtonBorder), 1), center, 7.5f, 7.5f);
        if (isChecked) context.DrawEllipse(Brush(theme.AccentText), null, center, 3.5f, 3.5f);
    }

    private static void DrawCheckBox(DrawingContext context, DialogSession session, DialogElement element, Rect bounds)
    {
        DialogTheme theme = session.Theme;
        Rect mark = GetMark(session, bounds);
        bool isChecked = ((DialogCheckBox)element.Part!).Checked;
        Vector4 fill = session.IsHot(element) ? theme.ButtonHover : theme.Button;
        DrawBox(context, theme, isChecked ? theme.Accent : fill, isChecked ? theme.Accent : theme.ButtonBorder, mark);
        if (!isChecked) return;
        DrawPolyline(context, theme.AccentText, 1.75f,
            mark.Position + new Vector2(4, 8.2f), mark.Position + new Vector2(7, 11.2f), mark.Position + new Vector2(12.2f, 5.2f));
    }

    private static void DrawExpander(DrawingContext context, DialogSession session, DialogElement element, Rect bounds)
    {
        DialogTheme theme = session.Theme;
        Rect mark = GetMark(session, bounds);
        if (session.IsHot(element)) context.DrawRoundedRectangle(Brush(theme.ButtonHover), null, Inflate(bounds, 1), Radius(theme));
        float tip = ((DialogExpander)element.Part!).Expanded ? -2.5f : 2.5f;
        Vector2 center = mark.Position + mark.Size / 2;
        DrawPolyline(context, theme.Text, 1.5f,
            center + new Vector2(-5, -tip), center + new Vector2(0, tip), center + new Vector2(5, -tip));
    }

    private static void DrawPolyline(DrawingContext context, Vector4 color, float thickness, params ReadOnlySpan<Vector2> points)
    {
        var figure = new PathFigure { StartPoint = points[0], IsClosed = false, IsFilled = false };
        foreach (Vector2 point in points[1..]) figure.Segments.Add(new LineSegment(point));
        var path = new PathGeometry();
        path.Figures.Add(figure);
        context.DrawPath(null, new Pen(Brush(color), thickness)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        }, path);
    }

    private static void DrawProgress(DrawingContext context, DialogSession session, Rect bounds)
    {
        if (session.Page.ProgressBar is not { State: not DialogProgressState.None } progress) return;
        DialogTheme theme = session.Theme;
        float radius = theme.IsHighContrast ? 0 : bounds.Height / 2;
        if (theme.IsHighContrast) DrawBox(context, theme, theme.Track, theme.ButtonBorder, Inflate(bounds, 1));
        else context.DrawRoundedRectangle(Brush(theme.Track), null, bounds, radius);
        Vector4 color = progress.State switch
        {
            DialogProgressState.Paused or DialogProgressState.MarqueePaused => theme.Paused,
            DialogProgressState.Error => theme.Error,
            _ => theme.Accent,
        };
        Rect value;
        if (progress.State is DialogProgressState.Marquee or DialogProgressState.MarqueePaused)
        {
            float width = bounds.Width * 0.3f;
            float x = bounds.X - width + (bounds.Width + width) * session.MarqueePhase;
            float left = MathF.Max(bounds.X, x);
            value = new Rect(left, bounds.Y, MathF.Min(bounds.Right, x + width) - left, bounds.Height);
        }
        else
        {
            value = bounds with { Width = bounds.Width * progress.Fraction };
        }
        if (value.Width <= 0) return;
        if (session.Page.RightToLeft) value.X = bounds.X + bounds.Right - value.Right;
        context.DrawRoundedRectangle(Brush(color), null, value, MathF.Min(radius, value.Width / 2));
    }

    private static void DrawText(DrawingContext context, DialogSession session, DialogTextBlock block)
    {
        DialogTheme theme = session.Theme;
        Rect box = block.InViewport ? Offset(block.Box, session) : block.Box;
        if (block.InViewport && (box.Bottom < 0 || box.Y > session.Layout.Viewport.Bottom)) return;
        Vector4 color = GetColor(session, block);
        TextLayout layout = block.Layout;
        for (int start = 0; start < layout.Glyphs.Count;)
        {
            TextRunGlyph first = layout.Glyphs[start];
            int link = FindLink(block, first.Cluster);
            int end = start + 1;
            while (end < layout.Glyphs.Count && ReferenceEquals(layout.Glyphs[end].Font, first.Font) &&
                FindLink(block, layout.Glyphs[end].Cluster) == link) end++;
            var glyphs = new ushort[end - start];
            var positions = new Vector2[end - start];
            for (int i = start; i < end; i++)
            {
                TextRunGlyph glyph = layout.Glyphs[i];
                glyphs[i - start] = glyph.GlyphIndex;
                positions[i - start] = glyph.Position with { X = glyph.Position.X - glyph.Glyph.BearX };
            }
            context.DrawGlyphRun(glyphs, positions, first.Font, layout.FontSize, Brush(link < 0 ? color : theme.Link),
                box.Position, preferGlyphAtlas: true);
            start = end;
        }
        for (int i = 0; i < block.Links.Length; i++)
        {
            DialogLink link = block.Links[i];
            foreach (TextBounds row in layout.GetSelectionRectangles(link.Start, link.Length))
                Underline(context, theme.Link, box, row, layout);
        }
        // The line under the access key shows up with the focus, as in Windows.
        if (block.KeyIndex >= 0 && session.ShowsFocus && block.KeyIndex < layout.Text.Length)
        {
            foreach (TextBounds row in layout.GetSelectionRectangles(block.KeyIndex, 1)) Underline(context, color, box, row, layout);
        }
    }

    private static void Underline(DrawingContext context, Vector4 color, Rect box, TextBounds row, TextLayout layout)
    {
        float scale = layout.FontSize / layout.Font.UnitsPerEm;
        float baseline = row.Y + layout.Font.Ascender * scale;
        Fill(context, color, new Rect(box.X + row.X, MathF.Round(box.Y + baseline + 1.5f), row.Width, 1));
    }

    private static int FindLink(DialogTextBlock block, int cluster) =>
        Array.FindIndex(block.Links, link => cluster >= link.Start && cluster < link.Start + link.Length);

    private static Vector4 GetColor(DialogSession session, DialogTextBlock block)
    {
        DialogTheme theme = session.Theme;
        if (block.Element is { } element)
        {
            if (!element.Enabled) return theme.DisabledText;
            if (block.Kind == DialogTextKind.ElementDescription) return theme.SecondaryText;
            return session.IsDefault(element) ? theme.AccentText : theme.Text;
        }
        return block.Kind switch
        {
            DialogTextKind.Heading => session.Page.Icon.HasBar
                ? DialogTheme.GetTextOn(GetIconColor(theme, session.Page.Icon.Kind))
                : theme.Heading,
            DialogTextKind.Footnote => theme.SecondaryText,
            _ => theme.Text,
        };
    }

    private static Vector4 GetIconColor(DialogTheme theme, DialogIconKind kind) => kind switch
    {
        DialogIconKind.Warning or DialogIconKind.ShieldWarningYellowBar => theme.Warning,
        DialogIconKind.Error or DialogIconKind.ShieldErrorRedBar => theme.Error,
        DialogIconKind.ShieldSuccessGreenBar => theme.Success,
        DialogIconKind.ShieldGrayBar => theme.IsHighContrast ? theme.Accent : DialogTheme.Rgb(0x6E6E6E),
        _ => theme.Information,
    };

    private static void DrawIcon(DrawingContext context, DialogTheme theme, DialogIcon icon, Rect bounds, DialogLayout layout, DialogSession session)
    {
        if (icon.HasBar) Fill(context, GetIconColor(theme, icon.Kind), Offset(layout.Bar, session));
        DrawSymbol(context, theme, icon, bounds);
    }

    /// <summary>Icons are drawn on a grid of 32 units and need no font.</summary>
    private static void DrawSymbol(DrawingContext context, DialogTheme theme, DialogIcon icon, Rect bounds)
    {
        if (icon.Kind == DialogIconKind.None || bounds.Width <= 0) return;
        if (icon.Draw is { } draw)
        {
            draw(context, bounds);
            return;
        }
        float unit = bounds.Width / 32;
        Vector2 At(float x, float y) => new(bounds.X + x * unit, bounds.Y + y * unit);
        Vector4 color = GetIconColor(theme, icon.Kind);
        Vector4 sign = DialogTheme.GetTextOn(color);
        switch (icon.Kind)
        {
            case DialogIconKind.Information:
                context.DrawEllipse(Brush(color), null, At(16, 16), 15 * unit, 15 * unit);
                context.DrawEllipse(Brush(sign), null, At(16, 9.5f), 2 * unit, 2 * unit);
                context.DrawRoundedRectangle(Brush(sign), null, new Rect(At(14.4f, 13.5f), new Vector2(3.2f, 10.5f) * unit), 1.4f * unit);
                break;
            case DialogIconKind.Question:
                context.DrawEllipse(Brush(color), null, At(16, 16), 15 * unit, 15 * unit);
                DrawQuestionMark(context, sign, unit, At);
                context.DrawEllipse(Brush(sign), null, At(16, 23.5f), 2 * unit, 2 * unit);
                break;
            case DialogIconKind.Error:
                context.DrawEllipse(Brush(color), null, At(16, 16), 15 * unit, 15 * unit);
                DrawPolyline(context, sign, 3 * unit, At(10.8f, 10.8f), At(21.2f, 21.2f));
                DrawPolyline(context, sign, 3 * unit, At(21.2f, 10.8f), At(10.8f, 21.2f));
                break;
            case DialogIconKind.Warning:
                FillPath(context, color, unit, At(16, 3), At(30, 28), At(2, 28));
                context.DrawRoundedRectangle(Brush(sign), null, new Rect(At(14.4f, 11), new Vector2(3.2f, 9) * unit), 1.4f * unit);
                context.DrawEllipse(Brush(sign), null, At(16, 23.7f), 1.9f * unit, 1.9f * unit);
                break;
            default:
                DrawShield(context, theme, icon.HasBar ? sign : color, icon.HasBar ? color : sign, unit, At);
                break;
        }
    }

    private static void DrawQuestionMark(DrawingContext context, Vector4 color, float unit, Func<float, float, Vector2> at)
    {
        var figure = new PathFigure { StartPoint = at(11.6f, 12.4f), IsClosed = false, IsFilled = false };
        figure.Segments.Add(new CubicBezierSegment(at(11.6f, 9.6f), at(13.5f, 8), at(16.1f, 8)));
        figure.Segments.Add(new CubicBezierSegment(at(18.7f, 8), at(20.6f, 9.7f), at(20.6f, 12)));
        figure.Segments.Add(new CubicBezierSegment(at(20.6f, 15.2f), at(16, 15.2f), at(16, 19)));
        var path = new PathGeometry();
        path.Figures.Add(figure);
        context.DrawPath(null, new Pen(Brush(color), 3 * unit)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        }, path);
    }

    private static void DrawShield(DrawingContext context, DialogTheme theme, Vector4 color, Vector4 sign, float unit,
        Func<float, float, Vector2> at)
    {
        var figure = new PathFigure { StartPoint = at(16, 2), IsClosed = true };
        figure.Segments.Add(new CubicBezierSegment(at(20, 5.5f), at(24, 6.5f), at(28, 6.5f)));
        figure.Segments.Add(new CubicBezierSegment(at(28.6f, 17), at(26, 25.5f), at(16, 30)));
        figure.Segments.Add(new CubicBezierSegment(at(6, 25.5f), at(3.4f, 17), at(4, 6.5f)));
        figure.Segments.Add(new CubicBezierSegment(at(8, 6.5f), at(12, 5.5f), at(16, 2)));
        var path = new PathGeometry();
        path.Figures.Add(figure);
        context.DrawPath(Brush(color), null, path);
        DrawPolyline(context, sign, 2.6f * unit, at(10.6f, 16.2f), at(14.6f, 20.2f), at(21.6f, 12));
    }

    /// <summary>A filled shape with corners that are a little round.</summary>
    private static void FillPath(DrawingContext context, Vector4 color, float unit, params ReadOnlySpan<Vector2> points)
    {
        var figure = new PathFigure { StartPoint = points[0], IsClosed = true };
        foreach (Vector2 point in points[1..]) figure.Segments.Add(new LineSegment(point));
        var path = new PathGeometry();
        path.Figures.Add(figure);
        context.DrawPath(Brush(color), new Pen(Brush(color), 2 * unit) { LineJoin = PenLineJoin.Round }, path);
    }
}
