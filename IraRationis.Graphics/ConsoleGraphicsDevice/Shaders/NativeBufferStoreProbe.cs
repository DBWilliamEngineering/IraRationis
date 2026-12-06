/*
 * @file NativeBufferStoreProbe.cs
 * @description Replays captured buffer stores against bounded, authored resources.
 * @author Damon William
 * @date 2026-12-04
 * @details Checks the whole buffer before and after normal guest command submission, including words outside the UAV view.
 */

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Commands.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.RootSignatures;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Compute.Models;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const string ScalarStoreProbeRoot =
        "6D7FD31D026631AB5C796B657D85159D02FA2ECB33A912BA8B2C1C88A1AD6159.root.bin";
    private const string IndexedStoreProbeRoot =
        "16A3165714A35EEA5D1771E8F422D254FE331DD9B8A262FAF6D70C5B1134849D.root.bin";
    private const string ScalarStoreProbeShader =
        "DAD88F4FE4DBD9D62C55DACFDEC03EB1030B46801492DDB6EA7639967C90930A.cdxil";
    private const string IndexedStoreProbeShader =
        "A483B272C6437729BC7A21586282A756697DB28A7AA17819A23CAC1749ED99DD.cdxil";
    private const string ZeroArgsProbeShader = "B9E54B4503810B68EC14AF53EA0E523129F24951EB26055C660209CA21AD601C.cdxil";
    private const string DispatchArgsProbeShader =
        "CBCAC8D4E1C0E11B7542C66A3D51E4B3287F09AEA031BFE6DB9360D2C6ECACB4.cdxil";
    private const uint BufferStoreProbeCanary = 0xA5B6C7D8;
    private const int BufferStoreProbeWords = 512;
    private const int BufferStoreProbeFirstElement = 3;
    private const uint BufferStoreProbeElementCount = 77;
    private const uint BufferStoreProbeGroups = 2;

    private static void VerifyNativeBufferStoreReplay(nint queue, nint allocator)
    {
        VerifyScalarWaveStoreContracts();
        VerifyStridedBufferStoreContracts();
        VerifyPlacedBufferStoreDescriptorContract();

        var fixtureDirectory = Environment.GetEnvironmentVariable("IRX_BUFFER_STORE_PROBE_DIR");

        if (string.IsNullOrWhiteSpace(fixtureDirectory))
        {
            return;
        }

        var scalarRoot =
            ReadBufferStoreProbeFile(fixtureDirectory, ScalarStoreProbeRoot, MaximumRootSignatureBytes);

        var indexedRoot =
            ReadBufferStoreProbeFile(fixtureDirectory, IndexedStoreProbeRoot, MaximumRootSignatureBytes);

        var scalar = ReadBufferStoreProbeFile(fixtureDirectory, ScalarStoreProbeShader,
            NativeBufferStoreCompiler.MaximumContainerBytes);

        var indexed = ReadBufferStoreProbeFile(fixtureDirectory, IndexedStoreProbeShader,
            NativeBufferStoreCompiler.MaximumContainerBytes);

        var zeroArgs = ReadBufferStoreProbeFile(fixtureDirectory, ZeroArgsProbeShader,
            NativeBufferStoreCompiler.MaximumContainerBytes);

        var dispatchArgs = ReadBufferStoreProbeFile(fixtureDirectory, DispatchArgsProbeShader,
            NativeBufferStoreCompiler.MaximumContainerBytes);

        var alternateRoot = SerializeBufferStoreProbeRoot(1);
        var ambiguousRange = SerializeBufferStoreProbeRoot(2);

        if (!RootDescriptorResolver.HasSingleComputeUavTable(alternateRoot, 0, null) ||
            RootDescriptorResolver.HasSingleComputeUavTable(ambiguousRange, 0, null) ||
            RootDescriptorResolver.HasSingleComputeUavTable(scalarRoot, 0, NativeBufferStorePlan.CountRootSlot) ||
            RootDescriptorResolver.HasSingleComputeUavTable(indexedRoot, 0, null))
        {
            throw new InvalidOperationException("Native buffer store root layout regression failed.");
        }

        VerifyNativeBufferStoreFixture(queue, allocator, scalarRoot, scalar, DXGI_FORMAT.DXGI_FORMAT_R32_UINT,
            1, null, [0]);
        VerifyNativeBufferStoreFixture(queue, allocator, alternateRoot, scalar, DXGI_FORMAT.DXGI_FORMAT_R32_UINT,
            1, null, [0]);
        VerifyNativeBufferStoreFixture(queue, allocator, indexedRoot, indexed, DXGI_FORMAT.DXGI_FORMAT_R32_UINT,
            BufferStoreProbeGroups, BufferStoreProbeElementCount, []);
        VerifyNativeBufferStoreFixture(queue, allocator, indexedRoot, indexed, DXGI_FORMAT.DXGI_FORMAT_R32_UINT,
            BufferStoreProbeGroups, BufferStoreProbeElementCount, [], indirect: true);
        VerifyNativeBufferStoreFixture(queue, allocator, scalarRoot, zeroArgs, DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS,
            1, null, [0, 0, 0, 0]);
        VerifyNativeBufferStoreFixture(queue, allocator, scalarRoot, dispatchArgs, DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS,
            1, null, [0, 1, 1]);
        VerifyNativeBufferStoreFixture(queue, allocator, scalarRoot, dispatchArgs, DXGI_FORMAT.DXGI_FORMAT_UNKNOWN,
            1, null, [0, 1, 1], structureStride: 32);
        VerifyNativeBufferStoreFixture(queue, allocator, scalarRoot, dispatchArgs, DXGI_FORMAT.DXGI_FORMAT_UNKNOWN,
            1, null, [0, 1, 1], structureStride: 56);

        VerifyOptionalOffsetStore("F5E65C068570E1E961786221F37D966C4E9C26A8F601DEB4FBE0DEFF603BA4E5.cdxil", 64);
        VerifyOptionalOffsetStore("558A02972F49A3BFE3957EA68F8E5E423DCA5785E9B8A50EBA6F032864418668.cdxil", 56);

        void VerifyOptionalOffsetStore(string name, uint stride)
        {
            if (File.Exists(Path.Combine(fixtureDirectory, name)))
            {
                var shader = ReadBufferStoreProbeFile(fixtureDirectory, name,
                    NativeBufferStoreCompiler.MaximumContainerBytes);
                VerifyNativeBufferStoreFixture(queue, allocator, scalarRoot, shader, DXGI_FORMAT.DXGI_FORMAT_UNKNOWN,
                    1, null, [1], structureStride: stride, byteOffset: 12);
            }
        }

        // Optional local inventory fixture; no captured shader data is distributed with IRX.
        const string stridedName = "3BE4277983981CFD5B4FDD05505CF44E3A91B7149BE735FC2F0243E4CB212926.cdxil";

        if (File.Exists(Path.Combine(fixtureDirectory, stridedName)))
        {
            var strided = ReadBufferStoreProbeFile(fixtureDirectory, stridedName,
                NativeBufferStoreCompiler.MaximumContainerBytes);
            VerifyNativeBufferStoreFixture(queue, allocator, indexedRoot, strided, DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS,
                1, 16, [0, 1, 1, 0], true);
            VerifyNativeBufferStoreFixture(queue, allocator, indexedRoot, strided, DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS,
                1, 20, [0, 1, 1, 0], true);
            Console.WriteLine(
                "[graphics-probe] Native strided store: contiguous and sparse exact output passed (CPU-backed).");
        }

        Console.WriteLine(
            "[graphics-probe] Native buffer stores: two captured meshlet clears, two argument seeds, alternate root layout, and exact submission output passed (CPU-backed).");
    }

    private static void VerifyScalarWaveStoreContracts()
    {
        // Authored one-lane, one-store program. Unused sampler root entries
        // must not alter the meaning of the unique live UAV binding.
        uint[] code = [0xBE850380, 0xF4080002, 0xFA000000, 0x7E000287,
            0xBF8CC07F, 0xE0700000, 0x80000000, 0xBF810000];
        uint[] roots = [4, 0, 0, 9, 0, 3, 0, 1, 17, 4];
        uint[] resources = [0x303, 0, 17, 1, 0x404];
        var program = new NativeProgram(NativeShaderStage.Compute, false, 4, 8, 0,
            MemoryMarshal.AsBytes(roots.AsSpan()).ToArray(),
            MemoryMarshal.AsBytes(resources.AsSpan()).ToArray(), [1, 1, 1],
            MemoryMarshal.AsBytes(code.AsSpan()).ToArray());

        if (!NativeBufferStoreCompiler.TryDecode(program, out var plan) || plan.Indexed || plan.Typed ||
            plan.WordsPerStore != 1 || plan.First != 7 ||
            !NativeBufferStoreCompiler.TryDecode(program with { Wave64 = true }, out var wave64) || wave64 != plan ||
            NativeBufferStoreCompiler.TryDecode(program with { Threads = [64, 1, 1] }, out _))
        {
            throw new InvalidOperationException("Scalar wave-width store contract failed.");
        }

        // An ambiguous live root cannot be selected by array position.
        roots[0] = 3;
        roots[2] = 1;
        roots[3] = 17;
        roots[4] = 4;

        if (NativeBufferStoreCompiler.TryDecode(program with { RootLayout = MemoryMarshal.AsBytes(roots.AsSpan()).ToArray() }, out _))
        {
            throw new InvalidOperationException("Scalar store accepted duplicate live root coordinates.");
        }
    }

    private static void VerifyStridedBufferStoreContracts()
    {
        // Authored instruction fixture: different register allocation, binding coordinates and literals
        // from the observed program. No commercial shader container is needed for this semantic test.
        uint[] code =
        [
            0xBE830305, 0xBE850380, 0xD7460002, 0x04010C06,
            0xF4080202, 0xFA000000, 0x7E000287, 0x7E020288, 0x7E060289,
            0xD5690004, 0x00020403, 0x7E04028A, 0xBF8CC07F,
            0xE0781000, 0x80020004, 0xBF810000
        ];
        uint[] roots = [3, 0, 1, 17, 4, 0, 0, 1, 31, 0x105];
        uint[] resources = [0x303, 0, 17, 1, 0x404, 2, 0, 31, 0, 0x10504];
        var program = new NativeProgram(NativeShaderStage.Compute, true, 5, 14, 0,
            MemoryMarshal.AsBytes(roots.AsSpan()).ToArray(), MemoryMarshal.AsBytes(resources.AsSpan()).ToArray(),
            [64, 1, 1], MemoryMarshal.AsBytes(code.AsSpan()).ToArray());

        if (!NativeBufferStoreCompiler.TryDecode(program, out var plan) || !plan.Strided || plan.Typed ||
            plan.WordsPerStore != 4 || plan.First != 7 || plan.Second != 8 || plan.Third != 10 || plan.Fourth != 9 ||
            !plan.TryGetWriteWords(1, 1, 1, 16, 256, out var contiguous) || contiguous != 256 ||
            !plan.TryGetWriteWords(1, 1, 1, 20, 320, out var sparse) || sparse != 319 ||
            plan.TryGetWriteWords(1, 1, 1, 12, 512, out _) ||
            plan.TryGetWriteWords(1, 1, 1, 18, 512, out _) ||
            plan.TryGetWriteWords(2, 1, 1, 16, 256, out _) ||
            plan.TryGetWriteWords(1, 1, 1, uint.MaxValue - 3, int.MaxValue, out _) ||
            plan.TryGetWriteWords(1, 2, 1, 16, 512, out _) ||
            !IsBufferStoreCommandList((uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT) ||
            !IsBufferStoreCommandList((uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_COMPUTE) ||
            IsBufferStoreCommandList((uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_COPY))
        {
            throw new InvalidOperationException("Native strided buffer-store semantic or extent contract failed.");
        }

        // Reject a changed address data dependency and an unproved store encoding.
        code[10] = 0x00020203;

        if (NativeBufferStoreCompiler.TryDecode(program with { Code = MemoryMarshal.AsBytes(code.AsSpan()).ToArray() },
                out _))
        {
            throw new InvalidOperationException("Strided store accepted an unproved lane address.");
        }

        code[10] = 0x00020403;
        code[13] = 0xE0782000;

        if (NativeBufferStoreCompiler.TryDecode(program with { Code = MemoryMarshal.AsBytes(code.AsSpan()).ToArray() },
                out _))
        {
            throw new InvalidOperationException("Strided store accepted a different addressing mode.");
        }

        Console.WriteLine("[graphics-probe] Native strided store semantic, bounds and command-list contracts passed.");
    }

    private static void VerifyPlacedBufferStoreDescriptorContract()
    {
        var storage = stackalloc uint[128];
        var address = (ulong)(nuint)storage;
        var descriptor = new D3D12_UNORDERED_ACCESS_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_R32_UINT,
            ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_BUFFER
        };
        descriptor.Anonymous.Buffer.FirstElement = 3;
        descriptor.Anonymous.Buffer.NumElements = 65;
        var resource = HostBufferDescription(128 * sizeof(uint));
        resource.Flags = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
        Span<byte> bytes = stackalloc byte[PlacedBufferStoreViewBytes];
        bytes.Clear();
        MemoryMarshal.Write(bytes, in descriptor);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[PlacedBufferStoreAddressOffset..], address);
        var tableStorage = stackalloc byte[PlacedBufferStoreViewBytes];
        var handle = (ulong)(nuint)tableStorage;

        fixed (byte* view = bytes)
        {
            RecordDescriptor(PlacedBufferStoreUavKind, 0, handle, 0, 0, (uint*)view,
                PlacedBufferStoreViewBytes / sizeof(uint), (uint*)&resource,
                PlacedBufferStoreResourceBytes / sizeof(uint));
        }

        if (!TryResolvePlacedBufferStoreTarget(handle, true, out var resolved) || resolved.Resource != 0 ||
            resolved.Address != address + 3 * sizeof(uint) || resolved.Bytes != 65 * sizeof(uint) ||
            TryResolvePlacedBufferStoreTarget(handle, false, out _))
        {
            throw new InvalidOperationException("Placed UAV structural resolution contract failed.");
        }

        foreach (var stride in new uint[] { 16, 32, 56, 64, 128 })
        {
            descriptor.Format = DXGI_FORMAT.DXGI_FORMAT_UNKNOWN;
            descriptor.Anonymous.Buffer.StructureByteStride = stride;
            descriptor.Anonymous.Buffer.FirstElement = 1;
            descriptor.Anonymous.Buffer.NumElements = 2;
            MemoryMarshal.Write(bytes, in descriptor);

            fixed (byte* placedView = bytes)
            {
                RecordDescriptor(PlacedBufferStoreUavKind, 0, handle, 0, 0, (uint*)placedView,
                    PlacedBufferStoreViewBytes / sizeof(uint), (uint*)&resource,
                    PlacedBufferStoreResourceBytes / sizeof(uint));
            }

            if (!TryResolvePlacedBufferStoreTarget(handle, false, out resolved, firstRecordBytes: 12) ||
                resolved.Address != address + stride || resolved.Bytes != 2 * stride ||
                TryResolvePlacedBufferStoreTarget(handle, false, out _) ||
                TryResolvePlacedBufferStoreTarget(handle, false, out _, stride, stride + sizeof(uint)))
            {
                throw new InvalidOperationException("Placed structured UAV range contract failed.");
            }
        }

        Console.WriteLine("[graphics-probe] Placed typed and structured UAV contracts passed (no backing publication).");
    }

    private static byte[] ReadBufferStoreProbeFile(string directory, string name, int maximumBytes)
    {
        var file = new FileInfo(Path.Combine(directory, name));

        if (!file.Exists || file.Length is <= 0 || file.Length > maximumBytes)
        {
            throw new InvalidDataException($"Native buffer store fixture missing or too large: {file.FullName}");
        }

        return File.ReadAllBytes(file.FullName);
    }

    private static byte[] SerializeBufferStoreProbeRoot(uint descriptors)
    {
        var range = new D3D12_DESCRIPTOR_RANGE1
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_UAV,
            NumDescriptors = descriptors,
            BaseShaderRegister = 7,
            RegisterSpace = 2,
            OffsetInDescriptorsFromTableStart = 3
        };

        var parameter = new D3D12_ROOT_PARAMETER1
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE
        };

        parameter.Anonymous.DescriptorTable = new D3D12_ROOT_DESCRIPTOR_TABLE1
        {
            NumDescriptorRanges = 1,
            pDescriptorRanges = &range
        };

        var description = new D3D12_VERSIONED_ROOT_SIGNATURE_DESC
        {
            Version = D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1_1
        };

        description.Anonymous.Desc_1_1 = new D3D12_ROOT_SIGNATURE_DESC1
        {
            NumParameters = 1,
            pParameters = &parameter
        };

        nint blob = 0, errors = 0;

        try
        {
            CheckHostResult(SerializeWorkbenchRoot(&description, &blob, &errors),
                "buffer store probe root serialization");
            RequireHostObject(blob, "buffer store probe root blob");

            return ReadShaderBlob(blob, MaximumRootSignatureBytes);
        }
        finally
        {
            ReleaseHostObject(errors);
            ReleaseHostObject(blob);
        }
    }

    private static void VerifyNativeBufferStoreFixture(nint queue, nint allocator, byte[] rootBytes, byte[] shader,
        DXGI_FORMAT format, uint groups, uint? count, ReadOnlySpan<uint> literalWords, bool strided = false,
        uint structureStride = 0, uint byteOffset = 0, bool indirect = false)
    {
        nint resource = 0, root = 0, pipeline = 0, list = 0, arguments = 0, commandSignature = 0;

        try
        {
            var resourceDescription = HostBufferDescription(BufferStoreProbeWords * sizeof(uint));

            resourceDescription.Flags = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
            resource = CreateTransferProbeResource(resourceDescription);

            var address = ((ResourceObject*)resource)->Address;

            Span<uint> expected = stackalloc uint[BufferStoreProbeWords];

            expected.Fill(BufferStoreProbeCanary);

            WriteGuestBufferWords(address, expected);

            var rootId = RootSignatureId;
            var pipelineId = PipelineId;

            delegate* unmanaged[Stdcall]<nint, uint, byte*, nuint, Guid*, nint*, int> createRoot = &CreateRootSignature;

            fixed (byte* signature = rootBytes)
            fixed (byte* code = shader)
            {
                CheckHostResult(createRoot(0, 0, signature, (nuint)rootBytes.Length, &rootId, &root),
                    "buffer store probe guest root");
                RequireHostObject(root, "buffer store probe guest root");
                var description = new ComputeDescription { Root = root, Code = code, Size = (nuint)shader.Length };
                CheckHostResult(CreateComputePipelineCore(&description, 0, &pipelineId, &pipeline),
                    "buffer store probe guest pipeline");
                RequireHostObject(pipeline, "buffer store probe guest pipeline");
            }

            var tableStorage = stackalloc byte[RawCoalescingViewBytes];
            var table = (ulong)(nuint)tableStorage;

            var view = new D3D12_UNORDERED_ACCESS_VIEW_DESC
            {
                Format = format,
                ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_BUFFER
            };

            view.Anonymous.Buffer.FirstElement = BufferStoreProbeFirstElement;
            view.Anonymous.Buffer.StructureByteStride = structureStride;
            view.Anonymous.Buffer.NumElements = structureStride != 0 ? 1 : strided
                ? (groups * NativeBufferStorePlan.IndexedGroupWidth - 1) * (count!.Value / sizeof(uint)) +
                  (uint)literalWords.Length + 1
                : count.HasValue
                    ? BufferStoreProbeElementCount + 1
                    : (uint)literalWords.Length;

            view.Anonymous.Buffer.Flags = format == DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS
                ? D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_RAW
                : D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_NONE;

            RecordDescriptor(RawCoalescingUavToken, 0, table, resource, 0, (uint*)&view,
                RawCoalescingViewBytes / sizeof(uint));

            var listId = HostListId;

            CheckHostResult(NewList(0, (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT,
                allocator, 0, &listId, &list), "buffer store probe command list");

            RequireHostObject(list, "buffer store probe command list");
            BindPipelineCore(list, pipeline);
            BindRootCore(list, root, true);
            BindTableCore(list, 0, table, true);

            if (count is { } elements)
            {
                BindConstantsCore(list, NativeBufferStorePlan.CountRootSlot, 1, &elements, 1, true);

                if (TryReadBufferStoreCount(StateFor(list).Compute, true, out _))
                {
                    throw new InvalidOperationException("Native buffer store accepted an unwritten count word.");
                }

                BindConstantsCore(list, NativeBufferStorePlan.CountRootSlot, 1, &elements, 0, true);
            }

            if (indirect)
            {
                arguments = CreateTransferProbeResource(HostBufferDescription(16));
                var argumentAddress = ((ResourceObject*)arguments)->Address;
                WriteGuestBufferWords(argumentAddress, [0U, 0U, 1U, 1U]);
                var signatureId = CommandSignatureId;
                var signatureWords = stackalloc uint[SignatureArgumentDwords]
                {
                    (uint)D3D12_INDIRECT_ARGUMENT_TYPE.D3D12_INDIRECT_ARGUMENT_TYPE_DISPATCH, 0, 0, 0
                };
                var signature = new CommandSignatureDescription
                {
                    Stride = 12,
                    Count = 1,
                    Arguments = signatureWords
                };
                delegate* unmanaged[Stdcall]<nint, CommandSignatureDescription*, nint, Guid*, nint*, int>
                    createSignature = &CreateCommandSignature;
                CheckHostResult(createSignature(0, &signature, 0, &signatureId, &commandSignature),
                    "indirect store probe signature");

                if (!TryRecordIndirectDispatch(list, commandSignature, 1, arguments, 4, arguments, 0))
                {
                    throw new InvalidOperationException("Indirect buffer store fixture refused while recording.");
                }

                // A live packet written after recording must be consumed at execution.
                WriteGuestBufferWords(argumentAddress, [1U, groups, 1U, 1U]);
            }
            else if (!TryRecordColorLutCompute(list, groups, 1, 1))
            {
                throw new InvalidOperationException("Native buffer store fixture was refused while recording.");
            }

            RequireBufferStoreProbeOutput(address, expected, "before submission");

            if (count.HasValue)
            {
                var laterCount = 1U;

                BindConstantsCore(list, NativeBufferStorePlan.CountRootSlot, 1, &laterCount, 0, true);

                if (strided)
                {
                    var stride = (int)count.Value / sizeof(uint);
                    var records = (int)(groups * NativeBufferStorePlan.IndexedGroupWidth);

                    for (var record = 0; record < records; record++)
                    {
                        literalWords.CopyTo(expected[(BufferStoreProbeFirstElement + record * stride)..]);
                    }
                }
                else
                {
                    expected.Slice(BufferStoreProbeFirstElement, (int)count.Value).Clear();
                }
            }
            else
            {
                var elementWords = structureStride == 0 ? 1 : (int)(structureStride / sizeof(uint));
                var offset = BufferStoreProbeFirstElement * elementWords + (int)(byteOffset / sizeof(uint));
                literalWords.CopyTo(expected[offset..]);
            }

            delegate* unmanaged[Stdcall]<nint, int> close = &CloseList;

            CheckHostResult(close(list), "buffer store probe close");
            SubmitWithCommandMemory(queue, list, Host(list));
            RequireBufferStoreProbeOutput(address, expected, "after submission");
        }
        finally
        {
            ReleaseProbe(ref list);
            ReleaseProbe(ref commandSignature);
            ReleaseProbe(ref arguments);
            ReleaseProbe(ref pipeline);
            ReleaseProbe(ref root);
            ReleaseProbe(ref resource);
        }
    }

    private static void RequireBufferStoreProbeOutput(ulong address, ReadOnlySpan<uint> expected, string phase)
    {
        Span<uint> actual = stackalloc uint[BufferStoreProbeWords];

        if (!TryReadGuestMemory(address, MemoryMarshal.AsBytes(actual)) || !actual.SequenceEqual(expected))
        {
            throw new InvalidOperationException($"Native buffer store probe found incorrect words {phase}.");
        }
    }
}
