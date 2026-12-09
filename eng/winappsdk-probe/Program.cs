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
            nint hwnd = WindowNative.GetWindowHandle(_window);
            var size = _window!.AppWindow.ClientSize;
            Log($"HWND 0x{hwnd:X}, client {size.Width}x{size.Height}");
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
