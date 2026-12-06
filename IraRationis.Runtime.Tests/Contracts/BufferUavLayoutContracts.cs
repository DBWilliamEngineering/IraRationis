// /*
//  * @file BufferUavLayoutContracts.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Contracts\BufferUavLayoutContracts.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Runtime.Tests.Contracts;

internal static class BufferUavLayoutContracts
{
    internal static void Run()
    {
        const ulong address = 0x10000;
        const uint additionalFlag = 0x20000;

        var resource = new ResourceDescription
        {
            Dimension = 1, Width = 16384, Height = 1, DepthOrArraySize = 1, MipLevels = 1,
            SampleCount = 1, Layout = 1, Flags = 4 | additionalFlag
        };

        var view = new D3D12_UNORDERED_ACCESS_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_UNKNOWN,
            ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_BUFFER
        };

        view.Anonymous.Buffer.FirstElement = 3;
        view.Anonymous.Buffer.NumElements = 2;

        foreach (var stride in new uint[] { 4, 8, 12, 16, 20, 32, 56, 64, 128, 2048 })
        {
            view.Anonymous.Buffer.StructureByteStride = stride;

            Require(
                condition: CpuBufferUavLayout.TryNormalize(
                    view: view,
                    resource: resource,
                    address: address,
                    structureStride: 0,
                    typedFormat: null,
                    allowedAdditionalFlags: additionalFlag,
                    firstRecordBytes: stride,
                    start: out var start,
                    bytes: out var length)
                && start == address + 3 * stride
                && length == 2 * stride,
                reason: "Structured range uses element stride, not DWORD stride.");

            Require(
                condition: CpuBufferUavLayout.TryNormalize(
                    view: view,
                    resource: resource,
                    address: address,
                    structureStride: stride,
                    typedFormat: null,
                    allowedAdditionalFlags: additionalFlag,
                    firstRecordBytes: 0,
                    start: out start,
                    bytes: out length)
                && start == address + 3 * stride
                && length == 2 * stride,
                reason: "Explicit structured consumer matches native stride.");

            Require(
                condition: !CpuBufferUavLayout.TryNormalize(
                    view: view,
                    resource: resource,
                    address: address,
                    structureStride: 0,
                    typedFormat: null,
                    allowedAdditionalFlags: additionalFlag,
                    firstRecordBytes: 0,
                    start: out var _,
                    bytes: out var _)
                && !CpuBufferUavLayout.TryNormalize(
                    view: view,
                    resource: resource,
                    address: address,
                    structureStride: 0,
                    typedFormat: null,
                    allowedAdditionalFlags: additionalFlag,
                    firstRecordBytes: stride + 4,
                    start: out var _,
                    bytes: out var _)
                && !CpuBufferUavLayout.TryNormalize(
                    view: view,
                    resource: resource,
                    address: address,
                    structureStride: stride + 4,
                    typedFormat: null,
                    allowedAdditionalFlags: additionalFlag,
                    firstRecordBytes: 4,
                    start: out var _,
                    bytes: out var _),
                reason: "Unproved structured addressing or mismatched stride rejected.");
        }

        view.Anonymous.Buffer.StructureByteStride = 32;
        view.Anonymous.Buffer.Flags = D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_RAW;

        Require(
            condition: !CpuBufferUavLayout.TryNormalize(
                view: view,
                resource: resource,
                address: address,
                structureStride: 0,
                typedFormat: null,
                allowedAdditionalFlags: additionalFlag,
                firstRecordBytes: 12,
                start: out var _,
                bytes: out var _),
            reason: "Structured RAW flag rejected.");

        view.Anonymous.Buffer.Flags = D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_NONE;
        view.Anonymous.Buffer.CounterOffsetInBytes = 4;

        Require(
            condition: !CpuBufferUavLayout.TryNormalize(
                view: view,
                resource: resource,
                address: address,
                structureStride: 0,
                typedFormat: null,
                allowedAdditionalFlags: additionalFlag,
                firstRecordBytes: 12,
                start: out var _,
                bytes: out var _),
            reason: "Countered view rejected.");

        view.Anonymous.Buffer.CounterOffsetInBytes = 0;
        view.Anonymous.Buffer.FirstElement = ulong.MaxValue;

        Require(
            condition: !CpuBufferUavLayout.TryNormalize(
                view: view,
                resource: resource,
                address: address,
                structureStride: 0,
                typedFormat: null,
                allowedAdditionalFlags: additionalFlag,
                firstRecordBytes: 12,
                start: out var _,
                bytes: out var _),
            reason: "Overflowing FirstElement rejected.");

        view.Anonymous.Buffer.FirstElement = 3;

        Require(
            condition: !CpuBufferUavLayout.TryNormalize(
                view: view,
                resource: resource,
                address: (ulong)nint.MaxValue - 3,
                structureStride: 0,
                typedFormat: null,
                allowedAdditionalFlags: additionalFlag,
                firstRecordBytes: 12,
                start: out var _,
                bytes: out var _),
            reason: "Overflowing address rejected.");

