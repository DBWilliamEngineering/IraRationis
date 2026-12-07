// /*
//  * @file HostGraphicsCapabilitySnapshot.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Device\Hardware\Models\HostGraphicsCapabilitySnapshot.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Device.Hardware.Models;

public sealed record HostGraphicsCapabilitySnapshot
{
    public string PipelineDriverIdentity
    {
        get;

        init;
    } = "unknown";

    public required string AdapterName
    {
        get;

        init;
    }

    public required uint VendorId
    {
        get;

        init;
    }

    public required uint DeviceId
    {
        get;

        init;
    }

    public required ulong DedicatedVideoMemoryBytes
    {
        get;

        init;
    }

    public required ulong DedicatedSystemMemoryBytes
    {
        get;

        init;
    }

    public required ulong SharedSystemMemoryBytes
    {
        get;

        init;
    }

    public required GraphicsMemoryBudgetSnapshot? LocalMemoryBudget
    {
        get;

        init;
    }

    public required int LocalMemoryQueryResult
    {
        get;

        init;
    }

    public required uint RaytracingTierProbeResult
    {
        get;

        init;
    }

    public required uint ShaderModel65ProbeResult
    {
        get;

        init;
    }

    public required DateTimeOffset CapturedAtUtc
    {
        get;

        init;
    }
}
