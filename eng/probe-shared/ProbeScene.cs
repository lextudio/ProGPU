using System;
using System.Numerics;
using ProGPU.Backend;
using ProGPU.Backend.Dawn;
using ProGPU.Fonts.Inter;
using ProGPU.Scene;
using ProGPU.Vector;

namespace ProGPU.Probe;

// A real ProGPU scene, not a clear: a Compositor renders a Visual tree (a magenta backdrop, a dark-blue card with a
// white rounded panel and Inter text) into the frame texture Dawn acquired from the native window surface.
internal sealed unsafe class ProbeScene : IDisposable
{
    private readonly Compositor _compositor;
    private readonly CardVisual _root;

    public ProbeScene(DawnGpuContext context, string title)
    {
        _compositor = new Compositor(context.Context, context.Context.SwapChainFormat);
        _root = new CardVisual(title);
    }

    // Frames the scene at the surface size; a smaller or larger surface after a resize re-lays the visual out.
    public void Render(DawnNativePresentationFrame frame, uint width, uint height)
    {
        _root.Size = new Vector2(width, height);
        _compositor.RenderScene(_root, width, height, frame.Texture.ViewPtr);
    }

    public void Dispose() => _compositor.Dispose();

    private sealed class CardVisual(string title) : Visual
    {
        private readonly SolidColorBrush _backdrop = new(new Vector4(1f, 0f, 1f, 1f));
        private readonly SolidColorBrush _card = new(new Vector4(30f / 255f, 64f / 255f, 175f / 255f, 1f));
        private readonly SolidColorBrush _panel = new(new Vector4(1f, 1f, 1f, 1f));
        private readonly SolidColorBrush _ink = new(new Vector4(0f, 0f, 0f, 1f));

        public override void OnRender(DrawingContext context)
        {
            float w = Size.X;
            float h = Size.Y;
            context.DrawRectangle(_backdrop, null, new Rect(0f, 0f, w, h));
            context.DrawRectangle(_card, null, new Rect(w * 0.1f, h * 0.1f, w * 0.8f, h * 0.8f));
            context.DrawRoundedRectangle(_panel, null, new Rect(w * 0.15f, h * 0.2f, w * 0.7f, h * 0.35f), 12f);
            context.DrawText(title, InterFontFamily.Regular, 28f, _ink, new Vector2(w * 0.17f, h * 0.27f));
            context.DrawText($"{(int)w} x {(int)h}", InterFontFamily.Bold, 20f, _ink, new Vector2(w * 0.17f, h * 0.40f));
        }
    }
}
