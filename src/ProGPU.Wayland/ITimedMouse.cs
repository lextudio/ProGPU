namespace ProGPU.Wayland;

/// <summary>A mouse that tells when the pointer has left its window.</summary>
internal interface ILeavingMouse
{
    event Action? Left;
}

/// <summary>A mouse that knows when the button event it is raising took place.</summary>
internal interface ITimedMouse
{
    /// <summary>The time in the range of <see cref="Environment.TickCount"/>, or null for a release made up here.</summary>
    int? ButtonTime { get; }
}
