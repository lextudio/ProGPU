using ProGPU.Backend;
using ProGPU.Scene;
using Silk.NET.WebGPU;
using Xunit;

namespace ProGPU.Tests;

public sealed class MsaaTextureUsageTests
{
    [Fact]
    public void DawnMultisampledTargetIsATransientAttachment()
    {
        TextureUsage usage = Compositor.GetMsaaTextureUsage(WgpuBackendKind.DawnNative);

        Assert.Equal(0x20u, (uint)Compositor.DawnTransientAttachmentUsage);
        Assert.Equal(TextureUsage.RenderAttachment | Compositor.DawnTransientAttachmentUsage, usage);
    }

    [Theory]
    [InlineData(WgpuBackendKind.SilkNative)]
    [InlineData(WgpuBackendKind.BrowserWebGpu)]
    public void OtherBackendsKeepAPlainRenderAttachment(WgpuBackendKind backendKind)
    {
        Assert.Equal(TextureUsage.RenderAttachment, Compositor.GetMsaaTextureUsage(backendKind));
    }
}
