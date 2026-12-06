// /*
//  * @file Abi.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Abi.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Globalization;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int CreateResourceAtAddressSlot = 133;

    private static readonly Lock EvidenceGate = new();

    private static string? _evidencePath;

    private static readonly Dictionary<int, string> DeviceMethods = new()
    {
        [key: 7] = "GetNodeCount",
        [key: 8] = "CreateCommandQueue",
        [key: 9] = "CreateCommandAllocator",
        [key: 10] = "CreateGraphicsPipelineState",
        [key: 11] = "CreateComputePipelineState",
        [key: 12] = "CreateCommandList",
        [key: 13] = "CheckFeatureSupport",
        [key: 14] = "CreateDescriptorHeap",
        [key: 15] = "GetDescriptorHandleIncrementSize",
        [key: 16] = "CreateRootSignature",
        [key: 17] = "CreateConstantBufferView",
        [key: 18] = "CreateShaderResourceView",
        [key: 19] = "CreateUnorderedAccessView",
        [key: 20] = "CreateRenderTargetView",
        [key: 21] = "CreateDepthStencilView",
        [key: 22] = "CreateSampler",
        [key: 23] = "CopyDescriptors",
        [key: 24] = "CopyDescriptorsSimple",
        [key: 25] = "GetResourceAllocationInfo",
        [key: 26] = "GetCustomHeapProperties",
        [key: 27] = "CreateCommittedResource",
        [key: 28] = "CreateHeap",
        [key: 29] = "CreatePlacedResource",
        [key: 36] = "CreateFence",
        [key: 38] = "GetCopyableFootprints",
        [key: 39] = "CreateQueryHeap",
        [key: 41] = "CreateCommandSignature",
        [key: 48] = "CreateCommandQueueX",
        [key: CachedGraphicsPipelineSlot] = "CreateCachedGraphicsPipeline",
        [key: 61] = "CreateSamplerX",
        [key: 62] = "CreateComputePipelineX",
        [key: CachedComputePipelineSlot] = "CreateCachedComputePipeline",
        [key: 69] = "DebugErrorFilter",
        [key: 70] = "CreatePlacedSRV",
        [key: 71] = "CreatePlacedUAV",
        [key: 73] = "CreateCommandListX",
        [key: 74] = "RegisterPagePool",
        [key: 75] = "UnregisterPagePool",
        [key: 76] = "CreateCommittedResourceX",
        [key: 78] = "SetFrameInterval",
        [key: 79] = "ScheduleFrameEvent",
        [key: 80] = "WaitFrameEvent",
        [key: 81] = "GetFrameStatistics",
        [key: 86] = "CreatePipelineStateStream",
        [key: 108] = "GetResourceAllocationInfo2",
        [key: 127] = "CreateCommittedResource3",
        [key: CreateResourceAtAddressSlot] = nameof(CreateResourceAtAddress)
    };

    private static readonly Dictionary<int, string> ListMethods = new()
    {
        [key: 7] = "GetDevice",
        [key: 8] = "GetType",
        [key: 9] = "Close",
        [key: 10] = "Reset",
        [key: 12] = "DrawInstanced",
        [key: 13] = "DrawIndexedInstanced",
        [key: 14] = "Dispatch",
        [key: 15] = "CopyBufferRegion",
        [key: 16] = "CopyTextureRegion",
        [key: 17] = "CopyResource",
        [key: 19] = "ResolveSubresource",
        [key: 20] = "IASetPrimitiveTopology",
        [key: 21] = "RSSetViewports",
        [key: 22] = "RSSetScissorRects",
        [key: 23] = "OMSetBlendFactor",
        [key: 24] = "OMSetStencilRef",
        [key: 25] = "SetPipelineState",
        [key: 26] = "ResourceBarrier",
        [key: 28] = "BeginQuery",
        [key: 29] = "EndQuery",
        [key: 30] = "ResolveQueryData",
        [key: 32] = "SetDescriptorHeaps",
        [key: 33] = "SetComputeRootSignature",
        [key: 34] = "SetGraphicsRootSignature",
        [key: 35] = "SetComputeRootDescriptorTable",
        [key: 36] = "SetGraphicsRootDescriptorTable",
        [key: 37] = "SetComputeRoot32BitConstant",
        [key: 38] = "SetGraphicsRoot32BitConstant",
        [key: 39] = "SetComputeRoot32BitConstants",
        [key: 40] = "SetGraphicsRoot32BitConstants",
        [key: 41] = "SetComputeRootConstantBufferView",
        [key: 42] = "SetGraphicsRootConstantBufferView",
        [key: 43] = "SetComputeRootShaderResourceView",
        [key: 44] = "SetGraphicsRootShaderResourceView",
        [key: 45] = "SetComputeRootUnorderedAccessView",
        [key: 46] = "SetGraphicsRootUnorderedAccessView",
        [key: 47] = "IASetIndexBuffer",
        [key: 48] = "IASetVertexBuffers",
        [key: 50] = "OMSetRenderTargets",
        [key: 51] = "ClearDepthStencilView",
        [key: 52] = "ClearRenderTargetView",
        [key: 59] = "ExecuteIndirect",
        [key: 60] = "CopyMemory",
        [key: 68] = "DepthBounds",
        [key: 69] = "Write32",
        [key: 70] = "Write64",
        [key: 71] = "WaitValue32",
        [key: 72] = "WaitValue64",
        [key: 73] = "PixelShaderDepthOrder",
        [key: 78] = "DispatchX",
        [key: 83] = "CopyTextureRegionX",
        [key: 84] = "CopyResourceX",
        [key: 98] = "DispatchMeshX",
        [key: 99] = "DriverHint",
        [key: 124] = "ShadingRate",
        [key: 127] = "DispatchMesh",
        [key: 129] = "TopOfPipeSync",
        [key: 130] = "BottomOfPipeSync",
        [key: 137] = "ResetX"
    };

    private static readonly Dictionary<int, string> QueueMethods = new()
    {
        [key: 7] = "GetDevice",
        [key: 10] = "ExecuteCommandLists",
        [key: 11] = "SetMarker",
        [key: 12] = "BeginEvent",
        [key: 13] = "EndEvent",
        [key: 14] = "Signal",
        [key: 15] = "Wait",
        [key: 16] = "GetTimestampFrequency",
        [key: 26] = "GetDesc",
        [key: 29] = "CopyPageMappings",
        [key: 30] = "PresentX",
        [key: 32] = "Signal2X",
        [key: 33] = "ExecuteCommandListsX"
    };

    private static readonly Dictionary<int, string> ResourceMethods = new()
    {
        [key: 7] = "GetDevice",
        [key: 8] = "Map",
        [key: 9] = "Unmap",
        [key: 10] = "GetDesc",
        [key: 11] = "GetGPUVirtualAddress",
        [key: 14] = "GetHeapProperties"
    };

    private static readonly Dictionary<int, string> DescriptorHeapMethods = new()
    {
        [key: 7] = "GetDevice",
        [key: 8] = "GetDesc",
        [key: 9] = "GetCPUDescriptorHandleForHeapStart",
        [key: 10] = "GetGPUDescriptorHandleForHeapStart"
    };

    private static readonly Dictionary<int, string> QueryHeapMethods = new() { [key: 7] = "GetDevice" };

    private static readonly Dictionary<int, string>
        PipelineMethods = new()
        {
            [key: 7] = "GetDevice",
            [key: 8] = "GetCachedBlob"
        };

    private static readonly Dictionary<int, string> RootSignatureMethods = new() { [key: 7] = "GetDevice" };

    private static readonly Dictionary<int, string>
        HeapMethods = new() { [key: 7] = "GetDevice", [key: 8] = "GetDesc" };

    private static readonly Dictionary<int, string> FenceMethods = new()
    {
        [key: 7] = "GetDevice",
        [key: 8] = "GetCompletedValue",
        [key: 9] = "SetEventOnCompletion",
        [key: 10] = "Signal",
        [key: 11] = "GetCreationFlags",
        [key: 12] = "GetGPUVirtualAddress"
    };
    private static readonly Dictionary<int, string> AllocatorMethods = new()
    {
        [key: 7] = "GetDevice",
        [key: 8] = "Reset",
        [key: 9] = "AllocationCallback"
    };

    private static readonly Dictionary<int, string> DxgiDeviceMethods = new()
        { [key: 6] = "GetParent", [key: 7] = "GetAdapter" };

    private static readonly Dictionary<int, string> DxgiAdapterMethods =
        new()
        {
            [key: 6] = "GetParent",
            [key: 7] = "EnumOutputs",
            [key: 8] = "GetDesc"
        };
    private static readonly Dictionary<int, string> DxgiFactoryMethods =
        new()
        {
            [key: 7] = "EnumAdapters",
            [key: 12] = "EnumAdapters1"
        };
    private static readonly Dictionary<int, string> DxgiOutputMethods = new()
    {
        [key: 6] = "GetParent",
        [key: 21] = "GetDisplayModeListX"
    };

    private static string TableKind(
        nint table)
    {
        if (table == 0)
        {
            return "unknown-object";
        }

        return table == _deviceTable
            ? "device"
            : table == _queueOld
                ? "queue-old"
                : table == _queueNew
                    ? "queue-new"
                    : table == _allocatorTable
                        ? "allocator"
                        : table == _fenceTable
                            ? "fence"
                            : table == _listOld
                                ? "list-old"
                                : table == _listNew
                                    ? "list-new"
                                    : table == _resourceTable
                                        ? "resource"
                                        : table == _heapTable
                                            ? "heap"
                                            : table == _descriptorHeapTable
                                                ? "descriptor-heap"
                                                : table == _rootSignatureTable
                                                    ? "root-signature"
                                                    : table == _pipelineTable
                                                        ? "pipeline"
                                                        : table == _queryHeapTable
                                                            ? "query-heap"
                                                            : table == _commandSignatureTable
                                                                ? "command-signature"
                                                                : table == _dxgiDeviceTable
                                                                    ? "dxgi-device"
                                                                    : table == _dxgiAdapterTable
                                                                        ? "dxgi-adapter"
                                                                        : table == _dxgiFactoryTable
                                                                            ? "dxgi-factory"
                                                                            : table == _dxgiOutputTable
                                                                                ? "dxgi-output"
                                                                                : "unknown-object";
    }

    private static Dictionary<int, string>? Inventory(
        string kind)
    {
        return kind switch
        {
            "device" => DeviceMethods,
            "list-old" or "list-new" => ListMethods,
            "queue-old" or "queue-new" => QueueMethods,
            "resource" => ResourceMethods,
            "heap" => HeapMethods,
            "descriptor-heap" => DescriptorHeapMethods,
            "root-signature" => RootSignatureMethods,
            "pipeline" => PipelineMethods,
            "query-heap" => QueryHeapMethods,
            "command-signature" => QueryHeapMethods,
            "fence" => FenceMethods,
            "allocator" => AllocatorMethods,
            "dxgi-device" => DxgiDeviceMethods,
            "dxgi-adapter" => DxgiAdapterMethods,
            "dxgi-factory" => DxgiFactoryMethods,
            "dxgi-output" => DxgiOutputMethods,
            var _ => null
        };
    }

    private static string? MethodName(
        string kind,
        int index)
    {
        switch (kind)
        {
            case "list-new":

            {
                switch (index)
                {
                    case 142:

                        return "UnknownState_0x470";

                    case 146:

                        return "EnhancedBarrierGroups";

                    case 148:

                        return "AllocateUpload";
                }

                switch (index)
                {
                    case >= 61:

                        index -= 2;

                        break;

                    case >= 59:

                        return null;
                }

                break;
            }

            case "queue-new" when index >= 16:

                index -= 2;

                break;

            case "queue-new" when index >= 14:

                return null;
        }

        var methods = Inventory(kind: kind);

        return methods != null
            && methods.TryGetValue(
                key: index,
                value: out var method)
                ? method
                : null;
    }

    private static (string Name, nint Table, int Count)[] AllTables(
        nint deviceTable)
    {
        return
        [
            ("device", deviceTable, 160),
            ("queue-old", _queueOld, 36),
            ("queue-new", _queueNew, 36),
            ("list-old", _listOld, 160),
            ("list-new", _listNew, 160),
            ("allocator", _allocatorTable, 24),
            ("fence", _fenceTable, 24),
            ("resource", _resourceTable, 32),
            ("heap", _heapTable, 24),
            ("descriptor-heap", _descriptorHeapTable, 24),
            ("root-signature", _rootSignatureTable, 24),
            ("pipeline", _pipelineTable, 24),
            ("query-heap", _queryHeapTable, 24),
            ("command-signature", _commandSignatureTable, 24),
            ("dxgi-device", _dxgiDeviceTable, 32),
            ("dxgi-adapter", _dxgiAdapterTable, 24),
            ("dxgi-factory", _dxgiFactoryTable, 32),
            ("dxgi-output", _dxgiOutputTable, 32)
        ];
    }

    private static void ValidateTables(
        (string Name, nint Table, int Count)[] tables)
    {
        foreach ((var name, var table, var count) in tables)
        {
            if (table == 0)
            {
                throw new InvalidOperationException(message: $"ABI table '{name}' has not been initialized.");
            }

            if (count <= 0 || count > 160)
            {
                throw new InvalidOperationException(message: $"Invalid ABI table size for '{name}': {count}.");
            }

            for (var index = 0; index < count; index++)
            {
                if (((nint*)table)[index] == 0)
                {
                    throw new InvalidOperationException(message: $"Null ABI slot {name} 0x{index * 8:X}.");
                }
            }
        }
    }

    private static void ValidateRootSignatureRegistration(
        nint* device)
    {
        if (device[16]
            != (nint)(delegate* unmanaged[Stdcall]<nint, uint, byte*, nuint, Guid*, nint*, int>)&CreateRootSignature)
        {
            throw new InvalidOperationException(
                message: "ABI device slot 0x80 (CreateRootSignature) is not registered correctly.");
        }
    }

    // GPU-independent regression check; called before creating the host device in graphics-probe.
    internal static void VerifyAbiInitialization()
    {
        try
        {
            ValidateTables(tables: [("test-missing-table", 0, 24)]);

            throw new InvalidOperationException(message: "ABI validation accepted a null table.");
        }
        catch (InvalidOperationException exception) when (exception.Message
                                                          == "ABI table 'test-missing-table' has not been initialized.")
        {
            // Expected: report the missing interface before reading any pointer.
        }

        var emptySlot = (nint)0;

        try
        {
            ValidateTables(tables: [("test-null-slot", (nint)(&emptySlot), 1)]);

            throw new InvalidOperationException(message: "ABI validation accepted a null slot.");
        }
        catch (InvalidOperationException exception) when (exception.Message == "Null ABI slot test-null-slot 0x0.")
        {
            // Expected: report the interface and slot offset.
        }

        lock (Gate)
        {
            if (_deviceTable == 0)
            {
                InitializeTables();
            }

            ValidateTables(tables: AllTables(deviceTable: _deviceTable));
            ValidateRootSignatureRegistration(device: (nint*)_deviceTable);
            ValidateComputePipelineRegistration(device: (nint*)_deviceTable);
            ValidateQueryHeapRegistration(device: (nint*)_deviceTable);
            ValidateDeviceBatchRegistration(device: (nint*)_deviceTable);
            ValidateOptionalDeviceRegistration(device: (nint*)_deviceTable);
            ValidateCommandStateRegistration();
            ValidateCommandMemoryRegistration();
            ValidateBarrierRegistration();
            VerifyOptionalDeviceAbi(device: (nint*)_deviceTable);
            VerifyCommandStateAbi();
            VerifyCommandMemoryAbi();
            VerifyKnownListOperations();
        }
    }

    // Preflight constructs tables only. No graphics device, title mapping or title callbacks.
    public static void Preflight(
        TextWriter writer,
        string reportDirectory)
    {
        (string Name, nint Table, int Count)[] tables;

        lock (Gate)
        {
            if (_deviceTable == 0)
            {
                InitializeTables();
            }

            tables = AllTables(deviceTable: _deviceTable);

            ValidateTables(tables: tables);
            ValidateRootSignatureRegistration(device: (nint*)_deviceTable);
            ValidateComputePipelineRegistration(device: (nint*)_deviceTable);
            ValidateQueryHeapRegistration(device: (nint*)_deviceTable);
            ValidateDeviceBatchRegistration(device: (nint*)_deviceTable);
            ValidateOptionalDeviceRegistration(device: (nint*)_deviceTable);
            ValidateCommandStateRegistration();
            ValidateCommandMemoryRegistration();
            ValidateBarrierRegistration();
        }

        Directory.CreateDirectory(path: reportDirectory);

        _evidencePath = Path.Combine(
            path1: reportDirectory,
            path2: "blocking-slots.tsv");

        var reportPath = Path.Combine(
            path1: reportDirectory,
            path2: "graphics-abi.tsv");

        var rows = new List<string> { "interface\tslot\toffset\tmethod\tstatus" };

        foreach ((var kind, var table, var count) in tables)
        {
            var registered = 0;
            var known = 0;
            var knownRegistered = 0;

            for (var index = 0; index < count; index++)
            {
                var pointer = ((nint*)table)[index];

                if (pointer == 0)
                {
                    throw new InvalidOperationException(message: $"Null ABI slot {kind} 0x{index * 8:X}.");
                }

                var bound = pointer != MissingAddress(index: index);

                var method = MethodName(
                    kind: kind,
                    index: index);

                if (bound)
                {
                    registered++;
                }

                if (method != null)
                {
                    known++;

                    if (bound)
                    {
                        knownRegistered++;
                    }
                }

                var cpuOnly = kind == "descriptor-heap"
                    || kind == "resource"
                    || kind == "heap"
                    || kind == "root-signature"
                    || kind == "pipeline"
                    || kind == "query-heap"
                    || kind == "command-signature"
                    || (kind == "device"
                        && index is 10
                            or 38
                            or 41
                            or 86
                            or 108
                            or 39
                            or 11
                            or 62
                            or 14
                            or 16
                            or 17
                            or 18
                            or 19
                            or 20
                            or 21
                            or 22
                            or 23
                            or 24
                            or 27
                            or 28
                            or 29
                            or 61
                            or 70
                            or 71
                            or 76
                            or 127
                            or CreateResourceAtAddressSlot);

                var status = !bound
                    ? "missing"
                    : CommandOperationsStatus(
                        kind: kind,
                        slot: index)
                    ?? BarrierStatus(
                        kind: kind,
                        slot: index)
                    ?? CommandMemoryStatus(
                        kind: kind,
                        slot: index)
                    ?? CommandStateStatus(
                        kind: kind,
                        slot: index)
                    ?? OptionalDeviceStatus(
                        kind: kind,
                        index: index)
                    ?? (cpuOnly
                        ? "registered-cpu-only"
                        : "registered-unverified");

                rows.Add(item: $"{kind}\t{index}\t0x{index * 8:X}\t{method ?? "(unnamed)"}\t{status}");
            }

            writer.WriteLine(
                value:
                $"[abi] {kind,-14}: {registered}/{count} registered; {knownRegistered}/{known} named methods registered.");
        }

        File.WriteAllLines(
            path: reportPath,
            contents: rows);

        if (File.Exists(path: _evidencePath))
        {
            var seen = new HashSet<(string, int)>();

            foreach (var fields in
                     File
                         .ReadLines(path: _evidencePath)
                         .Select(selector: static line => line.Split(separator: '\t')))
            {
                if (fields.Length < 4
                    || !int.TryParse(
                        s: fields[2],
                        style: NumberStyles.None,
                        provider: CultureInfo.InvariantCulture,
                        result: out var slot)
                    || !seen.Add(item: (fields[1], slot)))
                {
                    continue;
                }

                var current =
                    tables.FirstOrDefault(predicate: item => item.Name == fields[1]);

                var status =
                    current.Table != 0
                    && slot >= 0
                    && slot < current.Count
                    && ((nint*)current.Table)[slot] != MissingAddress(index: slot)
                        ? CommandStateStatus(
                            kind: fields[1],
                            slot: slot)
                        ?? OptionalDeviceStatus(
                            kind: fields[1],
                            index: slot)
                        ?? "now registered (unverified)"
                        : "still missing/unknown";

                writer.WriteLine(value: $"[abi] Previous blocker: {fields[1]} 0x{slot * 8:X} {fields[3]}: {status}.");
            }
        }

        writer.WriteLine(value: $"[abi] Report: {reportPath}");

        writer.WriteLine(
            value:
            "[abi] Coverage counts registrations, not functional parity or methods the selected title necessarily calls.");
    }

    private static void Trap(
        int index,
        nint first,
        nint second)
    {
        // Hidden aggregate return pointers can precede this. Do not dereference unrecognized arguments.
        if (!LiveObjects.TryGetValue(
                key: first,
                value: out var table))
        {
            _ = LiveObjects.TryGetValue(
                key: second,
                value: out table);
        }

        var kind = TableKind(table: table);

        var method = MethodName(
                kind: kind,
                index: index)
            ?? "unknown method";

        var path = _evidencePath;

        if (path != null)
        {
            try
            {
                lock (EvidenceGate)
                {
                    File.AppendAllText(
                        path: path,
                        contents:
                        $"{DateTime.UtcNow:O}\t{kind}\t{index.ToString(provider: CultureInfo.InvariantCulture)}\t{method}\n");
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine(value: $"[abi] Could not persist blocker: {exception.Message}");
            }
        }

        Environment.FailFast(
            message: $"[graphics] Unsupported console graphics {kind} slot 0x{index * 8:X} ({method}, C#).");
    }
}
