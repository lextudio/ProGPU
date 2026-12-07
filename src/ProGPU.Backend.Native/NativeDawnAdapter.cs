using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ProGPU.Backend.Dawn;
using Silk.NET.WebGPU;

namespace ProGPU.Backend.Native;

/// <summary>
/// Creates and describes the separately packaged provider-resolved Dawn renderer.
/// </summary>
/// <remarks>
/// The caller retains device/canvas ownership in <see cref="DawnGpuContext"/>.
/// This adapter borrows the process-pinned module selected by that same typed
/// Dawn context and never independently loads a provider or owns an OS surface.
/// </remarks>
public static unsafe class NativeDawnAdapter
{
    public const uint AdapterAbiVersion = 1;
    public const uint RequiredProviderAbiVersion = 2;
    public const uint BackendAbi = 2;

    /// <summary>
    /// Registers the mobile import resolver when this assembly loads, before any
    /// P/Invoke in it runs: the text, geometry and document imports in
    /// <see cref="NativeMethods"/> may be called before this type is touched.
    /// </summary>
    [ModuleInitializer]
    internal static void RegisterMobileImportResolver()
    {
        if (OperatingSystem.IsIOS() || OperatingSystem.IsMacCatalyst() ||
            OperatingSystem.IsAndroid())
        {
            NativeLibrary.SetDllImportResolver(
                typeof(NativeDawnAdapter).Assembly,
                ResolveNativeRendererImport);
        }
    }

    /// <summary>
    /// Creates the C++ renderer over the exact device and procedure exports
    /// owned by an existing typed Dawn context.
    /// </summary>
    public static NativeCompositor CreateCompositor(
        DawnGpuContext context,
        TextureFormat targetFormat)
    {
        ArgumentNullException.ThrowIfNull(context);
        GetInfo();
        nint module = context.GetNativeProviderModule();
        DawnNativeDeviceHandles handles = context.GetNativeDeviceHandles();
        return NativeCompositor.CreateDawn(
            context.Context,
            targetFormat,
            handles.Instance,
            handles.Device,
            handles.Queue,
            module,
            (nint)(delegate* unmanaged[Cdecl]<nint, byte*, nint>)&ResolveDawnProc);
    }

    /// <summary>
    /// Recreates a lost C++ renderer on a replacement typed Dawn device while
    /// preserving its immutable CPU scene snapshot transactionally.
    /// </summary>
    public static NativeCompositor RecreateCompositor(
        NativeCompositor source,
        DawnGpuContext replacementContext)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(replacementContext);
        nint module = replacementContext.GetNativeProviderModule();
        DawnNativeDeviceHandles handles =
            replacementContext.GetNativeDeviceHandles();
        return source.RecreateDawn(
            replacementContext.Context,
            handles.Instance,
            handles.Device,
            handles.Queue,
            module,
            (nint)(delegate* unmanaged[Cdecl]<nint, byte*, nint>)&ResolveDawnProc);
    }

    public static NativeRendererInfo GetInfo()
    {
        if (NativeDawnMethods.GetNativeAbiVersion() != NativeMethods.AbiVersion)
        {
            throw new NotSupportedException(
                "The loaded ProGPU Dawn adapter has an incompatible native ABI.");
        }
        if (NativeDawnMethods.GetAdapterAbiVersion() != AdapterAbiVersion)
        {
            throw new NotSupportedException(
                "The loaded ProGPU Dawn adapter has an incompatible adapter ABI.");
        }

        var info = new NativeMethods.EngineInfo
        {
            StructSize = (uint)Unsafe.SizeOf<NativeMethods.EngineInfo>()
        };
        if (NativeDawnMethods.GetInfo(&info) == 0 ||
            info.BackendAbi != BackendAbi)
        {
            throw new InvalidOperationException(
                "The ProGPU Dawn adapter did not return its expected backend identity.");
        }

        byte* namePointer = info.Name;
        string name = Marshal.PtrToStringUTF8((nint)namePointer) ?? string.Empty;
        return new NativeRendererInfo(
            info.AbiVersion,
            info.BackendAbi,
            (NativeRendererCapabilities)info.Capabilities,
            name);
    }

    /// <summary>
    /// Runs the provider-resolved C++ semantic stream validator without
    /// creating or mutating a GPU renderer.
    /// </summary>
    public static NativeSceneUpdateMetrics ValidateScene(
        ReadOnlySpan<byte> stream) =>
        NativeCompositor.ValidateScene(
            stream,
            NativeRendererInteropKind.Dawn);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ResolveDawnProc(nint context, byte* name)
    {
        if (context == 0 || name == null)
        {
            return 0;
        }
        try
        {
            string? symbol = Marshal.PtrToStringUTF8((nint)name);
            return symbol != null &&
                   NativeLibrary.TryGetExport(context, symbol, out nint address)
                ? address
                : 0;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>
    /// The mobile lane ships one C++ library, progpu_native_dawn, which also
    /// carries the engine behind <see cref="NativeMethods.LibraryName"/>
    /// (progpu_native): statically linked into the app on iOS, and
    /// libprogpu_native_dawn.so on Android. Map both import names to it.
    /// </summary>
    private static nint ResolveNativeRendererImport(
        string libraryName,
        System.Reflection.Assembly assembly,
        DllImportSearchPath? searchPath)
    {
        bool renderer = string.Equals(
            libraryName, NativeDawnMethods.LibraryName, StringComparison.Ordinal);
        bool engine = string.Equals(
            libraryName, NativeMethods.LibraryName, StringComparison.Ordinal);
        if (!renderer && !engine)
        {
            return 0;
        }
        if (OperatingSystem.IsIOS() || OperatingSystem.IsMacCatalyst())
        {
            return NativeLibrary.GetMainProgramHandle();
        }
        // Android: a separately shipped libprogpu_native.so still wins.
        if (engine &&
            NativeLibrary.TryLoad("libprogpu_native.so", out nint engineLibrary))
        {
            return engineLibrary;
        }
        return engine &&
               NativeLibrary.TryLoad("libprogpu_native_dawn.so", out nint library)
            ? library
            : 0;
    }
}
