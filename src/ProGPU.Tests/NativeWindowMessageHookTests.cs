using ProGPU.Backend;
using Xunit;

namespace ProGPU.Tests;

public sealed class NativeWindowMessageHookTests
{
    [Fact]
    public void HookConsumesOnlyWhenItReturnsTrue()
    {
        NativeWindowMessageHook consume = (nint h, uint m, nint w, nint l, out nint result) =>
        {
            result = 42;
            return true;
        };
        NativeWindowMessageHook fallThrough = (nint h, uint m, nint w, nint l, out nint result) =>
        {
            result = 0;
            return false;
        };

        Assert.True(NativeWindowMessageHookDispatch.TryInvoke(
            consume, 1, 0x003D, 0, 0, out nint consumed));
        Assert.Equal(42, consumed);
        Assert.False(NativeWindowMessageHookDispatch.TryInvoke(
            fallThrough, 1, 0x003D, 0, 0, out nint passed));
        Assert.Equal(0, passed);
        Assert.False(NativeWindowMessageHookDispatch.TryInvoke(
            null, 1, 0x003D, 0, 0, out _));
    }

    [Fact]
    public void ControllerStateKeepsPendingAndClearsRejectedHooks()
    {
        NativeWindowMessageHook hook = (nint h, uint m, nint w, nint l, out nint result) =>
        {
            result = 0;
            return false;
        };
        var state = new NativeWindowMessageHookState();
        Assert.True(state.Set(hook, install: null));
        Assert.Same(hook, state.Hook);

        Assert.True(state.Set(hook, _ => true));
        Assert.Same(hook, state.Hook);

        Assert.False(state.Set(hook, _ => false));
        Assert.Null(state.Hook);
    }

    [Fact]
    public void HookExceptionFallsThrough()
    {
        NativeWindowMessageHook throwing = (nint h, uint m, nint w, nint l, out nint result) =>
        {
            result = 7;
            throw new InvalidOperationException("hook failed");
        };

        Assert.False(NativeWindowMessageHookDispatch.TryInvoke(
            throwing, 1, 0x003D, 0, 0, out nint result));
        Assert.Equal(0, result);
    }
}
