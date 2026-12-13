using System;
using System.IO;
using System.Runtime.InteropServices;
using ProGPU.Backend.Dawn;
using Windows.ApplicationModel.Core;
using Windows.Storage;
using Windows.UI.Core;

namespace ProGPU.UwpProbe;

// Experiment: present Dawn D3D12 frames to a UWP CoreWindow, and record the outcome in
// LocalState\probe.log so a CI job (or Device Portal on an Xbox) can read it back.
public static class Program
{
    [MTAThread]
    public static void Main() => CoreApplication.Run(new ProbeViewSource());
}

internal sealed class ProbeViewSource : IFrameworkViewSource
{
    public IFrameworkView CreateView() => new ProbeView();
}

internal sealed class ProbeView : IFrameworkView
{
    // The probe renders for this long so that a CI job can screenshot the window while frames are on screen.
    private static readonly TimeSpan MaxDuration = TimeSpan.FromSeconds(60);
    // After the slow first frames (pipeline compilation under software rendering) the scene runs this long, so a CI
    // screenshot sees it.
    private static readonly TimeSpan SteadyDuration = TimeSpan.FromSeconds(8);
    private CoreWindow? _window;

    public void Initialize(CoreApplicationView applicationView)
    {
    }

    public void SetWindow(CoreWindow window) => _window = window;

    public void Load(string entryPoint)
    {
    }

    public void Run()
    {
        string logPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, "probe.log");
        File.WriteAllText(logPath, string.Empty);
        void Log(string line) =>
            File.AppendAllText(logPath, $"{DateTimeOffset.Now:O} {line}{Environment.NewLine}");

        AppDomain.CurrentDomain.UnhandledException +=
            (_, e) => Log($"PROBE_RESULT: FAIL unhandled {e.ExceptionObject}");
        try
        {
            Log($"Starting; runtime {RuntimeInformation.FrameworkDescription}, process {RuntimeInformation.ProcessArchitecture}");
            CoreWindow window = _window ?? throw new InvalidOperationException("SetWindow was not called.");
            window.Activate();
            Log($"CoreWindow bounds {window.Bounds.Width}x{window.Bounds.Height}");
            try
            {
                var display = Windows.Graphics.Display.DisplayInformation.GetForCurrentView();
                Log($"Display: RawPixelsPerViewPixel {display.RawPixelsPerViewPixel}, LogicalDpi {display.LogicalDpi}, ResolutionScale {display.ResolutionScale}");
            }
            catch (Exception ex)
            {
                Log($"Display information unavailable: {ex.Message}");
            }

            // Input the CI script injects with the real mouse and keyboard (a gamepad on Xbox arrives as VirtualKey.Gamepad*).
            window.PointerPressed += (_, e) => Log($"INPUT pointer pressed at {e.CurrentPoint.Position.X:F0},{e.CurrentPoint.Position.Y:F0}");
            window.KeyDown += (_, e) => Log($"INPUT key down {e.VirtualKey}");
            int frames = PresentFrames(window, Log);
            Log($"PROBE_RESULT: OK frames={frames}");
        }
        catch (Exception ex)
        {
            Log($"PROBE_RESULT: FAIL {ex}");
        }
        finally
        {
            CoreApplication.Exit();
        }
    }

    public void Uninitialize()
    {
    }

    private static int PresentFrames(CoreWindow window, Action<string> log)
    {
        // The CoreWindow object's IInspectable pointer; Dawn queries what it needs from it.
        nint coreWindow = WinRT.MarshalInspectable<CoreWindow>.FromManaged(window);
        try
        {
            LogUser32(log);
            using DawnNativeWindowSource source = DawnNativeWindowSource.CreateCoreWindow(coreWindow);
            log($"Dawn native library available: {DawnGpuContext.IsNativeLibraryAvailable()}");
            using DawnGpuContext context = DawnGpuContext.CreateNativePresentation(source);
            log($"Dawn device created; {context.DescribeAdapter()}");
            using DawnNativePresentationSurface surface = context.CreatePresentationSurface(source);
            log($"Presentation surface created, format {surface.Format}");

            using var scene = new ProGPU.Probe.ProbeScene(context, "ProGPU on a UWP CoreWindow");
            uint width = 0, height = 0;
            int frames = 0;
            TimeSpan? steadyAt = null;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            log("Rendering loop started");
            while (clock.Elapsed < MaxDuration && (steadyAt is null || clock.Elapsed - steadyAt < SteadyDuration))
            {
                window.Dispatcher.ProcessEvents(CoreProcessEventsOption.ProcessAllIfPresent);
                uint w = (uint)Math.Max(1, window.Bounds.Width);
                uint h = (uint)Math.Max(1, window.Bounds.Height);
                if (w != width || h != height)
                {
                    width = w;
                    height = h;
                    log($"Surface size {width}x{height}");
                }

                using DawnNativePresentationFrame frame = surface.Acquire(width, height);
                scene.Render(frame, width, height);
                frame.Complete(renderSucceeded: true);
                frames++;
                if (frames <= 5) log($"Frame {frames} done at {clock.Elapsed.TotalMilliseconds:F0} ms");
                if (frames == 5)
                {
                    steadyAt = clock.Elapsed;
                    log("Scene steady");
                }
            }

            log($"Rendered {frames} frames in {clock.Elapsed.TotalSeconds:F1} s ({frames / clock.Elapsed.TotalSeconds:F0} fps)");
            return frames;
        }
        finally
        {
            Marshal.Release(coreWindow);
        }
    }

    // The bundled Dawn imports user32.dll (IsWindow only). An Xbox app container may not provide it.
    private static void LogUser32(Action<string> log)
    {
        bool loaded = NativeLibrary.TryLoad("user32.dll", out nint module);
        bool found = loaded && NativeLibrary.TryGetExport(module, "IsWindow", out _);
        log($"user32.dll loadable: {loaded}; IsWindow exported: {found}");
    }
}
