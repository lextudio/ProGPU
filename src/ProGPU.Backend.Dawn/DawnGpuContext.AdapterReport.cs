using System.Globalization;
using W = WebGpuSharp;
using WebGpuSharp.FFI;

namespace ProGPU.Backend.Dawn;

public sealed unsafe partial class DawnGpuContext
{
    /// <summary>
    /// One-line identity of the Dawn adapter that backs this context (device name, driver description, vendor and
    /// device ids, adapter type, backend). Diagnostic only; it tells a real GPU from the software WARP adapter.
    /// </summary>
    public string DescribeAdapter()
    {
        var information = new AdapterInfoFFI();
        try
        {
            if (Adapter.GetInfo(&information) != W.Status.Success)
            {
                return "adapter info unavailable";
            }

            return string.Create(
                CultureInfo.InvariantCulture,
                $"device '{Message(information.Device)}', description '{Message(information.Description)}', " +
                $"vendor 0x{information.VendorID:X4}, deviceId 0x{information.DeviceID:X4}, " +
                $"type {information.AdapterType}, backend {information.BackendType}");
        }
        finally
        {
            WebGPU_FFI.AdapterInfoFreeMembers(information);
        }
    }
}
