using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace ProGPU.Backend;

/// <summary>
/// Puts <see cref="ShaderDiskCache"/> between wgpu-native and the shader compiler of Windows. FXC needs seconds for the
/// shaders of a first frame on a small machine, and wgpu-native 0.19 has no pipeline cache for D3D12.
/// </summary>
/// <remarks>
/// wgpu-native imports a single function of the compiler, <c>D3DCompile</c>. <see cref="Install"/> replaces that entry in
/// the import table of our own copy of wgpu-native; the compiler itself and other modules of the process stay as they
/// are. When anything is not as expected, nothing is replaced and shaders are compiled as before. DXC and Dawn load
/// their compilers themselves and are not covered.
/// </remarks>
internal static unsafe partial class D3DCompileCache
{
    private const string CompilerLibrary = "d3dcompiler_47.dll";
    private const uint DebugFlag = 1; // D3DCOMPILE_DEBUG: the result contains the name of the source.
    private const uint PageReadWrite = 4;

    private static ShaderDiskCache? s_cache;
    private static byte[] s_compilerIdentity = [];
    private static delegate* unmanaged<byte*, nuint, byte*, void*, void*, byte*, byte*, uint, uint, void**, void**, int> s_compile;
    private static delegate* unmanaged<nuint, void**, int> s_createBlob;

    /// <summary>Called once, right after wgpu-native was loaded and before it creates an instance.</summary>
    [SupportedOSPlatform("windows")]
    internal static void Install(nint wgpuLibrary)
    {
        try
        {
            if (!Environment.Is64BitProcess || ShaderDiskCache.CreateDefault() is not { } cache)
                return;
            void** slot = FindImport((byte*)wgpuLibrary, CompilerLibrary, "D3DCompile");
            // Loaded already as a dependency of wgpu-native; the handle keeps it for the life of the process.
            if (slot == null || !NativeLibrary.TryLoad(CompilerLibrary, out nint compiler) ||
                !NativeLibrary.TryGetExport(compiler, "D3DCreateBlob", out nint createBlob) ||
                !TryGetIdentity(compiler, out byte[] identity))
                return;

            s_cache = cache;
            s_compilerIdentity = identity;
            s_createBlob = (delegate* unmanaged<nuint, void**, int>)createBlob;
            s_compile = (delegate* unmanaged<byte*, nuint, byte*, void*, void*, byte*, byte*, uint, uint, void**, void**, int>)*slot;
            delegate* unmanaged<byte*, nuint, byte*, void*, void*, byte*, byte*, uint, uint, void**, void**, int> replacement = &Compile;
            if (!VirtualProtect(slot, (nuint)sizeof(void*), PageReadWrite, out uint protection))
                return;
            Volatile.Write(ref *(nint*)slot, (nint)replacement);
            VirtualProtect(slot, (nuint)sizeof(void*), protection, out _);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or DllNotFoundException
            or EntryPointNotFoundException or BadImageFormatException)
        {
            // Without the cache shaders are only compiled again.
        }
    }

    [UnmanagedCallersOnly]
    private static int Compile(byte* source, nuint sourceSize, byte* sourceName, void* defines, void* include,
        byte* entryPoint, byte* target, uint flags, uint effectFlags, void** code, void** errors)
    {
        // The name of the source is passed on but never read: wgpu-native does not end it with a zero.
        if (source == null || sourceSize > int.MaxValue || defines != null || include != null || entryPoint == null ||
            target == null || (flags & DebugFlag) != 0 || code == null)
            return s_compile(source, sourceSize, sourceName, defines, include, entryPoint, target, flags, effectFlags, code, errors);

        long started = Stopwatch.GetTimestamp();
        byte[]? key = null;
        try
        {
            key = CreateKey(s_compilerIdentity, new ReadOnlySpan<byte>(source, (int)sourceSize),
                MemoryMarshal.CreateReadOnlySpanFromNullTerminated(entryPoint),
                MemoryMarshal.CreateReadOnlySpanFromNullTerminated(target), flags, effectFlags);
            if (s_cache!.TryLoad(key) is { } stored)
            {
                void* blob = null;
                if (s_createBlob((nuint)stored.Length, &blob) >= 0 && blob != null)
                {
                    stored.CopyTo(new Span<byte>(GetBufferPointer(blob), stored.Length));
                    *code = blob;
                    if (errors != null)
                        *errors = null;
                    ProGpuBackendDiagnostics.ShaderTranslated(started, cached: true, (int)sourceSize);
                    return 0;
                }
            }
        }
        catch
        {
            // No exception may reach native code. The compiler answers instead.
        }

        int result = s_compile(source, sourceSize, sourceName, defines, include, entryPoint, target, flags, effectFlags, code, errors);
        try
        {
            if (result >= 0 && key != null && *code != null && GetBufferSize(*code) <= int.MaxValue)
                s_cache!.Store(key, new ReadOnlySpan<byte>(GetBufferPointer(*code), (int)GetBufferSize(*code)));
            ProGpuBackendDiagnostics.ShaderTranslated(started, cached: false, (int)sourceSize);
        }
        catch
        {
            // The shader is compiled; that it was not stored concerns only the next start.
        }
        return result;
    }

