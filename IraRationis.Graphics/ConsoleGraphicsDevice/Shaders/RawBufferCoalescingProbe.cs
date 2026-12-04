/*
 * @file RawBufferCoalescingProbe.cs
 * @description Replays the captured native bindings with authored buffers through ordered guest submission.
 * @author Damon William
 * @date 2026-12-03
 */

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int RawCoalescingProbeDescriptorBytes = 96;
    private const int RawCoalescingProbeRecordBytes = 1_434_624;
    private const int RawCoalescingProbeBinBytes = 4_096;

    private static void VerifyRawBufferCoalescingReplay(nint queue, nint allocator)
    {
        var shaderPath = Environment.GetEnvironmentVariable("IRX_RAW_COALESCING_PROBE_SHADER");

        if (string.IsNullOrWhiteSpace(shaderPath))
        {
            return;
        }

        var shaderFile = new FileInfo(shaderPath);
        var rootFile = new FileInfo(Path.Combine(shaderFile.DirectoryName!,
            $"root-{RawBufferCoalescingCompiler.RootHash}.bin"));

        if (!shaderFile.Exists || shaderFile.Length is <= 0 or > MaximumComputeShaderBytes ||
            !rootFile.Exists || rootFile.Length is <= 0 or > MaximumRootSignatureBytes)
        {
            throw new InvalidDataException("Raw coalescing probe requires the captured shader and neighboring root.");
        }

        var shader = File.ReadAllBytes(shaderFile.FullName);
        var rootBytes = File.ReadAllBytes(rootFile.FullName);
        var programs = NativeProgramReader.Read(ShaderContainer.Parse(shader));

        if (!RawBufferCoalescingCompiler.IsSupportedContainer(Convert.ToHexString(SHA256.HashData(shader))) ||
            Convert.ToHexString(SHA256.HashData(rootBytes)) != RawBufferCoalescingCompiler.RootHash ||
            programs is not [var program] ||
            !RawBufferCoalescingCompiler.TryReadBindings(program, out var recordOffset, out var binOffset,
                out var constantOffset))
        {
            throw new InvalidDataException("Raw coalescing probe shader, root, or binding identity refused.");
        }

        nint records = 0, bins = 0, list = 0, root = 0, pipeline = 0;

        try
        {
            var recordDescription = HostBufferDescription(RawCoalescingProbeRecordBytes);
            recordDescription.Flags = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
            var binDescription = recordDescription;
            binDescription.Width = RawCoalescingProbeBinBytes;
            records = CreateTransferProbeResource(recordDescription);
            bins = CreateTransferProbeResource(binDescription);
            var recordAddress = ((ResourceObject*)records)->Address;
            var binAddress = ((ResourceObject*)bins)->Address;
            const uint FreeFlags = 0x12000000;
            const uint Empty = uint.MaxValue;
            const uint OutsideTheBinPrefix = 0x11223344;
            Span<uint> heap =
            [
                FreeFlags | 2, 88, 0, 0, FreeFlags | 2, 0, 0, 0,
                FreeFlags | 2, 0, 0, 0, FreeFlags | 2, 0, 0, 0
            ];
            WriteGuestBufferWords(recordAddress, heap);
            WriteGuestBufferWords(binAddress, [0, 16, 32, 48, OutsideTheBinPrefix]);

            var rootId = RootSignatureId;
            var pipelineId = PipelineId;
            delegate* unmanaged[Stdcall]<nint, uint, byte*, nuint, Guid*, nint*, int> createRoot = &CreateRootSignature;

            fixed (byte* signature = rootBytes)
            fixed (byte* code = shader)
            {
                CheckHostResult(createRoot(0, 0, signature, (nuint)rootBytes.Length, &rootId, &root),
                    "raw coalescing probe guest root");
                RequireHostObject(root, "raw coalescing probe guest root");
                var compute = new ComputeDescription { Root = root, Code = code, Size = (nuint)shader.Length };
                CheckHostResult(CreateComputePipelineCore(&compute, 0, &pipelineId, &pipeline),
                    "raw coalescing probe guest pipeline");
                RequireHostObject(pipeline, "raw coalescing probe guest pipeline");
            }

            var tableBytes = stackalloc byte[RawCoalescingProbeDescriptorBytes];
            var table = (ulong)(nuint)tableBytes;
            RecordRawCoalescingProbeView(records, table + recordOffset, RawCoalescingProbeRecordBytes);
            RecordRawCoalescingProbeView(bins, table + binOffset, RawCoalescingProbeBinBytes);
            var constants = stackalloc uint[RawBufferCoalescingParameters.ConstantBytes / sizeof(uint)];
            new Span<uint>(constants, RawBufferCoalescingParameters.ConstantBytes / sizeof(uint)).Clear();
            constants[3] = 2;
            constants[4] = 2;
            constants[5] = sizeof(uint);
            constants[9] = 4;
            constants[10] = 16;
            var constantAddress = (ulong)(nuint)constants;
            var cbv = stackalloc uint[3]
            {
                (uint)constantAddress, (uint)(constantAddress >> 32), RawBufferCoalescingParameters.ConstantBytes
            };
            delegate* unmanaged[Stdcall]<nint, uint*, ulong, void> createCbv = &CreateCbv;
            createCbv(0, cbv, table + constantOffset);

            var listId = HostListId;
            CheckHostResult(NewList(0, (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT,
                allocator, 0, &listId, &list), "raw coalescing probe list");
            RequireHostObject(list, "raw coalescing probe list");
            BindPipelineCore(list, pipeline);
            BindRootCore(list, root, true);
            BindTableCore(list, RawBufferCoalescingCompiler.TableSlot, table, true);

            if (!TryRecordColorLutCompute(list, 1, 1, 1) ||
                !TryReadMappingRecord(recordAddress, out uint before) || before != (FreeFlags | 2))
            {
                throw new InvalidOperationException("Raw coalescing recording refused or published before submission.");
            }

            delegate* unmanaged[Stdcall]<nint, int> close = &CloseList;
            CheckHostResult(close(list), "raw coalescing probe close");
            SubmitWithCommandMemory(queue, list, Host(list));
            Span<uint> binWords = stackalloc uint[5];

            if (!TryReadGuestMemory(recordAddress, MemoryMarshal.AsBytes(heap)) ||
                !TryReadGuestMemory(binAddress, MemoryMarshal.AsBytes(binWords)) ||
                heap[0] != (FreeFlags | 14) || heap[15] != (FreeFlags | 14) || heap[1] != 88 ||
                !binWords.SequenceEqual<uint>([0, Empty, Empty, Empty, OutsideTheBinPrefix]))
            {
                throw new InvalidOperationException(
                    "Raw coalescing guest replay did not publish the expected records and bins.");
            }

            Console.WriteLine("[graphics-probe] Raw-buffer coalescing captured root and ordered guest writes passed.");
        }
        finally
        {
            ReleaseProbe(ref list);
            ReleaseProbe(ref pipeline);
            ReleaseProbe(ref root);
            ReleaseProbe(ref bins);
            ReleaseProbe(ref records);
        }
    }

    private static void RecordRawCoalescingProbeView(nint resource, ulong handle, uint bytes)
    {
        var view = new D3D12_UNORDERED_ACCESS_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS,
            ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_BUFFER
        };
        view.Anonymous.Buffer.NumElements = bytes / sizeof(uint);
        view.Anonymous.Buffer.Flags = D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_RAW;
        RecordDescriptor(RawCoalescingUavToken, 0, handle, resource, 0, (uint*)&view,
            RawCoalescingViewBytes / sizeof(uint));
    }
}
