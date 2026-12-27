using System.Globalization;
using System.Numerics;
using Microsoft.UI.Xaml;
using OpenAvalon.Dialogs;
using OpenAvalon.Dialogs.Hosting;
using ProGPU.Fonts.Inter;
using ProGPU.Scene;
using ProGPU.Tests.Headless;
using Xunit;

namespace ProGPU.Dialogs.Tests;

/// <summary>
/// Draws dialogs without a window. With PROGPU_DIALOG_PICTURES set to a folder the pictures are written there.
/// </summary>
public sealed class DialogPainterTests
{
    private const float Scale = 2;

    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (string name in new[] { "message", "warning", "long", "task", "links", "bar", "rtl", "chinese" })
        {
            data.Add(name, "light");
            data.Add(name, "dark");
        }
        foreach (string name in new[] { "warning", "task", "links", "bar" }) data.Add(name, "contrast");
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ADialogIsDrawnInEachTheme(string name, string look)
    {
        var regular = InterFontFamily.Regular;
        var heading = InterFontFamily.GetFont(600);
        DialogTheme theme = look switch
        {
            "dark" => DialogTheme.CreateDark(regular, heading),
            // The colors of "Night sky", a contrast theme of Windows 11.
            "contrast" => DialogTheme.CreateHighContrast(regular, DialogTheme.Rgb(0x000000), DialogTheme.Rgb(0xFFFFFF),
                DialogTheme.Rgb(0xD6B4FD), DialogTheme.Rgb(0x2B2B2B), DialogTheme.Rgb(0xA6A6A6), DialogTheme.Rgb(0x8080FF), heading),
            _ => DialogTheme.CreateLight(regular, heading),
        };
        using var session = new DialogSession(CreatePage(name), theme,
            DialogStrings.ForCulture(CultureInfo.GetCultureInfo(name == "chinese" ? "zh-CN" : "en")));
        session.MaximumSize = new Vector2(520, name == "long" ? 320 : 640);
        if (name == "task") session.KeyDown(DialogKey.Tab);
        Vector2 size = session.Size;
        uint width = (uint)(size.X * Scale);
        uint height = (uint)(size.Y * Scale);

        using var window = new HeadlessWindow(width, height);
        window.Content = new Surface(session) { Width = size.X, Height = size.Y };
        window.RenderAtDpi((uint)size.X, (uint)size.Y, Scale);
        byte[] pixels = window.ReadPixels();
        if (Environment.GetEnvironmentVariable("PROGPU_DIALOG_PICTURES") is { Length: > 0 } folder)
            PngEncoder.SavePng(Path.Combine(folder, $"{name}-{look}.png"), pixels, width, height);

        // The corners show the two areas, and the default button is there in the accent color.
        AssertColor(session.Page.Icon.HasBar ? theme.Information : theme.Window, 4, 4);
        AssertColor(theme.CommandArea, 4, size.Y - 4);
        if (session.Layout.Elements.FirstOrDefault(session.IsDefault) is { } button)
            AssertColor(theme.Accent, button.Bounds.X + 8, button.Bounds.Y + 5);

        void AssertColor(Vector4 expected, float x, float y)
        {
            int index = (int)(((int)(y * Scale) * width + (int)(x * Scale)) * 4);
            var actual = new Vector3(pixels[index], pixels[index + 1], pixels[index + 2]);
            Assert.True(Vector3.Distance(new Vector3(expected.X, expected.Y, expected.Z) * 255, actual) < 6, $"{x},{y}: {actual}");
        }
    }

    private static DialogPage CreatePage(string name) => name switch
    {
        "message" => MessageBoxPage.Create("Do you want to save the changes to Report.docx?", "Editor",
            MessageBoxButtonSet.YesNoCancel, DialogIcon.Question),
        "warning" => MessageBoxPage.Create(
            "The file could not be written. The disk may be full, or you may not have the right to change files in this folder.",
            "Editor", MessageBoxButtonSet.AbortRetryIgnore, DialogIcon.Warning, defaultButton: 1),
        "long" => MessageBoxPage.Create(string.Join('\n', Enumerable.Range(1, 40).Select(static line =>
            $"{line}. src/Project/File{line}.cs was changed outside of the editor.")), "Editor", MessageBoxButtonSet.OKCancel, DialogIcon.Information),
        "task" => new DialogPage
        {
            Caption = "Installer",
            Heading = "Downloading the update",
            Text = "Version 12 replaces version 11. See the <a href=\"notes\">release notes</a> for what is new.",
            EnableLinks = true,
            Icon = DialogIcon.Shield,
            ProgressBar = new DialogProgressBar { Value = 60 },
            RadioButtons = { new DialogRadioButton("Install when it is here") { Checked = true }, new DialogRadioButton("Ask me first") },
            Expander = new DialogExpander("Downloaded 60 of 100 MB from the package server.") { Expanded = true },
            Verification = new DialogCheckBox("&Do this every time", isChecked: true),
            Buttons = { new DialogButton("&Install") { ShowShield = true }, new DialogButton(DialogCommand.Cancel), new DialogButton("Later") { Enabled = false } },
            Footnote = new DialogFootnote("The program restarts afterwards.") { Icon = DialogIcon.Information },
        },
        "links" => new DialogPage
        {
            Caption = "Copy",
            Heading = "There is already a file with this name",
            Text = "Choose what to do with Picture.png.",
            Icon = DialogIcon.Error,
            Buttons =
            {
                new DialogButton("&Replace the file", "The file in the folder is lost.", isCommandLink: true),
                new DialogButton("&Keep both", "The new file gets a number after its name.", isCommandLink: true) { ShowShield = true },
                new DialogButton("&Compare them", null, isCommandLink: true) { Enabled = false },
                new DialogButton(DialogCommand.Cancel),
            },
        },
        "bar" => new DialogPage
        {
            Heading = "The certificate is valid",
            Text = "The connection to the server is safe.",
            Icon = DialogIcon.ShieldBlueBar,
            Buttons = { new DialogButton(DialogCommand.Close) },
        },
        "rtl" => new DialogPage
        {
            Heading = "حفظ الملف",
            Text = "هل تريد حفظ التغييرات في الملف؟",
            Icon = DialogIcon.Question,
            RightToLeft = true,
            Verification = new DialogCheckBox("تذكر اختياري"),
            Buttons = { new DialogButton("نعم"), new DialogButton("لا") },
        },
        _ => MessageBoxPage.Create("文件已在编辑器之外更改。要重新加载吗？", "编辑器", MessageBoxButtonSet.YesNoCancel, DialogIcon.Question),
    };

    private sealed class Surface(DialogSession session) : FrameworkElement
    {
        public override void OnRender(DrawingContext context) => DialogPainter.Draw(context, session);
    }
}