    /// <summary>The hash of all that the compiled shader depends on. Lengths separate the parts.</summary>
    internal static byte[] CreateKey(ReadOnlySpan<byte> compiler, ReadOnlySpan<byte> source, ReadOnlySpan<byte> entryPoint,
        ReadOnlySpan<byte> target, uint flags, uint effectFlags)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Append(hash, compiler);
        Append(hash, source);
        Append(hash, entryPoint);
        Append(hash, target);
        Append(hash, MemoryMarshal.AsBytes<uint>([flags, effectFlags]));
        return hash.GetHashAndReset();

        static void Append(IncrementalHash hash, ReadOnlySpan<byte> part)
        {
            hash.AppendData(BitConverter.GetBytes(part.Length));
            hash.AppendData(part);
        }
    }

    /// <summary>
    /// The entry of a function in the import table of a loaded 64-bit module, or null. The loader writes the address of
    /// the function there and the module calls through it.
    /// </summary>
    internal static void** FindImport(byte* module, string library, string function)
    {
        if (module == null || *(ushort*)module != 0x5A4D)
            return null;
        byte* header = module + *(int*)(module + 0x3C);
        byte* optional = header + 24;
        if (*(uint*)header != 0x4550 || *(ushort*)optional != 0x20B)
            return null;
        uint imports = *(uint*)(optional + 112 + 8);
        if (imports == 0)
            return null;
        // IMAGE_IMPORT_DESCRIPTOR: names, two times, name of the library, addresses.
        for (uint* descriptor = (uint*)(module + imports); descriptor[3] != 0; descriptor += 5)
        {
            if (descriptor[0] == 0 || !Matches(module + descriptor[3], library, ignoreCase: true))
                continue;
            ulong* names = (ulong*)(module + descriptor[0]);
            for (int index = 0; names[index] != 0; index++)
            {
                // The highest bit marks an import by number; a name follows a hint of two bytes.
                if ((names[index] >> 63) == 0 && Matches(module + names[index] + 2, function, ignoreCase: false))
                    return (void**)(module + descriptor[4]) + index;
            }
        }
        return null;
    }

    private static bool Matches(byte* name, string expected, bool ignoreCase)
    {
        ReadOnlySpan<byte> actual = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(name);
        return ignoreCase
            ? Ascii.EqualsIgnoreCase(actual, expected)
            : Ascii.Equals(actual, expected);
    }

    /// <summary>Version and size of the loaded compiler: an update of Windows may translate differently.</summary>
    [SupportedOSPlatform("windows")]
    private static bool TryGetIdentity(nint compiler, out byte[] identity)
    {
        identity = [];
        char* buffer = stackalloc char[1024];
        uint length = GetModuleFileName(compiler, buffer, 1024);
        if (length is 0 or >= 1024)
            return false;
        string path = new(buffer, 0, (int)length);
        FileVersionInfo version = FileVersionInfo.GetVersionInfo(path);
        identity = Encoding.UTF8.GetBytes(
            $"{version.FileMajorPart}.{version.FileMinorPart}.{version.FileBuildPart}.{version.FilePrivatePart}|{new FileInfo(path).Length}");
        return true;
    }

    // ID3DBlob: the three methods of IUnknown, GetBufferPointer, GetBufferSize.
    private static void* GetBufferPointer(void* blob) => ((delegate* unmanaged<void*, void*>)(*(void***)blob)[3])(blob);

    private static nuint GetBufferSize(void* blob) => ((delegate* unmanaged<void*, nuint>)(*(void***)blob)[4])(blob);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool VirtualProtect(void* address, nuint size, uint protection, out uint previous);

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleFileNameW", SetLastError = true)]
    private static partial uint GetModuleFileName(nint module, char* path, uint size);
}
