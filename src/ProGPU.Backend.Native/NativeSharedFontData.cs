using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ProGPU.Backend.Native;

/// <summary>Keeps font bytes pinned while the native text engine reads them.</summary>
internal static unsafe class NativeSharedFontData
{
    private sealed class Pinned(ReadOnlyMemory<byte> data)
    {
        // A memory manager may own the bytes: keep it alive together with its handle.
        private readonly ReadOnlyMemory<byte> _data = data;
        private MemoryHandle _handle = data.Pin();

        internal byte* Pointer => (byte*)_handle.Pointer;

        internal void Unpin()
        {
            _handle.Dispose();
            GC.KeepAlive(_data.Length);
        }
    }

    internal static nint Pin(ReadOnlyMemory<byte> data, out byte* pointer)
    {
        var pinned = new Pinned(data);
        try
        {
            pointer = pinned.Pointer;
            return GCHandle.ToIntPtr(GCHandle.Alloc(pinned));
        }
        catch
        {
            pinned.Unpin();
            throw;
        }
    }

    internal static void Free(nint owner)
    {
        GCHandle handle = GCHandle.FromIntPtr(owner);
        var pinned = (Pinned)handle.Target!;
        handle.Free();
        pinned.Unpin();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    internal static void Release(nint owner) => Free(owner);
}
