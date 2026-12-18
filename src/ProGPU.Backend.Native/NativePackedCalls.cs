using System.Runtime.CompilerServices;

namespace ProGPU.Backend.Native;

/// <summary>
/// Passes the arguments of a native call in one array, for the imports whose argument lists are too long for the
/// browser. The Mono interpreter, the only way to run managed code there, passes at most 12 integer-class and 12
/// floating-point arguments to a native function (<c>INTERP_ICALL_TRAMP_IARGS</c>) and aborts on a longer list.
/// Each such import has a <c>_packed</c> twin in the engine (<c>progpu_native_packed_calls.cpp</c>) that takes the
/// same arguments, one per 8-byte slot in declaration order, and calls the original.
/// </summary>
internal static unsafe class NativePackedCalls
{
    /// <summary>
    /// True in the browser. <c>PROGPU_NATIVE_PACKED_CALLS=1</c> turns it on elsewhere, so that a desktop test run
    /// covers the packed entry points.
    /// </summary>
    internal static readonly bool Required =
        OperatingSystem.IsBrowser() ||
        Environment.GetEnvironmentVariable("PROGPU_NATIVE_PACKED_CALLS") == "1";

    /// <summary>
    /// Writes one argument that is passed by value: its bytes when it fits the slot, else its address. The engine
    /// reads the slot the same way, by the size of the parameter's type.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Write<T>(ulong* slot, T* value) where T : unmanaged
    {
        *slot = 0;
        if (sizeof(T) <= sizeof(ulong))
        {
            Unsafe.CopyBlockUnaligned(slot, value, (uint)sizeof(T));
        }
        else
        {
            *slot = (nuint)value;
        }
    }
}
