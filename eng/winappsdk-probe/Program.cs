using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using ProGPU.Backend.Dawn;
using WinRT.Interop;

namespace ProGPU.WinAppSdkProbe;

// Experiment: present Dawn D3D12 frames to the HWND of a Windows App SDK (WinUI 3) window, packaged or unpackaged.
// The outcome goes to probe.log (LocalState when packaged, %PROBE_LOG% otherwise) for the CI script to read.
public static class Program
{
    [STAThread]
    public static void Main()
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(callbackParams =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            var app = new ProbeApp();
            GC.KeepAlive(app);
        });
    }
}

internal sealed class ProbeApp : Application
{
    private static readonly TimeSpan RenderDuration = TimeSpan.FromSeconds(8);
    private Window? _window;
    private string _logPath = string.Empty;

    private const uint WsChild = 0x40000000;
    private const uint WsVisible = 0x10000000;
    private static readonly nint HwndTop = 0;

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(
        uint exStyle, string className, string? windowName, uint style, int x, int y, int width, int height,
        nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int cx, int cy, uint flags);

    private void Log(string line) =>
        File.AppendAllText(_logPath, $"{DateTimeOffset.Now:O} {line}{Environment.NewLine}");

    private static string ResolveLogPath()
    {
        try
        {
            return Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "probe.log");
        }
        catch (Exception)
        {
            return Environment.GetEnvironmentVariable("PROBE_LOG")
                ?? Path.Combine(AppContext.BaseDirectory, "probe.log");
        }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _logPath = ResolveLogPath();
        File.WriteAllText(_logPath, string.Empty);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log($"PROBE_RESULT: FAIL unhandled {e.ExceptionObject}");
        try
        {
            bool packaged;
            try { _ = Windows.ApplicationModel.Package.Current.Id; packaged = true; }
            catch (Exception) { packaged = false; }
            Log($"Starting; runtime {RuntimeInformation.FrameworkDescription}, process {RuntimeInformation.ProcessArchitecture}, packaged {packaged}");

            _window = new Window { Title = "ProGPU WinAppSDK Probe" };
            _window.AppWindow.Resize(new Windows.Graphics.SizeInt32(800, 600));
            _window.Activate();

            // Let WinUI show the window before Dawn creates its swap chain for the HWND.
            DispatcherQueueTimer startTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
            startTimer.Interval = TimeSpan.FromMilliseconds(500);
            startTimer.IsRepeating = false;
            startTimer.Tick += (_, _) => StartRendering();
            startTimer.Start();
        }
        catch (Exception ex)
        {
            Log($"PROBE_RESULT: FAIL {ex}");
            Exit();
        }
    }

    private void StartRendering()
    {
        DawnNativeWindowSource? source = null;
        DawnGpuContext? context = null;
        DawnNativePresentationSurface? surface = null;
        try
        {
            nint topLevel = WindowNative.GetWindowHandle(_window);
            var size = _window!.AppWindow.ClientSize;
            Log($"Top-level HWND 0x{topLevel:X}, client {size.Width}x{size.Height}");
            // A swap chain on the top-level HWND is hidden behind WinUI's own composition (first run: Dawn rendered
            // 61 fps, the screenshot showed no probe color), so host the native content in a child HWND on top.
            nint hwnd = CreateWindowExW(0, "STATIC", null, WsChild | WsVisible, 0, 0, size.Width, size.Height, topLevel, 0, 0, 0);
            if (hwnd == 0)
            {
                throw new InvalidOperationException($"CreateWindowEx failed: {Marshal.GetLastWin32Error()}");
            }
            SetWindowPos(hwnd, HwndTop, 0, 0, size.Width, size.Height, 0x0040 /* SWP_SHOWWINDOW */);
            Log($"Child HWND 0x{hwnd:X}");
            source = DawnNativeWindowSource.CreateWin32(hwnd);
            Log($"Dawn native library available: {DawnGpuContext.IsNativeLibraryAvailable()}");
            context = DawnGpuContext.CreateNativePresentation(source);
            Log($"Dawn device created; {context.DescribeAdapter()}");
            surface = context.CreatePresentationSurface(source);
            Log($"Presentation surface created, format {surface.Format}");

            uint width = (uint)Math.Max(1, size.Width);
            uint height = (uint)Math.Max(1, size.Height);
            var magenta = new Silk.NET.WebGPU.Color { R = 1.0, G = 0.0, B = 1.0, A = 1.0 };
            int frames = 0;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Log("Rendering loop started");

            DispatcherQueueTimer frameTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
            frameTimer.Interval = TimeSpan.FromMilliseconds(4);
            frameTimer.IsRepeating = true;
            frameTimer.Tick += (_, _) =>
            {
                try
                {
                    if (clock.Elapsed < RenderDuration)
                    {
                        using DawnNativePresentationFrame frame = surface!.Acquire(width, height);
                        frame.Texture.ClearRenderTarget(magenta);
                        frame.Complete(renderSucceeded: true);
                        frames++;
                        return;
                    }

                    frameTimer.Stop();
                    Log($"Rendered {frames} frames in {clock.Elapsed.TotalSeconds:F1} s ({frames / clock.Elapsed.TotalSeconds:F0} fps)");
                    Log($"PROBE_RESULT: OK frames={frames}");
                }
                catch (Exception ex)
                {
                    frameTimer.Stop();
                    Log($"PROBE_RESULT: FAIL {ex}");
                }

                surface?.Dispose();
                context?.Dispose();
                source?.Dispose();
                Exit();
            };
            frameTimer.Start();
        }
        catch (Exception ex)
        {
            Log($"PROBE_RESULT: FAIL {ex}");
            surface?.Dispose();
            context?.Dispose();
            source?.Dispose();
            Exit();
        }
    }
}
