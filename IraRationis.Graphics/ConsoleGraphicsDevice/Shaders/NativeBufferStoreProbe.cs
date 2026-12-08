// /*
//  * @file NativeBufferStoreProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\NativeBufferStoreProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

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

    private static void VerifyNativeBufferStoreReplay(
        nint queue,
        nint allocator)
    {
        VerifyScalarWaveStoreContracts();
        VerifyRelocatedScalarStoreContracts();
        VerifyStridedBufferStoreContracts();
        VerifyPlacedBufferStoreDescriptorContract();
        VerifyGuestStoreGpuContracts(queue);

        var fixtureDirectory = Environment.GetEnvironmentVariable(variable: "IRX_BUFFER_STORE_PROBE_DIR");

        if (string.IsNullOrWhiteSpace(value: fixtureDirectory))
        {
            return;
        }

        var scalarRoot =
            ReadBufferStoreProbeFile(
                directory: fixtureDirectory,
                name: ScalarStoreProbeRoot,
                maximumBytes: MaximumRootSignatureBytes);

        var indexedRoot =
            ReadBufferStoreProbeFile(
                directory: fixtureDirectory,
                name: IndexedStoreProbeRoot,
                maximumBytes: MaximumRootSignatureBytes);

        var scalar = ReadBufferStoreProbeFile(
            directory: fixtureDirectory,
            name: ScalarStoreProbeShader,
            maximumBytes: NativeBufferStoreCompiler.MaximumContainerBytes);

        var indexed = ReadBufferStoreProbeFile(
            directory: fixtureDirectory,
            name: IndexedStoreProbeShader,
            maximumBytes: NativeBufferStoreCompiler.MaximumContainerBytes);

        var zeroArgs = ReadBufferStoreProbeFile(
            directory: fixtureDirectory,
            name: ZeroArgsProbeShader,
            maximumBytes: NativeBufferStoreCompiler.MaximumContainerBytes);

        var dispatchArgs = ReadBufferStoreProbeFile(
            directory: fixtureDirectory,
            name: DispatchArgsProbeShader,
            maximumBytes: NativeBufferStoreCompiler.MaximumContainerBytes);

        var alternateRoot = SerializeBufferStoreProbeRoot(descriptors: 1);
        var ambiguousRange = SerializeBufferStoreProbeRoot(descriptors: 2);

        if (!RootDescriptorResolver.HasSingleComputeUavTable(
                blob: alternateRoot,
                tableSlot: 0,
                constantSlot: null)
            || RootDescriptorResolver.HasSingleComputeUavTable(
                blob: ambiguousRange,
                tableSlot: 0,
                constantSlot: null)
            || RootDescriptorResolver.HasSingleComputeUavTable(
                blob: scalarRoot,
                tableSlot: 0,
                constantSlot: NativeBufferStorePlan.CountRootSlot)
            || RootDescriptorResolver.HasSingleComputeUavTable(
                blob: indexedRoot,
                tableSlot: 0,
                constantSlot: null))
        {
            throw new InvalidOperationException(message: "Native buffer store root layout regression failed.");
        }

        VerifyNativeBufferStoreFixture(
            queue: queue,
            allocator: allocator,
            rootBytes: scalarRoot,
            shader: scalar,
            format: DXGI_FORMAT.DXGI_FORMAT_R32_UINT,
            groups: 1,
            count: null,
            literalWords: [0]);

        VerifyNativeBufferStoreFixture(
            queue: queue,
            allocator: allocator,
            rootBytes: alternateRoot,
            shader: scalar,
            format: DXGI_FORMAT.DXGI_FORMAT_R32_UINT,
            groups: 1,
            count: null,
            literalWords: [0]);

        VerifyNativeBufferStoreFixture(
            queue: queue,
            allocator: allocator,
            rootBytes: indexedRoot,
            shader: indexed,
            format: DXGI_FORMAT.DXGI_FORMAT_R32_UINT,
            groups: BufferStoreProbeGroups,
            count: BufferStoreProbeElementCount,
            literalWords: []);

        VerifyNativeBufferStoreFixture(
            queue: queue,
            allocator: allocator,
            rootBytes: indexedRoot,
            shader: indexed,
            format: DXGI_FORMAT.DXGI_FORMAT_R32_UINT,
            groups: BufferStoreProbeGroups,
            count: BufferStoreProbeElementCount,
            literalWords: [],
            indirect: true);

        VerifyNativeBufferStoreFixture(
            queue: queue,
            allocator: allocator,
            rootBytes: scalarRoot,
            shader: zeroArgs,
            format: DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS,
            groups: 1,
            count: null,
            literalWords: [0, 0, 0, 0]);

        VerifyNativeBufferStoreFixture(
            queue: queue,
            allocator: allocator,
            rootBytes: scalarRoot,
            shader: dispatchArgs,
            format: DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS,
            groups: 1,
            count: null,
            literalWords: [0, 1, 1]);

        VerifyNativeBufferStoreFixture(
            queue: queue,
            allocator: allocator,
            rootBytes: scalarRoot,
            shader: dispatchArgs,
            format: DXGI_FORMAT.DXGI_FORMAT_UNKNOWN,
            groups: 1,
            count: null,
            literalWords: [0, 1, 1],
            structureStride: 32);

        VerifyNativeBufferStoreFixture(
            queue: queue,
            allocator: allocator,
            rootBytes: scalarRoot,
            shader: dispatchArgs,
            format: DXGI_FORMAT.DXGI_FORMAT_UNKNOWN,
            groups: 1,
            count: null,
            literalWords: [0, 1, 1],
            structureStride: 56);

        VerifyOptionalOffsetStore(
            name: "F5E65C068570E1E961786221F37D966C4E9C26A8F601DEB4FBE0DEFF603BA4E5.cdxil",
            stride: 64);

        VerifyOptionalOffsetStore(
            name: "558A02972F49A3BFE3957EA68F8E5E423DCA5785E9B8A50EBA6F032864418668.cdxil",
            stride: 56);

        void VerifyOptionalOffsetStore(
            string name,
            uint stride)
        {
            if (File.Exists(
                    path: Path.Combine(
                        path1: fixtureDirectory,
                        path2: name)))
            {
                var shader = ReadBufferStoreProbeFile(
                    directory: fixtureDirectory,
                    name: name,
                    maximumBytes: NativeBufferStoreCompiler.MaximumContainerBytes);

                VerifyNativeBufferStoreFixture(
                    queue: queue,
                    allocator: allocator,
                    rootBytes: scalarRoot,
                    shader: shader,
                    format: DXGI_FORMAT.DXGI_FORMAT_UNKNOWN,
                    groups: 1,
                    count: null,
                    literalWords: [1],
                    structureStride: stride,
                    byteOffset: 12);
            }
        }

        // Optional local inventory fixture; no captured shader data is distributed with IRX.
        const string stridedName = "3BE4277983981CFD5B4FDD05505CF44E3A91B7149BE735FC2F0243E4CB212926.cdxil";

        if (File.Exists(
                path: Path.Combine(
                    path1: fixtureDirectory,
                    path2: stridedName)))
        {
            var strided = ReadBufferStoreProbeFile(
                directory: fixtureDirectory,
                name: stridedName,
                maximumBytes: NativeBufferStoreCompiler.MaximumContainerBytes);

            VerifyNativeBufferStoreFixture(
                queue: queue,
                allocator: allocator,
                rootBytes: indexedRoot,
                shader: strided,
                format: DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS,
                groups: 1,
                count: 16,
                literalWords: [0, 1, 1, 0],
                strided: true);

            VerifyNativeBufferStoreFixture(
                queue: queue,
                allocator: allocator,
                rootBytes: indexedRoot,
                shader: strided,
                format: DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS,
                groups: 1,
                count: 20,
                literalWords: [0, 1, 1, 0],
                strided: true);

            Console.WriteLine(
                value:
                "[graphics-probe] Native strided store: contiguous and sparse exact output passed (CPU-backed).");
        }

        Console.WriteLine(
            value:
            "[graphics-probe] Native buffer stores: two captured meshlet clears, two argument seeds, alternate root layout, and exact submission output passed (CPU-backed).");
    }

    private static void VerifyRelocatedScalarStoreContracts()
    {
        // Authored synthetic fixture: noncanonical table slot, relocated pair,
        // scalar constants, two separated stores. No captured shader is embedded.
        uint[] code =
        [
            0xBE820305, 0xBE830380, 0xBE860387, 0xF4080001, 0xFA000000,
            0x7E000206, 0x7E020288, 0x7E040289, 0xBF8CC07F,
            0xE07C0000, 0x80000000, 0xE07C0020, 0x80000000, 0xBF810000
        ];

        uint[] roots = [3, 0, 1, 17, 0x105];
        uint[] resources = [0x303, 0, 17, 1, 0x10504];

        var program = new NativeProgram(
            Stage: NativeShaderStage.Compute,
            Wave64: true,
            VectorRegisters: 3,
            ScalarRegisters: 9,
            LocalBytes: 0,
            RootLayout: MemoryMarshal
                .AsBytes(span: roots.AsSpan())
                .ToArray(),
            UsedResources: MemoryMarshal
                .AsBytes(span: resources.AsSpan())
                .ToArray(),
            Threads: [1, 1, 1],
            Code: MemoryMarshal
                .AsBytes(span: code.AsSpan())
                .ToArray());

        if (!NativeBufferStoreCompiler.TryDecode(
                program: program,
                plan: out var plan)
            || !plan.RelocatedScalarTable
            || plan.WordsPerStore != 3
            || plan.First != 7
            || plan.Second != 8
            || plan.Third != 9
            || !plan
                .ScalarStoreOffsets.AsSpan()
                .SequenceEqual(other: new uint[] { 0, 32 })
            || !plan.TryGetWriteWords(
                groupsX: 1,
                groupsY: 1,
                groupsZ: 1,
                elementCount: 0,
                viewWords: 11,
                writeWords: out var extent)
            || extent != 11
            || plan.TryGetWriteWords(
                groupsX: 1,
                groupsY: 1,
                groupsZ: 1,
                elementCount: 0,
                viewWords: 10,
                writeWords: out var _))
        {
            throw new InvalidOperationException(message: "Relocated scalar store sequence contract failed.");
        }

        // R07 SALU store propagation: s_movk_i32 s6,5; s_add_u32 s6,s6,2.
        // The later v_mov reads s6. Root coordinates and store effects remain identical.
        uint[] scalarCode =
        [
            0xBE820305, 0xBE830380, 0xB0060005, 0x80068206,
            0xF4080001, 0xFA000000, 0x7E000206, 0x7E020288, 0x7E040289,
            0xBF8CC07F, 0xE07C0000, 0x80000000, 0xE07C0020, 0x80000000, 0xBF810000
        ];

        var scalarProgram = program with
        {
            Code = MemoryMarshal
                .AsBytes(span: scalarCode.AsSpan())
                .ToArray()
        };

        if (!NativeBufferStoreCompiler.TryDecode(
                program: scalarProgram,
                plan: out var folded)
            || !folded.RelocatedScalarTable
            || folded.First != 7
            || folded.Second != 8
            || folded.Third != 9
            || !folded
                .ScalarStoreOffsets.AsSpan()
                .SequenceEqual(other: new uint[] { 0, 32 }))
        {
            throw new InvalidOperationException(message: "R07 SALU store propagation failed.");
        }

        scalarCode[3] = 0x80068207; // Unknown s7 must not fold.

        if (NativeBufferStoreCompiler.TryDecode(
                program: scalarProgram with
                {
                    Code = MemoryMarshal
                        .AsBytes(span: scalarCode.AsSpan())
                        .ToArray()
                },
                plan: out var _))
        {
            throw new InvalidOperationException(message: "Unknown SALU source accepted.");
        }

        scalarCode[3] = 0x80028206; // Attempt to overwrite descriptor-table pointer.

        if (NativeBufferStoreCompiler.TryDecode(
                program: scalarProgram with
                {
                    Code = MemoryMarshal
                        .AsBytes(span: scalarCode.AsSpan())
                        .ToArray()
                },
                plan: out var _))
        {
            throw new InvalidOperationException(message: "SALU table alias accepted.");
        }

        VerifyHeterogeneousStoreKernel(program: program);

        code[11] = 0xE07C0004;

        if (NativeBufferStoreCompiler.TryDecode(
                program: program with
                {
                    Code = MemoryMarshal
                        .AsBytes(span: code.AsSpan())
                        .ToArray()
                },
                plan: out var _))
        {
            throw new InvalidOperationException(message: "Overlapping scalar store sequence accepted.");
        }
    }

    private static void VerifyScalarWaveStoreContracts()
    {
        // Authored one-lane, one-store program. Unused sampler root entries
        // must not alter the meaning of the unique live UAV binding.
        uint[] code =
        [
            0xBE850380, 0xF4080002, 0xFA000000, 0x7E000287,
            0xBF8CC07F, 0xE0700000, 0x80000000, 0xBF810000
        ];

        uint[] roots = [4, 0, 0, 9, 0, 3, 0, 1, 17, 4];
        uint[] resources = [0x303, 0, 17, 1, 0x404];

        var program = new NativeProgram(
            Stage: NativeShaderStage.Compute,
            Wave64: false,
            VectorRegisters: 4,
            ScalarRegisters: 8,
            LocalBytes: 0,
            RootLayout: MemoryMarshal
                .AsBytes(span: roots.AsSpan())
                .ToArray(),
            UsedResources: MemoryMarshal
                .AsBytes(span: resources.AsSpan())
                .ToArray(),
            Threads: [1, 1, 1],
            Code: MemoryMarshal
                .AsBytes(span: code.AsSpan())
                .ToArray());

        if (!NativeBufferStoreCompiler.TryDecode(
                program: program,
                plan: out var plan)
            || plan.Indexed
            || plan.Typed
            || plan.WordsPerStore != 1
            || plan.First != 7
            || !NativeBufferStoreCompiler.TryDecode(
                program: program with { Wave64 = true },
                plan: out var wave64)
            || wave64 != plan
            || NativeBufferStoreCompiler.TryDecode(
                program: program with { Threads = [64, 1, 1] },
                plan: out var _))
        {
            throw new InvalidOperationException(message: "Scalar wave-width store contract failed.");
        }

        // R07 introduced a second semantic decoder for the same scalar body.
        // Full invocation metadata must not change a validated direct-table ABI.
        var metadata = new byte[0x34];
        BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(0x24), 0xA);
        BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(0x28), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(0x2C), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(0x30), 1);
        if (!NativeBufferStoreCompiler.TryDecode(program with { StageMetadata = metadata }, out var direct)
            || direct != plan || direct.RelocatedScalarTable || !direct.RecordStores.IsDefault)
        {
            throw new InvalidOperationException("Invocation metadata changed the validated scalar store binding ABI.");
        }

        // Same native binding and store contract, but the data is computed by VALU.
        // v_mov_b32 v0,7; v_add_nc_u32 v0,3,v0; store v0.
        uint[] arithmetic =
        [
            0xBE850380, 0xF4080002, 0xFA000000, 0x7E000287,
            0x4A000083, 0xBF8CC07F, 0xE0700000, 0x80000000, 0xBF810000
        ];

        var arithmeticProgram = program with
        {
            Code = MemoryMarshal
                .AsBytes(span: arithmetic.AsSpan())
                .ToArray()
        };

        if (!NativeBufferStoreCompiler.TryDecode(
                program: arithmeticProgram,
                plan: out var folded)
            || folded.First != 10)
        {
            throw new InvalidOperationException(message: "Constant VALU store folding contract failed.");
        }

        // Reading an uninitialized vector register must never become a literal.
        arithmetic[4] = 0x4A000283;

        if (NativeBufferStoreCompiler.TryDecode(
                program: arithmeticProgram with
                {
                    Code = MemoryMarshal
                        .AsBytes(span: arithmetic.AsSpan())
                        .ToArray()
                },
                plan: out var _))
        {
            throw new InvalidOperationException(message: "Unknown vector source was accepted as a constant.");
        }

        // An ambiguous live root cannot be selected by array position.
        roots[0] = 3;
        roots[2] = 1;
        roots[3] = 17;
        roots[4] = 4;

        if (NativeBufferStoreCompiler.TryDecode(
                program: program with
                {
                    RootLayout = MemoryMarshal
                        .AsBytes(span: roots.AsSpan())
                        .ToArray()
                },
                plan: out var _))
        {
            throw new InvalidOperationException(message: "Scalar store accepted duplicate live root coordinates.");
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

        var program = new NativeProgram(
            Stage: NativeShaderStage.Compute,
            Wave64: true,
            VectorRegisters: 5,
            ScalarRegisters: 14,
            LocalBytes: 0,
            RootLayout: MemoryMarshal
                .AsBytes(span: roots.AsSpan())
                .ToArray(),
            UsedResources: MemoryMarshal
                .AsBytes(span: resources.AsSpan())
                .ToArray(),
            Threads: [64, 1, 1],
            Code: MemoryMarshal
                .AsBytes(span: code.AsSpan())
                .ToArray());

        if (!NativeBufferStoreCompiler.TryDecode(
                program: program,
                plan: out var plan)
            || !plan.Strided
            || plan.Typed
            || plan.WordsPerStore != 4
            || plan.First != 7
            || plan.Second != 8
            || plan.Third != 10
            || plan.Fourth != 9
            || !plan.TryGetWriteWords(
                groupsX: 1,
                groupsY: 1,
                groupsZ: 1,
                elementCount: 16,
                viewWords: 256,
                writeWords: out var contiguous)
            || contiguous != 256
            || !plan.TryGetWriteWords(
                groupsX: 1,
                groupsY: 1,
                groupsZ: 1,
                elementCount: 20,
                viewWords: 320,
                writeWords: out var sparse)
            || sparse != 319
            || plan.TryGetWriteWords(
                groupsX: 1,
                groupsY: 1,
                groupsZ: 1,
                elementCount: 12,
                viewWords: 512,
                writeWords: out var _)
            || plan.TryGetWriteWords(
                groupsX: 1,
                groupsY: 1,
                groupsZ: 1,
                elementCount: 18,
                viewWords: 512,
                writeWords: out var _)
            || plan.TryGetWriteWords(
                groupsX: 2,
                groupsY: 1,
                groupsZ: 1,
                elementCount: 16,
                viewWords: 256,
                writeWords: out var _)
            || plan.TryGetWriteWords(
                groupsX: 1,
                groupsY: 1,
                groupsZ: 1,
                elementCount: uint.MaxValue - 3,
                viewWords: int.MaxValue,
                writeWords: out var _)
            || plan.TryGetWriteWords(
                groupsX: 1,
                groupsY: 2,
                groupsZ: 1,
                elementCount: 16,
                viewWords: 512,
                writeWords: out var _)
            || !IsBufferStoreCommandList(listType: (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT)
            || !IsBufferStoreCommandList(listType: (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_COMPUTE)
            || IsBufferStoreCommandList(listType: (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_COPY))
        {
            throw new InvalidOperationException(
                message: "Native strided buffer-store semantic or extent contract failed.");
        }

        // Reject a changed address data dependency and an unproved store encoding.
        code[10] = 0x00020203;

        if (NativeBufferStoreCompiler.TryDecode(
                program: program with
                {
                    Code = MemoryMarshal
                        .AsBytes(span: code.AsSpan())
                        .ToArray()
                },
                plan: out var _))
        {
            throw new InvalidOperationException(message: "Strided store accepted an unproved lane address.");
        }

        code[10] = 0x00020403;
        code[13] = 0xE0782000;

        if (NativeBufferStoreCompiler.TryDecode(
                program: program with
                {
                    Code = MemoryMarshal
                        .AsBytes(span: code.AsSpan())
                        .ToArray()
                },
                plan: out var _))
        {
            throw new InvalidOperationException(message: "Strided store accepted a different addressing mode.");
        }

        Console.WriteLine(
            value: "[graphics-probe] Native strided store semantic, bounds and command-list contracts passed.");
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
        var resource = HostBufferDescription(bytes: 128 * sizeof(uint));
        resource.Flags = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
        Span<byte> bytes = stackalloc byte[PlacedBufferStoreViewBytes];
        bytes.Clear();

        MemoryMarshal.Write(
            destination: bytes,
            value: in descriptor);

        BinaryPrimitives.WriteUInt64LittleEndian(
            destination: bytes[PlacedBufferStoreAddressOffset..],
            value: address);

        var tableStorage = stackalloc byte[PlacedBufferStoreViewBytes];
        var handle = (ulong)(nuint)tableStorage;

        fixed (byte* view = bytes)
        {
            RecordDescriptor(
                kind: PlacedBufferStoreUavKind,
                heapKind: 0,
                handle: handle,
                resource: 0,
                counter: 0,
                description: (uint*)view,
                words: PlacedBufferStoreViewBytes / sizeof(uint),
                extra: (uint*)&resource,
                extraWords: PlacedBufferStoreResourceBytes / sizeof(uint));
        }

        if (!TryResolvePlacedBufferStoreTarget(
                handle: handle,
                typed: true,
                view: out var resolved)
            || resolved.Resource != 0
            || resolved.Address != address + 3 * sizeof(uint)
            || resolved.Bytes != 65 * sizeof(uint)
            || TryResolvePlacedBufferStoreTarget(
                handle: handle,
                typed: false,
                view: out var _))
        {
            throw new InvalidOperationException(message: "Placed UAV structural resolution contract failed.");
        }

        foreach (var stride in new uint[] { 16, 32, 56, 64, 128 })
        {
            descriptor.Format = DXGI_FORMAT.DXGI_FORMAT_UNKNOWN;
            descriptor.Anonymous.Buffer.StructureByteStride = stride;
            descriptor.Anonymous.Buffer.FirstElement = 1;
            descriptor.Anonymous.Buffer.NumElements = 2;

            MemoryMarshal.Write(
                destination: bytes,
                value: in descriptor);

            fixed (byte* placedView = bytes)
            {
                RecordDescriptor(
                    kind: PlacedBufferStoreUavKind,
                    heapKind: 0,
                    handle: handle,
                    resource: 0,
                    counter: 0,
                    description: (uint*)placedView,
                    words: PlacedBufferStoreViewBytes / sizeof(uint),
                    extra: (uint*)&resource,
                    extraWords: PlacedBufferStoreResourceBytes / sizeof(uint));
            }

            if (!TryResolvePlacedBufferStoreTarget(
                    handle: handle,
                    typed: false,
                    view: out resolved,
                    firstRecordBytes: 12)
                || resolved.Address != address + stride
                || resolved.Bytes != 2 * stride
                || TryResolvePlacedBufferStoreTarget(
                    handle: handle,
                    typed: false,
                    view: out var _)
                || TryResolvePlacedBufferStoreTarget(
                    handle: handle,
                    typed: false,
                    view: out var _,
                    structureStride: stride,
                    firstRecordBytes: stride + sizeof(uint)))
            {
                throw new InvalidOperationException(message: "Placed structured UAV range contract failed.");
            }
        }

        Console.WriteLine(
            value: "[graphics-probe] Placed typed and structured UAV contracts passed (no backing publication).");
    }

    private static byte[] ReadBufferStoreProbeFile(
        string directory,
        string name,
        int maximumBytes)
    {
        var file = new FileInfo(
            fileName: Path.Combine(
                path1: directory,
                path2: name));

        if (!file.Exists || file.Length is <= 0 || file.Length > maximumBytes)
        {
            throw new InvalidDataException(
                message: $"Native buffer store fixture missing or too large: {file.FullName}");
        }

        return File.ReadAllBytes(path: file.FullName);
    }

    private static byte[] SerializeBufferStoreProbeRoot(
        uint descriptors)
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
            CheckHostResult(
                resultCode: SerializeWorkbenchRoot(
                    description: &description,
                    blob: &blob,
                    errors: &errors),
                operation: "buffer store probe root serialization");

            RequireHostObject(
                value: blob,
                name: "buffer store probe root blob");

            return ReadShaderBlob(
                blob: blob,
                limit: MaximumRootSignatureBytes);
        }
        finally
        {
            ReleaseHostObject(value: errors);
            ReleaseHostObject(value: blob);
        }
    }

    private static void VerifyNativeBufferStoreFixture(
        nint queue,
        nint allocator,
        byte[] rootBytes,
        byte[] shader,
        DXGI_FORMAT format,
        uint groups,
        uint? count,
        ReadOnlySpan<uint> literalWords,
        bool strided = false,
        uint structureStride = 0,
        uint byteOffset = 0,
        bool indirect = false)
    {
        nint resource = 0, root = 0, pipeline = 0, list = 0, arguments = 0, commandSignature = 0;

        try
        {
            var resourceDescription = HostBufferDescription(bytes: BufferStoreProbeWords * sizeof(uint));

            resourceDescription.Flags = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
            resource = CreateTransferProbeResource(description: resourceDescription);

            var address = ((ResourceObject*)resource)->Address;

            Span<uint> expected = stackalloc uint[BufferStoreProbeWords];

            expected.Fill(value: BufferStoreProbeCanary);

            WriteGuestBufferWords(
                address: address,
                words: expected);

            var rootId = RootSignatureId;
            var pipelineId = PipelineId;

            delegate* unmanaged[Stdcall]<nint, uint, byte*, nuint, Guid*, nint*, int> createRoot = &CreateRootSignature;

            fixed (byte* signature = rootBytes)
            {
                fixed (byte* code = shader)
                {
                    CheckHostResult(
                        resultCode: createRoot(
                            0,
                            0,
                            signature,
                            (nuint)rootBytes.Length,
                            &rootId,
                            &root),
                        operation: "buffer store probe guest root");

                    RequireHostObject(
                        value: root,
                        name: "buffer store probe guest root");

                    var description = new ComputeDescription { Root = root, Code = code, Size = (nuint)shader.Length };

                    CheckHostResult(
                        resultCode: CreateComputePipelineCore(
                            description: &description,
                            extensionCount: 0,
                            iid: &pipelineId,
                            output: &pipeline),
                        operation: "buffer store probe guest pipeline");

                    RequireHostObject(
                        value: pipeline,
                        name: "buffer store probe guest pipeline");
                }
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

            view.Anonymous.Buffer.NumElements = structureStride != 0
                ? 1
                : strided
                    ? (groups * NativeBufferStorePlan.IndexedGroupWidth - 1) * (count!.Value / sizeof(uint))
                    + (uint)literalWords.Length
                    + 1
                    : count.HasValue
                        ? BufferStoreProbeElementCount + 1
                        : (uint)literalWords.Length;

            view.Anonymous.Buffer.Flags = format == DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS
                ? D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_RAW
                : D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_NONE;

            RecordDescriptor(
                kind: RawCoalescingUavToken,
                heapKind: 0,
                handle: table,
                resource: resource,
                counter: 0,
                description: (uint*)&view,
                words: RawCoalescingViewBytes / sizeof(uint));

            var listId = HostListId;

            CheckHostResult(
                resultCode: NewList(
                    nodes: 0,
                    kind: (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT,
                    allocator: allocator,
                    pipeline: 0,
                    iid: &listId,
                    output: &list),
                operation: "buffer store probe command list");

            RequireHostObject(
                value: list,
                name: "buffer store probe command list");

            BindPipelineCore(
                self: list,
                pipeline: pipeline);

            BindRootCore(
                self: list,
                root: root,
                compute: true);

            BindTableCore(
                self: list,
                slot: 0,
                handle: table,
                compute: true);

            if (count is { } elements)
            {
                BindConstantsCore(
                    self: list,
                    slot: NativeBufferStorePlan.CountRootSlot,
                    count: 1,
                    values: &elements,
                    offset: 1,
                    compute: true);

                if (TryReadBufferStoreCount(
                        state: StateFor(self: list)
                            .Compute,
                        indexed: true,
                        count: out var _))
                {
                    throw new InvalidOperationException(
                        message: "Native buffer store accepted an unwritten count word.");
                }

                BindConstantsCore(
                    self: list,
                    slot: NativeBufferStorePlan.CountRootSlot,
                    count: 1,
                    values: &elements,
                    offset: 0,
                    compute: true);
            }

            if (indirect)
            {
                arguments = CreateTransferProbeResource(description: HostBufferDescription(bytes: 16));
                var argumentAddress = ((ResourceObject*)arguments)->Address;

                WriteGuestBufferWords(
                    address: argumentAddress,
                    words: [0U, 0U, 1U, 1U]);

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

                CheckHostResult(
                    resultCode: createSignature(
                        0,
                        &signature,
                        0,
                        &signatureId,
                        &commandSignature),
                    operation: "indirect store probe signature");

                if (!TryRecordIndirectDispatch(
                        list: list,
                        signature: commandSignature,
                        max: 1,
                        arguments: arguments,
                        offset: 4,
                        count: arguments,
                        countOffset: 0))
                {
                    throw new InvalidOperationException(
                        message: "Indirect buffer store fixture refused while recording.");
                }

                // A live packet written after recording must be consumed at execution.
                WriteGuestBufferWords(
                    address: argumentAddress,
                    words: [1U, groups, 1U, 1U]);
            }
            else if (!TryRecordColorLutCompute(
                         self: list,
                         coordinateX: groups,
                         coordinateY: 1,
                         coordinateZ: 1))
            {
                throw new InvalidOperationException(
                    message: "Native buffer store fixture was refused while recording.");
            }

            RequireBufferStoreProbeOutput(
                address: address,
                expected: expected,
                phase: "before submission");

            if (count.HasValue)
            {
                var laterCount = 1U;

                BindConstantsCore(
                    self: list,
                    slot: NativeBufferStorePlan.CountRootSlot,
                    count: 1,
                    values: &laterCount,
                    offset: 0,
                    compute: true);

                if (strided)
                {
                    var stride = (int)count.Value / sizeof(uint);
                    var records = (int)(groups * NativeBufferStorePlan.IndexedGroupWidth);

                    for (var record = 0; record < records; record++)
                    {
                        literalWords.CopyTo(destination: expected[(BufferStoreProbeFirstElement + record * stride)..]);
                    }
                }
                else
                {
                    expected
                        .Slice(
                            start: BufferStoreProbeFirstElement,
                            length: (int)count.Value)
                        .Clear();
                }
            }
            else
            {
                var elementWords = structureStride == 0
                    ? 1
                    : (int)(structureStride / sizeof(uint));

                var offset = BufferStoreProbeFirstElement * elementWords + (int)(byteOffset / sizeof(uint));
                literalWords.CopyTo(destination: expected[offset..]);
            }

            delegate* unmanaged[Stdcall]<nint, int> close = &CloseList;

            CheckHostResult(
                resultCode: close(list),
                operation: "buffer store probe close");

            SubmitWithCommandMemory(
                queue: queue,
                list: list,
                hostList: Host(value: list));

            RequireBufferStoreProbeOutput(
                address: address,
                expected: expected,
                phase: "after submission");
        }
        finally
        {
            ReleaseProbe(value: ref list);
            ReleaseProbe(value: ref commandSignature);
            ReleaseProbe(value: ref arguments);
            ReleaseProbe(value: ref pipeline);
            ReleaseProbe(value: ref root);
            ReleaseProbe(value: ref resource);
        }
    }

    private static void RequireBufferStoreProbeOutput(
        ulong address,
        ReadOnlySpan<uint> expected,
        string phase)
    {
        Span<uint> actual = stackalloc uint[BufferStoreProbeWords];

        if (!TryReadGuestMemory(
                address: address,
                destination: MemoryMarshal.AsBytes(span: actual))
            || !actual.SequenceEqual(other: expected))
        {
            throw new InvalidOperationException(message: $"Native buffer store probe found incorrect words {phase}.");
        }
    }
}