        view.Anonymous.Buffer.NumElements = 0;

        Require(
            condition: !CpuBufferUavLayout.TryNormalize(
                view: view,
                resource: resource,
                address: address,
                structureStride: 0,
                typedFormat: null,
                allowedAdditionalFlags: additionalFlag,
                firstRecordBytes: 12,
                start: out var _,
                bytes: out var _),
            reason: "Empty view rejected.");

        view.Anonymous.Buffer.NumElements = 2;
        view.Anonymous.Buffer.StructureByteStride = 30;

        Require(
            condition: !CpuBufferUavLayout.TryNormalize(
                view: view,
                resource: resource,
                address: address,
                structureStride: 0,
                typedFormat: null,
                allowedAdditionalFlags: additionalFlag,
                firstRecordBytes: 12,
                start: out var _,
                bytes: out var _),
            reason: "Misaligned structured stride rejected.");

        view.Anonymous.Buffer.StructureByteStride = 0;
        view.Format = DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS;
        view.Anonymous.Buffer.Flags = D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_RAW;

        Require(
            condition: CpuBufferUavLayout.TryNormalize(
                view: view,
                resource: resource,
                address: address,
                structureStride: 0,
                typedFormat: null,
                allowedAdditionalFlags: additionalFlag,
                firstRecordBytes: 0,
                start: out var rawStart,
                bytes: out var rawBytes)
            && rawStart == address + 12
            && rawBytes == 8,
            reason: "Raw DWORD addressing retained.");

        view.Format = DXGI_FORMAT.DXGI_FORMAT_R32_UINT;
        view.Anonymous.Buffer.Flags = D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_NONE;

        Require(
            condition: CpuBufferUavLayout.TryNormalize(
                view: view,
                resource: resource,
                address: address,
                structureStride: 0,
                typedFormat: DXGI_FORMAT.DXGI_FORMAT_R32_UINT,
                allowedAdditionalFlags: additionalFlag,
                firstRecordBytes: 0,
                start: out var typedStart,
                bytes: out var typedBytes)
            && typedStart == address + 12
            && typedBytes == 8,
            reason: "Typed DWORD addressing retained.");

        VerifyImmediateStore();
        Console.Error.WriteLine(value: "Buffer UAV normalization and immediate-store contracts passed (CPU only).");
    }

    private static void VerifyImmediateStore()
    {
        // Authored native instruction sequence: different register and literal from live captures.
        uint[] code =
        [
            0xBE850380, 0x7E040287, 0xF4080002, 0xFA000000, 0xBF8CC07F,
            0xE0700010, 0x80000200, 0xBF810000
        ];

        uint[] roots = [3, 0, 1, 17, 4];
        uint[] resources = [0x303, 0, 17, 32, 0x404];

        var program = new NativeProgram(
            Stage: NativeShaderStage.Compute,
            Wave64: true,
            VectorRegisters: 3,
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

        Require(
            condition: NativeBufferStoreCompiler.TryDecode(
                program: program,
                plan: out var plan)
            && !plan.Typed
            && !plan.Indexed
            && plan.ByteOffset == 16
            && plan.First == 7
            && plan.WordsPerStore == 1
            && plan.TryGetWriteWords(
                groupsX: 1,
                groupsY: 1,
                groupsZ: 1,
                elementCount: 0,
                viewWords: 8,
                writeWords: out var extent)
            && extent == 5
            && !plan.TryGetWriteWords(
                groupsX: 1,
                groupsY: 1,
                groupsZ: 1,
                elementCount: 0,
                viewWords: 4,
                writeWords: out var _),
            reason: "Constant offset store contract.");

        code[5] = 0xE0700011;

        Require(
            condition: !NativeBufferStoreCompiler.TryDecode(
                program: program with
                {
                    Code = MemoryMarshal
                        .AsBytes(span: code.AsSpan())
                        .ToArray()
                },
                plan: out var _),
            reason: "Unaligned displacement rejected.");

        code[5] = 0xE0700020;

        Require(
            condition: !NativeBufferStoreCompiler.TryDecode(
                program: program with
                {
                    Code = MemoryMarshal
                        .AsBytes(span: code.AsSpan())
                        .ToArray()
                },
                plan: out var _),
            reason: "Store past the declared structure rejected.");

        var invalid = plan with { ByteOffset = 12, Indexed = true };

        Require(
            condition: !invalid.TryGetWriteWords(
                groupsX: 1,
                groupsY: 1,
                groupsZ: 1,
                elementCount: 4,
                viewWords: 16,
                writeWords: out var _),
            reason: "Unproved indexed displacement rejected.");
    }

    private static void Require(
        bool condition,
        string reason)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: reason);
        }
    }
}
