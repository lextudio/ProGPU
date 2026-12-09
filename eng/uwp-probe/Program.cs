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
    private const int FrameCount = 10;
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
            using DawnNativeWindowSource source = DawnNativeWindowSource.CreateCoreWindow(coreWindow);
            log($"Dawn native library available: {DawnGpuContext.IsNativeLibraryAvailable()}");
            using DawnGpuContext context = DawnGpuContext.CreateNativePresentation(source);
            log("Dawn device created");
            using DawnNativePresentationSurface surface = context.CreatePresentationSurface(source);
            log($"Presentation surface created, format {surface.Format}");

            uint width = (uint)Math.Max(1, window.Bounds.Width);
            uint height = (uint)Math.Max(1, window.Bounds.Height);
            for (int i = 0; i < FrameCount; i++)
            {
                using DawnNativePresentationFrame frame = surface.Acquire(width, height);
                frame.Complete(renderSucceeded: true);
            }

            return FrameCount;
        }
        finally
        {
            Marshal.Release(coreWindow);
        }
    }
}
