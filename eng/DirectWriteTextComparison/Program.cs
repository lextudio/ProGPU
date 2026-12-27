using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using ProGPU.Backend;
using ProGPU.Scene;
using ProGPU.Tests.Headless;
using ProGPU.Text;
using ProGPU.Vector;
using Silk.NET.WebGPU;

// Draws the text of a DirectWrite reference (reference.txt) with ProGPU and compares the pixels.
// Usage: DirectWriteTextComparison <folder of reference.txt and the fonts> <output folder> [directwrite]
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
string folder = args[0], output = args[1];
Directory.CreateDirectory(output);
const string Text = "Hamburgefonstiv Will 123";
var colors = new Dictionary<string, (Vector4 Ink, Vector4 Paper)>
{
    ["black-on-white"] = (new(0, 0, 0, 1), Vector4.One),
    ["white-on-black"] = (Vector4.One, new(0, 0, 0, 1)),
    ["gray-on-white"] = (new(0.4f, 0.4f, 0.4f, 1), Vector4.One),
    ["blue-on-white"] = (new(0, 0.2f, 0.8f, 1), Vector4.One),
    ["yellow-on-dark"] = (new(1, 0.8f, 0.2f, 1), new(0.1f, 0.1f, 0.2f, 1)),
    ["half-black-on-white"] = (new(0, 0, 0, 0.5f), Vector4.One),
};

using var context = new WgpuContext();
context.Initialize(null);
using var compositor = new Compositor(context, TextureFormat.Rgba8Unorm, CompositorOptions.Default with { EnableGpuHitTesting = false });
if (args.Length > 2 && args[2] == "directwrite") compositor.Atlas.MaskProvider = new DirectWriteGlyphMaskProvider { ClearTypeByDefault = true };
var fonts = new Dictionary<string, TtfFont>();
var sheets = new Dictionary<string, List<(byte[] Reference, byte[] Ours, int W, int H)>>();
var totals = new Dictionary<string, List<double>>();
Console.WriteLine($"{"font",-14}{"size",5} {"mode",-6}{"colors",-20}{"mean",7}{"max",5}{">8",7}{"ink",7}");

foreach (string line in File.ReadLines(Path.Combine(folder, "reference.txt")).Where(l => l.StartsWith("picture ")))
{
    string[] f = line.Split(' ');
    string mode = f[3], label = f[4];
    float size = float.Parse(f[2]);
    int width = int.Parse(f[5]), height = int.Parse(f[6]);
    byte[] reference = Unpack(f[7]);
    for (int i = 0; i < reference.Length; i += 4) { (reference[i], reference[i + 2]) = (reference[i + 2], reference[i]); reference[i + 3] = 255; }
    if (!fonts.TryGetValue(f[1], out var font)) fonts[f[1]] = font = new TtfFont(File.ReadAllBytes(Path.Combine(folder, f[1] + ".ttf")));
    byte[] ours = Draw(font, size, mode == "clear" ? TextRenderingMode.ClearType : TextRenderingMode.Grayscale, colors[label], width, height);

    // Only pixels which either side has touched count; the paper would hide every difference.
    double sum = 0, inkReference = 0, inkOurs = 0; int touched = 0, over = 0, max = 0;
    int inkSum;
    for (int i = 0; i < ours.Length; i += 4)
    {
        int difference = 0; bool ink = false; inkSum = 0;
        for (int c = 0; c < 3; c++)
        {
            int r = Math.Abs(reference[i + c] - reference[c]), o = Math.Abs(ours[i + c] - ours[c]);
            ink |= r > 1 || o > 1; inkReference += r; inkOurs += o;
            int d = Math.Abs(reference[i + c] - ours[i + c]); difference = Math.Max(difference, d); inkSum += d;
        }
        if (!ink) continue;
        touched++; sum += inkSum; max = Math.Max(max, difference); if (difference > 8) over++;
    }
    double mean = sum / 3 / touched;
    Console.WriteLine($"{f[1],-14}{size,5} {mode,-6}{label,-20}{mean,7:0.00}{max,5}{100.0 * over / touched,6:0.0}%{100 * inkOurs / inkReference,6:0.0}%");
    string group = mode + " " + label;
    if (!totals.TryGetValue(group, out var list)) totals[group] = list = [];
    list.Add(mean);
    if (!sheets.TryGetValue(mode + "-" + f[1], out var sheet)) sheets[mode + "-" + f[1]] = sheet = [];
    sheet.Add((reference, ours, width, height));
}
Console.WriteLine();
foreach (var (group, list) in totals) Console.WriteLine($"mean over all sizes and fonts  {group,-28}{list.Average(),7:0.00}");
foreach (var (name, sheet) in sheets) SaveSheet(Path.Combine(output, name + ".png"), sheet);

unsafe byte[] Draw(TtfFont font, float size, TextRenderingMode mode, (Vector4 Ink, Vector4 Paper) color, int width, int height)
{
    var glyphs = Text.Select(c => font.GetGlyphIndex(c)).ToArray();
    var positions = new Vector2[glyphs.Length];
    float x = 0;
    for (int i = 0; i < glyphs.Length; i++) { positions[i] = new(x, 0); x += font.GetAdvanceWidth(glyphs[i], size); }
    var visual = new DrawingVisual { Size = new(width, height) };
    visual.Context.DrawGlyphRun(glyphs, positions, font, size, new SolidColorBrush(color.Ink), new(10, 32), textRenderingMode: mode);
    compositor.ClearColor = color.Paper;
    using var target = new GpuTexture(context, (uint)width, (uint)height, TextureFormat.Rgba8Unorm, TextureUsage.RenderAttachment | TextureUsage.CopySrc, "comparison", alphaMode: GpuTextureAlphaMode.Premultiplied);
    compositor.RenderScene(visual, (uint)width, (uint)height, target.ViewPtr);
    return target.ReadPixels();
}

static byte[] Unpack(string text)
{
    using var result = new MemoryStream();
    using (var deflate = new DeflateStream(new MemoryStream(Convert.FromBase64String(text)), CompressionMode.Decompress)) deflate.CopyTo(result);
    return result.ToArray();
}

// Each row: DirectWrite, ProGPU, and the difference four times enlarged in strength; pixels doubled.
static void SaveSheet(string file, List<(byte[] Reference, byte[] Ours, int W, int H)> rows)
{
    const int Zoom = 2, Used = 230; int w = Used * Zoom * 3, h = rows.Sum(r => r.H) * Zoom; var pixels = new byte[w * h * 4]; int top = 0;
    foreach (var (reference, ours, sourceWidth, sourceHeight) in rows)
    {
        for (int y = 0; y < sourceHeight * Zoom; y++)
            for (int x = 0; x < w; x++)
            {
                int column = x / (Used * Zoom), s = (y / Zoom * sourceWidth + x % (Used * Zoom) / Zoom) * 4, d = ((top + y) * w + x) * 4;
                for (int c = 0; c < 3; c++) pixels[d + c] = column == 0 ? reference[s + c] : column == 1 ? ours[s + c] : (byte)Math.Min(255, 4 * Math.Abs(reference[s + c] - ours[s + c]));
                pixels[d + 3] = 255;
            }
        top += sourceHeight * Zoom;
    }
    PngEncoder.SavePng(file, pixels, (uint)w, (uint)h);
}
