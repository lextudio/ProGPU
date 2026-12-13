using ProGPU.Backend.Native;

namespace ProGPU.RichText.Native;

internal static class NativeTextStatus
{
    public static void Check(NativeRendererStatus status)
    {
        if (status != NativeRendererStatus.Success)
            throw new InvalidOperationException($"Native rich-text operation failed: {status}.");
    }
}
