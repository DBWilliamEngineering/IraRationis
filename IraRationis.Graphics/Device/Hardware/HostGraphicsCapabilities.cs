// /*
//  * @file HostGraphicsCapabilities.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Device\Hardware\HostGraphicsCapabilities.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Device.Hardware.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.Device.Hardware;

public static unsafe class HostGraphicsCapabilities
{
    private static HostGraphicsCapabilitySnapshot? _current;

    public static HostGraphicsCapabilitySnapshot? Current
    {
        get
        {
            return Volatile.Read(location: ref _current);
        }
    }

    internal static HostGraphicsCapabilitySnapshot Capture(
        nint selectedAdapter,
        string adapterName,
        in DXGI_ADAPTER_DESC1 description,
        uint raytracingTierProbeResult,
        uint shaderModel65ProbeResult)
    {
        var queryResult = QueryLocalMemoryBudget(
            selectedAdapter: selectedAdapter,
            memoryBudget: out var localMemoryBudget);

        // IDXGIAdapter::CheckInterfaceSupport(IDXGIDevice) returns the UMD package version.
        // D3D12 still validates every cached pipeline blob on acquisition.
        var driverVersion = QueryDriverVersion(adapter: selectedAdapter);

        var capabilities = new HostGraphicsCapabilitySnapshot
        {
            PipelineDriverIdentity
                = $"{description.SubSysId:X8}-{description.Revision:X8}-{driverVersion}-{Environment.OSVersion.Version}",
            AdapterName = adapterName,
            VendorId = description.VendorId,
            DeviceId = description.DeviceId,
            DedicatedVideoMemoryBytes = description.DedicatedVideoMemory,
            DedicatedSystemMemoryBytes = description.DedicatedSystemMemory,
            SharedSystemMemoryBytes = description.SharedSystemMemory,
            LocalMemoryBudget = localMemoryBudget,
            LocalMemoryQueryResult = queryResult,
            RaytracingTierProbeResult = raytracingTierProbeResult,
            ShaderModel65ProbeResult = shaderModel65ProbeResult,
            CapturedAtUtc = DateTimeOffset.UtcNow
        };

        Volatile.Write(
            location: ref _current,
            value: capabilities);

        return capabilities;
    }

    private static string QueryDriverVersion(
        nint adapter)
    {
        if (adapter == 0)
        {
            return "unknown";
        }

        var iid = new Guid(g: "54ec77fa-1377-44e6-8c32-88fd5f44c84c");
        long version = 0;
        var table = *(nint**)adapter;
        var query = (delegate* unmanaged[Stdcall]<nint, Guid*, long*, int>)table[9];

        var result = query(
            adapter,
            &iid,
            &version);

        return result >= 0
            ? unchecked((ulong)version).ToString(format: "X16")
            : "unknown";
    }

    private static int QueryLocalMemoryBudget(
        nint selectedAdapter,
        out GraphicsMemoryBudgetSnapshot? memoryBudget)
    {
        const int pointerError = unchecked((int)0x80004003);

        memoryBudget = null;

        if (selectedAdapter == 0)
        {
            return pointerError;
        }

        var adapterId = new Guid(g: "645967A4-1392-4310-A798-8053CE3E93FD");
        void* adapterInterface = null;

        var queryResult = (int)((IDXGIAdapter1*)selectedAdapter)->QueryInterface(
            riid: &adapterId,
            ppvObject: &adapterInterface);

        if (queryResult < 0)
        {
            return queryResult;
        }

        if (adapterInterface == null)
        {
            return pointerError;
        }

        var budgetAdapter = (IDXGIAdapter3*)adapterInterface;

        try
        {
            var memoryInformation = default(DXGI_QUERY_VIDEO_MEMORY_INFO);

            queryResult = budgetAdapter->QueryVideoMemoryInfo(
                NodeIndex: 0,
                MemorySegmentGroup: DXGI_MEMORY_SEGMENT_GROUP.DXGI_MEMORY_SEGMENT_GROUP_LOCAL,
                pVideoMemoryInfo: &memoryInformation);

            if (queryResult >= 0)
            {
                memoryBudget = new GraphicsMemoryBudgetSnapshot(
                    budgetBytes: memoryInformation.Budget,
                    currentUsageBytes: memoryInformation.CurrentUsage);
            }

            return queryResult;
        }
        finally
        {
            _ = budgetAdapter->Release();
        }
    }
}
