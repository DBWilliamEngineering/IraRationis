// /*
//  * @file D3D12MemoryProbeSession.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Diagnostics\Memory\D3D12MemoryProbeSession.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file        D3D12MemoryProbeSession.cs
 * @description Owns the D3D12 resources and GPU timing for one synthetic memory benchmark mode.
 * @author      Damon William
 * @date        2026-11-27
 */
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text;
using IraRationis.Cli.Diagnostics.Memory.Models;
using IraRationis.Memory.VirtualMemory;
using IraRationis.Memory.VirtualMemory.Models;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.D3D12_COMMAND_LIST_TYPE;
using static TerraFX.Interop.DirectX.D3D12_HEAP_TYPE;
using static TerraFX.Interop.DirectX.D3D12_RESOURCE_FLAGS;
using static TerraFX.Interop.DirectX.D3D12_RESOURCE_STATES;
using Win32 = TerraFX.Interop.Windows.Windows;

namespace IraRationis.Cli.Diagnostics.Memory;

internal sealed unsafe class D3D12MemoryProbeSession(
    MemoryResidency mode,
    ulong bytes) : IDisposable
{
    internal const int Unsupported = unchecked((int)0x887A0004);

    private const int OutOfMemory = unchecked((int)0x8007000E);

    private const int LaneCount = 256;

    private const int WordsPerLane = 16;

    private const int GroupWords = LaneCount * WordsPerLane;

    private const int GroupBytes = GroupWords * sizeof(uint);

    private const uint BeforeCopyTimestamp = 0;

    private const uint BeforeComputeTimestamp = 1;

    private const uint AfterComputeTimestamp = 2;

    private const uint TimestampCount = 3;

    private const uint TimestampBytes = TimestampCount * sizeof(ulong);

    private const uint InputRootIndex = 0;

    private const uint OutputRootIndex = 1;

    private const uint WaitSignaled = 0;

    private const uint FenceTimeoutMilliseconds = 30_000;

    private const uint FenceFailureExitCode = 3;

    private const uint ShaderOptimizationLevel3 = 1U << 15;

    private static readonly byte[] Shader = Encoding.UTF8.GetBytes(
        s: FormattableString.Invariant(
            formattable: $$"""
                           #define LANES {{LaneCount}}
                           #define WORDS_PER_LANE {{WordsPerLane}}
                           #define WORD_BYTES {{sizeof(uint)}}
                           ByteAddressBuffer inputData : register(t0);
                           RWByteAddressBuffer outputData : register(u0);
                           groupshared uint sums[LANES];

                           [numthreads(LANES, 1, 1)]
                           void main(uint3 group : SV_GroupID, uint lane : SV_GroupIndex)
                           {
                               uint total = 0;
                               [unroll]
                               for (uint word = 0; word < WORDS_PER_LANE; ++word)
                               {
                                   uint index = group.x * LANES * WORDS_PER_LANE + word * LANES + lane;
                                   total += inputData.Load(index * WORD_BYTES);
                               }

                               sums[lane] = total;
                               GroupMemoryBarrierWithGroupSync();
                               for (uint stride = LANES / 2; stride > 0; stride >>= 1)
                               {
                                   if (lane < stride) sums[lane] += sums[lane + stride];
                                   GroupMemoryBarrierWithGroupSync();
                               }

                               if (lane == 0) outputData.Store(group.x * WORD_BYTES, sums[0]);
                           }
                           """));

    private ComPtr<ID3D12CommandAllocator> _allocator;

    private ComPtr<ID3D12GraphicsCommandList> _commands;

    private HANDLE _completion;

    private void* _cpuAddress;

    private ComPtr<ID3D12Device> _device;

    private ComPtr<ID3D12Heap> _existingHeap;

    private ComPtr<ID3D12Fence> _fence;

    private ulong _fenceValue;

    private ComPtr<ID3D12Resource> _output;

    private ComPtr<ID3D12PipelineState> _pipeline;

    private ComPtr<ID3D12QueryHeap> _queries;

    private ComPtr<ID3D12CommandQueue> _queue;

    private void* _ram;

    private ComPtr<ID3D12Resource> _readback;

    private ComPtr<ID3D12RootSignature> _root;

    private ComPtr<ID3D12Resource> _source;

    private ComPtr<ID3D12Resource> _staging;

    private ulong _timestampFrequency;

    private ComPtr<ID3D12Resource> _timestamps;

    internal nuint CpuAddress
    {
        get
        {
            return (nuint)_cpuAddress;
        }
    }

    internal ulong GpuAddress
    {
        get
        {
            return _source.Get()->GetGPUVirtualAddress();
        }
    }

    public void Dispose()
    {
        if (_completion != default(HANDLE))
        {
            _ = Win32.CloseHandle(hObject: _completion);
            _completion = default(HANDLE);
        }

        if (_cpuAddress != null && _ram == null)
        {
            _source.Get()->Unmap(
                Subresource: 0,
                pWrittenRange: null);
        }

        _cpuAddress = null;
        _commands.Dispose();
        _allocator.Dispose();
        _fence.Dispose();
        _queue.Dispose();
        _queries.Dispose();
        _pipeline.Dispose();
        _root.Dispose();
        _timestamps.Dispose();
        _readback.Dispose();
        _output.Dispose();
        _staging.Dispose();
        _source.Dispose();
        _existingHeap.Dispose();

        if (_ram != null)
        {
            _ = Win32.VirtualFree(
                lpAddress: _ram,
                dwSize: 0,
                dwFreeType: MEM.MEM_RELEASE);

            _ram = null;
        }

        _device.Dispose();
    }

    internal static void ReadAdapter(
        uint index,
        out string name,
        out ulong dedicatedBytes)
    {
        ComPtr<IDXGIAdapter1> adapter = default;

        try
        {
            OpenAdapter(
                index: index,
                adapter: ref adapter,
                description: out var description);

            ReadOnlySpan<char> characters = description.Description;

            var end = characters.IndexOf(value: '\0');

            name = new string(
                value: end < 0
                    ? characters
                    : characters[..end]);

            dedicatedBytes = description.DedicatedVideoMemory;
        }
        finally
        {
            adapter.Dispose();
        }
    }

    internal void Initialize(
        uint adapterIndex)
    {
        ComPtr<IDXGIAdapter1> adapter = default;

        try
        {
            OpenAdapter(
                index: adapterIndex,
                adapter: ref adapter,
                description: out var _);

            fixed (ID3D12Device** device = _device)
            {
                Check(
                    result: DirectX.D3D12CreateDevice(
                        pAdapter: (IUnknown*)adapter.Get(),
                        MinimumFeatureLevel: D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_11_0,
                        riid: Win32.__uuidof<ID3D12Device>(),
                        ppDevice: (void**)device));
            }
        }
        finally
        {
            adapter.Dispose();
        }

        CreateSource();

        var checksumBytes = bytes / GroupBytes * sizeof(uint);

        Allocate(
            resource: ref _output,
            heapType: D3D12_HEAP_TYPE_DEFAULT,
            size: checksumBytes,
            state: D3D12_RESOURCE_STATE_UNORDERED_ACCESS,
            flags: D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS);

        Allocate(
            resource: ref _readback,
            heapType: D3D12_HEAP_TYPE_READBACK,
            size: checksumBytes,
            state: D3D12_RESOURCE_STATE_COPY_DEST);

        Allocate(
            resource: ref _timestamps,
            heapType: D3D12_HEAP_TYPE_READBACK,
            size: TimestampBytes,
            state: D3D12_RESOURCE_STATE_COPY_DEST);

        CreatePipeline();
        CreateSubmissionObjects();
    }

    internal MemoryProbeSample Run(
        uint seed)
    {
        var stagingMs = mode == MemoryResidency.MirroredLocal
            ? StageMirroredSource()
            : 0;

        Sse.StoreFence();

        Check(result: _allocator.Get()->Reset());

        var commands = _commands.Get();
        var queries = _queries.Get();

        const D3D12_QUERY_TYPE timestamp = D3D12_QUERY_TYPE.D3D12_QUERY_TYPE_TIMESTAMP;

        Check(
            result: commands->Reset(
                pAllocator: _allocator.Get(),
                pInitialState: _pipeline.Get()));

        commands->EndQuery(
            pQueryHeap: queries,
            Type: timestamp,
            Index: BeforeCopyTimestamp);

        if (mode == MemoryResidency.MirroredLocal)
        {
            var source = _source.Get();

            Transition(
                commands: commands,
                resource: source,
                before: D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE,
                after: D3D12_RESOURCE_STATE_COPY_DEST);

            commands->CopyBufferRegion(
                pDstBuffer: source,
                DstOffset: 0,
                pSrcBuffer: _staging.Get(),
                SrcOffset: 0,
                NumBytes: bytes);

            Transition(
                commands: commands,
                resource: source,
                before: D3D12_RESOURCE_STATE_COPY_DEST,
                after: D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);
        }

        var output = _output.Get();
        var groups = (uint)(bytes / GroupBytes);
        var checksumBytes = (ulong)groups * sizeof(uint);

        commands->EndQuery(
            pQueryHeap: queries,
            Type: timestamp,
            Index: BeforeComputeTimestamp);

        commands->SetComputeRootSignature(pRootSignature: _root.Get());

        commands->SetComputeRootShaderResourceView(
            RootParameterIndex: InputRootIndex,
            BufferLocation: GpuAddress);

        commands->SetComputeRootUnorderedAccessView(
            RootParameterIndex: OutputRootIndex,
            BufferLocation: output->GetGPUVirtualAddress());

        commands->Dispatch(
            ThreadGroupCountX: groups,
            ThreadGroupCountY: 1,
            ThreadGroupCountZ: 1);

        commands->EndQuery(
            pQueryHeap: queries,
            Type: timestamp,
            Index: AfterComputeTimestamp);

        Transition(
            commands: commands,
            resource: output,
            before: D3D12_RESOURCE_STATE_UNORDERED_ACCESS,
            after: D3D12_RESOURCE_STATE_COPY_SOURCE);

        commands->CopyBufferRegion(
            pDstBuffer: _readback.Get(),
            DstOffset: 0,
            pSrcBuffer: output,
            SrcOffset: 0,
            NumBytes: checksumBytes);

        Transition(
            commands: commands,
            resource: output,
            before: D3D12_RESOURCE_STATE_COPY_SOURCE,
            after: D3D12_RESOURCE_STATE_UNORDERED_ACCESS);

        commands->ResolveQueryData(
            pQueryHeap: queries,
            Type: timestamp,
            StartIndex: BeforeCopyTimestamp,
            NumQueries: TimestampCount,
            pDestinationBuffer: _timestamps.Get(),
            AlignedDestinationBufferOffset: 0);

        Check(result: commands->Close());

        var submitMs = SubmitAndWait();

        Check(result: _device.Get()->GetDeviceRemovedReason());

        ReadTimings(
            copyMs: out var copyMs,
            computeMs: out var computeMs);

        var mismatches = CountMismatches(
            seed: seed,
            groups: groups,
            checksumBytes: checksumBytes);

        return
            new MemoryProbeSample(
                StagingMs: stagingMs,
                CopyMs: copyMs,
                ComputeMs: computeMs,
                SubmitMs: submitMs,
                Mismatches: mismatches);
    }

    private static void OpenAdapter(
        uint index,
        ref ComPtr<IDXGIAdapter1> adapter,
        out DXGI_ADAPTER_DESC1 description)
    {
        ComPtr<IDXGIFactory6> factory = default;

        try
        {
            Check(
                result: DirectX.CreateDXGIFactory2(
                    Flags: 0,
                    riid: Win32.__uuidof<IDXGIFactory6>(),
                    ppFactory: (void**)factory.GetAddressOf()));

            fixed (IDXGIAdapter1** result = adapter)
            {
                Check(
                    result: factory.Get()->EnumAdapterByGpuPreference(
                        Adapter: index,
                        GpuPreference: DXGI_GPU_PREFERENCE.DXGI_GPU_PREFERENCE_HIGH_PERFORMANCE,
                        riid: Win32.__uuidof<IDXGIAdapter1>(),
                        ppvAdapter: (void**)result));
            }

            DXGI_ADAPTER_DESC1 info;

            Check(result: adapter.Get()->GetDesc1(pDesc: &info));

            if ((info.Flags & (uint)DXGI_ADAPTER_FLAG.DXGI_ADAPTER_FLAG_SOFTWARE) != 0)
            {
                throw new COMException(
                    message: "A hardware adapter is required.",
                    errorCode: Unsupported);
            }

            description = info;
        }
        finally
        {
            factory.Dispose();
        }
    }

    private void CreateSource()
    {
        switch (mode)
        {
            case MemoryResidency.GpuUpload:

            {
                D3D12_FEATURE_DATA_D3D12_OPTIONS16 options = default;

                var result = _device.Get()->CheckFeatureSupport(
                    Feature: D3D12_FEATURE.D3D12_FEATURE_D3D12_OPTIONS16,
                    pFeatureSupportData: &options,
                    FeatureSupportDataSize: (uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS16));

                if (result.Value < 0 || !options.GPUUploadHeapSupported)
                {
                    throw new COMException(
                        message: "The device does not support GPU upload heaps.",
                        errorCode: Unsupported);
                }

                break;
            }

            case MemoryResidency.MirroredLocal or MemoryResidency.ExistingSystemHeap:

            {
                _ram =
                    Win32.VirtualAlloc(
                        lpAddress: null,
                        dwSize: (nuint)bytes,
                        flAllocationType: MEM.MEM_RESERVE | MEM.MEM_COMMIT,
                        flProtect: PAGE.PAGE_READWRITE);

                _cpuAddress = _ram;

                if (_ram == null)
                {
                    throw new COMException(
                        message: "Unable to allocate benchmark system memory.",
                        errorCode: OutOfMemory);
                }

                break;
            }
        }

        switch (mode)
        {
            case MemoryResidency.ExistingSystemHeap:

                CreateExistingHeapSource();

                break;

            case MemoryResidency.MirroredLocal:

                Allocate(
                    resource: ref _staging,
                    heapType: D3D12_HEAP_TYPE_UPLOAD,
                    size: bytes,
                    state: D3D12_RESOURCE_STATE_GENERIC_READ);

                Allocate(
                    resource: ref _source,
                    heapType: D3D12_HEAP_TYPE_DEFAULT,
                    size: bytes,
                    state: D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);

                break;

            case MemoryResidency.SystemUpload:
            case MemoryResidency.GpuUpload:

                var heap = mode == MemoryResidency.GpuUpload
                    ? D3D12_HEAP_TYPE_GPU_UPLOAD
                    : D3D12_HEAP_TYPE_UPLOAD;

                Allocate(
                    resource: ref _source,
                    heapType: heap,
                    size: bytes,
                    state: D3D12_RESOURCE_STATE_GENERIC_READ);

                D3D12_RANGE noRead = default;
                void* mapped = null;

                Check(
                    result: _source.Get()->Map(
                        Subresource: 0,
                        pReadRange: &noRead,
                        ppData: &mapped));

                _cpuAddress = mapped;

                break;

            default:

                throw new ArgumentOutOfRangeException(
                    paramName: nameof(mode),
                    actualValue: mode,
                    message: "Unsupported benchmark memory residency.");
        }
    }

    private void CreateExistingHeapSource()
    {
        ComPtr<ID3D12Device3> device = default;

        try
        {
            Check(
                result: _device.Get()->QueryInterface(
                    riid: Win32.__uuidof<ID3D12Device3>(),
                    ppvObject: (void**)device.GetAddressOf()));

            fixed (ID3D12Heap** existingHeap = _existingHeap)
            {
                Check(
                    result: device.Get()->OpenExistingHeapFromAddress(
                        pAddress: _ram,
                        riid: Win32.__uuidof<ID3D12Heap>(),
                        ppvHeap: (void**)existingHeap));
            }

            var description = DescribeBuffer(
                size: bytes,
                flags: D3D12_RESOURCE_FLAG_ALLOW_CROSS_ADAPTER);

            fixed (ID3D12Resource** source = _source)
            {
                Check(
                    result: _device.Get()->CreatePlacedResource(
                        pHeap: _existingHeap.Get(),
                        HeapOffset: 0,
                        pDesc: &description,
                        InitialState: D3D12_RESOURCE_STATE_COMMON,
                        pOptimizedClearValue: null,
                        riid: Win32.__uuidof<ID3D12Resource>(),
                        ppvResource: (void**)source));
            }
        }
        finally
        {
            device.Dispose();
        }
    }

    private void Allocate(
        ref ComPtr<ID3D12Resource> resource,
        D3D12_HEAP_TYPE heapType,
        ulong size,
        D3D12_RESOURCE_STATES state,
        D3D12_RESOURCE_FLAGS flags = D3D12_RESOURCE_FLAG_NONE)
    {
        var properties = new D3D12_HEAP_PROPERTIES { Type = heapType, CreationNodeMask = 1, VisibleNodeMask = 1 };

        var description = DescribeBuffer(
            size: size,
            flags: flags);

        fixed (ID3D12Resource** output = resource)
        {
            Check(
                result: _device.Get()->CreateCommittedResource(
                    pHeapProperties: &properties,
                    HeapFlags: D3D12_HEAP_FLAGS.D3D12_HEAP_FLAG_NONE,
                    pDesc: &description,
                    InitialResourceState: state,
                    pOptimizedClearValue: null,
                    riidResource: Win32.__uuidof<ID3D12Resource>(),
                    ppvResource: (void**)output));
        }
    }

    private static D3D12_RESOURCE_DESC DescribeBuffer(
        ulong size,
        D3D12_RESOURCE_FLAGS flags)
    {
        return new D3D12_RESOURCE_DESC
        {
            Dimension = D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_BUFFER,
            Width = size,
            Height = 1,
            DepthOrArraySize = 1,
            MipLevels = 1,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
            Layout = D3D12_TEXTURE_LAYOUT.D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
            Flags = flags
        };
    }

    private void CreatePipeline()
    {
        const uint rootParameterCount = 2;
        var parameters = stackalloc D3D12_ROOT_PARAMETER[(int)rootParameterCount];

        parameters[InputRootIndex] = new D3D12_ROOT_PARAMETER
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_SRV
        };

        parameters[OutputRootIndex] = new D3D12_ROOT_PARAMETER
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_UAV
        };

        var rootDescription = new D3D12_ROOT_SIGNATURE_DESC
        {
            NumParameters = rootParameterCount,
            pParameters = parameters
        };

        ComPtr<ID3DBlob> serializedRoot = default;
        ComPtr<ID3DBlob> bytecode = default;

        try
        {
            Check(
                result: DirectX.D3D12SerializeRootSignature(
                    pRootSignature: &rootDescription,
                    Version: D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1,
                    ppBlob: serializedRoot.GetAddressOf(),
                    ppErrorBlob: null));

            var blob = serializedRoot.Get();

            fixed (ID3D12RootSignature** root = _root)
            {
                Check(
                    result: _device.Get()->CreateRootSignature(
                        nodeMask: 0,
                        pBlobWithRootSignature: blob->GetBufferPointer(),
                        blobLengthInBytes: blob->GetBufferSize(),
                        riid: Win32.__uuidof<ID3D12RootSignature>(),
                        ppvRootSignature: (void**)root));
            }

            fixed (byte* source = Shader, entry = "main"u8, profile = "cs_5_1"u8)
            {
                Check(
                    result: DirectX.D3DCompile(
                        pSrcData: source,
                        SrcDataSize: (nuint)Shader.Length,
                        pSourceName: null,
                        pDefines: null,
                        pInclude: null,
                        pEntrypoint: (sbyte*)entry,
                        pTarget: (sbyte*)profile,
                        Flags1: ShaderOptimizationLevel3,
                        Flags2: 0,
                        ppCode: bytecode.GetAddressOf(),
                        ppErrorMsgs: null));
            }

            blob = bytecode.Get();

            var pipelineDescription = new D3D12_COMPUTE_PIPELINE_STATE_DESC
            {
                pRootSignature = _root.Get(),
                CS = new D3D12_SHADER_BYTECODE
                {
                    pShaderBytecode = blob->GetBufferPointer(),
                    BytecodeLength = blob->GetBufferSize()
                }
            };

            fixed (ID3D12PipelineState** pipeline = _pipeline)
            {
                Check(
                    result: _device.Get()->CreateComputePipelineState(
                        pDesc: &pipelineDescription,
                        riid: Win32.__uuidof<ID3D12PipelineState>(),
                        ppPipelineState: (void**)pipeline));
            }
        }
        finally
        {
            bytecode.Dispose();
            serializedRoot.Dispose();
        }
    }

    private void CreateSubmissionObjects()
    {
        const D3D12_COMMAND_LIST_TYPE direct = D3D12_COMMAND_LIST_TYPE_DIRECT;
        var queueDescription = new D3D12_COMMAND_QUEUE_DESC { Type = direct };

        fixed (ID3D12CommandQueue** queue = _queue)
        {
            Check(
                result: _device.Get()->CreateCommandQueue(
                    pDesc: &queueDescription,
                    riid: Win32.__uuidof<ID3D12CommandQueue>(),
                    ppCommandQueue: (void**)queue));
        }

        ulong frequency = 0;
        Check(result: _queue.Get()->GetTimestampFrequency(pFrequency: &frequency));
        _timestampFrequency = frequency;

        fixed (ID3D12CommandAllocator** allocator = _allocator)
        {
            Check(
                result: _device.Get()->CreateCommandAllocator(
                    type: direct,
                    riid: Win32.__uuidof<ID3D12CommandAllocator>(),
                    ppCommandAllocator: (void**)allocator));
        }

        fixed (ID3D12GraphicsCommandList** commands = _commands)
        {
            Check(
                result: _device.Get()->CreateCommandList(
                    nodeMask: 0,
                    type: direct,
                    pCommandAllocator: _allocator.Get(),
                    pInitialState: _pipeline.Get(),
                    riid: Win32.__uuidof<ID3D12GraphicsCommandList>(),
                    ppCommandList: (void**)commands));
        }

        Check(result: _commands.Get()->Close());

        var queryDescription = new D3D12_QUERY_HEAP_DESC
        {
            Type = D3D12_QUERY_HEAP_TYPE.D3D12_QUERY_HEAP_TYPE_TIMESTAMP,
            Count = TimestampCount
        };

        fixed (ID3D12QueryHeap** queries = _queries)
        {
            Check(
                result: _device.Get()->CreateQueryHeap(
                    pDesc: &queryDescription,
                    riid: Win32.__uuidof<ID3D12QueryHeap>(),
                    ppvHeap: (void**)queries));
        }

        fixed (ID3D12Fence** fence = _fence)
        {
            Check(
                result: _device.Get()->CreateFence(
                    InitialValue: 0,
                    Flags: D3D12_FENCE_FLAGS.D3D12_FENCE_FLAG_NONE,
                    riid: Win32.__uuidof<ID3D12Fence>(),
                    ppFence: (void**)fence));
        }

        _completion = CreateEventW(
            attributes: null,
            manualReset: false,
            initialState: false,
            name: null);

        if (_completion == default(HANDLE))
        {
            Check(result: Marshal.GetHRForLastWin32Error());
        }
    }

    private double StageMirroredSource()
    {
        D3D12_RANGE noRead = default;
        void* mapped = null;
        var staging = _staging.Get();

        Check(
            result: staging->Map(
                Subresource: 0,
                pReadRange: &noRead,
                ppData: &mapped));

        var started = Stopwatch.GetTimestamp();

        Buffer.MemoryCopy(
            source: _ram,
            destination: mapped,
            destinationSizeInBytes: bytes,
            sourceBytesToCopy: bytes);

        Sse.StoreFence();

        var elapsedMs = Stopwatch.GetElapsedTime(startingTimestamp: started)
            .TotalMilliseconds;

        staging->Unmap(
            Subresource: 0,
            pWrittenRange: null);

        return elapsedMs;
    }

    private double SubmitAndWait()
    {
        var list = (ID3D12CommandList*)_commands.Get();
        var queue = _queue.Get();
        var fence = _fence.Get();
        var started = Stopwatch.GetTimestamp();

        queue->ExecuteCommandLists(
            NumCommandLists: 1,
            ppCommandLists: &list);

        var value = ++_fenceValue;

        // A failed submission wait leaves resource ownership with the GPU.
        if (queue->Signal(
                    pFence: fence,
                    Value: value)
                .Value
            < 0
            || fence->SetEventOnCompletion(
                    Value: value,
                    hEvent: _completion)
                .Value
            < 0
            || Win32.WaitForSingleObject(
                hHandle: _completion,
                dwMilliseconds: FenceTimeoutMilliseconds)
            != WaitSignaled)
        {
            _ = Win32.TerminateProcess(
                hProcess: Win32.GetCurrentProcess(),
                uExitCode: FenceFailureExitCode);

            Environment.FailFast(message: "D3D12 memory probe could not establish GPU completion.");
        }

        return Stopwatch.GetElapsedTime(startingTimestamp: started)
            .TotalMilliseconds;
    }

    private void ReadTimings(
        out double copyMs,
        out double computeMs)
    {
        var resource = _timestamps.Get();
        var range = new D3D12_RANGE { End = TimestampBytes };
        D3D12_RANGE noWrite = default;
        void* mapped = null;

        Check(
            result: resource->Map(
                Subresource: 0,
                pReadRange: &range,
                ppData: &mapped));

        var timestamps = (ulong*)mapped;
        var scale = 1000.0 / _timestampFrequency;
        copyMs = (timestamps[BeforeComputeTimestamp] - timestamps[BeforeCopyTimestamp]) * scale;
        computeMs = (timestamps[AfterComputeTimestamp] - timestamps[BeforeComputeTimestamp]) * scale;

        resource->Unmap(
            Subresource: 0,
            pWrittenRange: &noWrite);
    }

    private uint CountMismatches(
        uint seed,
        uint groups,
        ulong checksumBytes)
    {
        const uint groupsPerPage = (uint)(VirtualPageTable.PageSize / GroupBytes);
        var resource = _readback.Get();
        var range = new D3D12_RANGE { End = (nuint)checksumBytes };
        D3D12_RANGE noWrite = default;
        void* mapped = null;

        Check(
            result: resource->Map(
                Subresource: 0,
                pReadRange: &range,
                ppData: &mapped));

        var sums = (uint*)mapped;
        var mismatches = 0U;

        for (var group = 0U; group < groups; group++)
        {
            if (sums[group] != GroupWords * (seed + group / groupsPerPage))
            {
                mismatches++;
            }
        }

        resource->Unmap(
            Subresource: 0,
            pWrittenRange: &noWrite);

        return mismatches;
    }

    private static void Transition(
        ID3D12GraphicsCommandList* commands,
        ID3D12Resource* resource,
        D3D12_RESOURCE_STATES before,
        D3D12_RESOURCE_STATES after)
    {
        var barrier = new D3D12_RESOURCE_BARRIER
        {
            Type = D3D12_RESOURCE_BARRIER_TYPE.D3D12_RESOURCE_BARRIER_TYPE_TRANSITION,
            Transition = new D3D12_RESOURCE_TRANSITION_BARRIER
            {
                pResource = resource,
                Subresource = uint.MaxValue,
                StateBefore = before,
                StateAfter = after
            }
        };

        commands->ResourceBarrier(
            NumBarriers: 1,
            pBarriers: &barrier);
    }

    private static void Check(
        HRESULT result)
    {
        if (result.Value < 0)
        {
            throw new COMException(
                message: "The D3D12 memory probe operation failed.",
                errorCode: result.Value);
        }
    }

    [DllImport(
         dllName: "kernel32.dll",
         ExactSpelling = true,
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static extern HANDLE CreateEventW(
        void* attributes,
        BOOL manualReset,
        BOOL initialState,
        char* name);
}
