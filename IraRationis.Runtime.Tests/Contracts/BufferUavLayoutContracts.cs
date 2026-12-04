// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.InteropServices;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Compute.Models;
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
            Require(CpuBufferUavLayout.TryNormalize(view, resource, address, 0, null, additionalFlag, stride,
                        out var start, out var length) && start == address + 3 * stride && length == 2 * stride,
                "Structured range uses element stride, not DWORD stride.");
            Require(CpuBufferUavLayout.TryNormalize(view, resource, address, stride, null, additionalFlag, 0,
                        out start, out length) && start == address + 3 * stride && length == 2 * stride,
                "Explicit structured consumer matches native stride.");
            Require(!CpuBufferUavLayout.TryNormalize(view, resource, address, 0, null, additionalFlag, 0,
                        out _, out _) &&
                    !CpuBufferUavLayout.TryNormalize(view, resource, address, 0, null, additionalFlag, stride + 4,
                        out _, out _) &&
                    !CpuBufferUavLayout.TryNormalize(view, resource, address, stride + 4, null, additionalFlag, 4,
                        out _, out _), "Unproved structured addressing or mismatched stride rejected.");
        }

        view.Anonymous.Buffer.StructureByteStride = 32;
        view.Anonymous.Buffer.Flags = D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_RAW;
        Require(!CpuBufferUavLayout.TryNormalize(view, resource, address, 0, null, additionalFlag, 12,
            out _, out _), "Structured RAW flag rejected.");
        view.Anonymous.Buffer.Flags = D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_NONE;
        view.Anonymous.Buffer.CounterOffsetInBytes = 4;
        Require(!CpuBufferUavLayout.TryNormalize(view, resource, address, 0, null, additionalFlag, 12,
            out _, out _), "Countered view rejected.");
        view.Anonymous.Buffer.CounterOffsetInBytes = 0;
        view.Anonymous.Buffer.FirstElement = ulong.MaxValue;
        Require(!CpuBufferUavLayout.TryNormalize(view, resource, address, 0, null, additionalFlag, 12,
            out _, out _), "Overflowing FirstElement rejected.");
        view.Anonymous.Buffer.FirstElement = 3;
        Require(!CpuBufferUavLayout.TryNormalize(view, resource, (ulong)nint.MaxValue - 3, 0, null,
            additionalFlag, 12, out _, out _), "Overflowing address rejected.");
        view.Anonymous.Buffer.NumElements = 0;
        Require(!CpuBufferUavLayout.TryNormalize(view, resource, address, 0, null, additionalFlag, 12,
            out _, out _), "Empty view rejected.");
        view.Anonymous.Buffer.NumElements = 2;
        view.Anonymous.Buffer.StructureByteStride = 30;
        Require(!CpuBufferUavLayout.TryNormalize(view, resource, address, 0, null, additionalFlag, 12,
            out _, out _), "Misaligned structured stride rejected.");
        view.Anonymous.Buffer.StructureByteStride = 0;
        view.Format = DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS;
        view.Anonymous.Buffer.Flags = D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_RAW;
        Require(CpuBufferUavLayout.TryNormalize(view, resource, address, 0, null, additionalFlag, 0,
                    out var rawStart, out var rawBytes) && rawStart == address + 12 && rawBytes == 8,
            "Raw DWORD addressing retained.");
        view.Format = DXGI_FORMAT.DXGI_FORMAT_R32_UINT;
        view.Anonymous.Buffer.Flags = D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_NONE;
        Require(CpuBufferUavLayout.TryNormalize(view, resource, address, 0, DXGI_FORMAT.DXGI_FORMAT_R32_UINT,
                    additionalFlag, 0, out var typedStart, out var typedBytes) && typedStart == address + 12 &&
                typedBytes == 8, "Typed DWORD addressing retained.");

        VerifyImmediateStore();
        Console.Error.WriteLine("Buffer UAV normalization and immediate-store contracts passed (CPU only).");
    }

    private static void VerifyImmediateStore()
    {
        // Authored native instruction sequence: different register and literal from live captures.
        uint[] code = [0xBE850380, 0x7E040287, 0xF4080002, 0xFA000000, 0xBF8CC07F,
            0xE0700010, 0x80000200, 0xBF810000];
        uint[] roots = [3, 0, 1, 17, 4];
        uint[] resources = [0x303, 0, 17, 32, 0x404];
        var program = new NativeProgram(NativeShaderStage.Compute, true, 3, 8, 0,
            MemoryMarshal.AsBytes(roots.AsSpan()).ToArray(), MemoryMarshal.AsBytes(resources.AsSpan()).ToArray(),
            [1, 1, 1], MemoryMarshal.AsBytes(code.AsSpan()).ToArray());
        Require(NativeBufferStoreCompiler.TryDecode(program, out var plan) && !plan.Typed && !plan.Indexed &&
                plan.ByteOffset == 16 && plan.First == 7 && plan.WordsPerStore == 1 &&
                plan.TryGetWriteWords(1, 1, 1, 0, 8, out var extent) && extent == 5 &&
                !plan.TryGetWriteWords(1, 1, 1, 0, 4, out _), "Constant offset store contract.");
        code[5] = 0xE0700011;
        Require(!NativeBufferStoreCompiler.TryDecode(program with { Code = MemoryMarshal.AsBytes(code.AsSpan()).ToArray() },
            out _), "Unaligned displacement rejected.");
        code[5] = 0xE0700020;
        Require(!NativeBufferStoreCompiler.TryDecode(program with { Code = MemoryMarshal.AsBytes(code.AsSpan()).ToArray() },
            out _), "Store past the declared structure rejected.");
        var invalid = plan with { ByteOffset = 12, Indexed = true };
        Require(!invalid.TryGetWriteWords(1, 1, 1, 4, 16, out _), "Unproved indexed displacement rejected.");
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition)
        {
            throw new InvalidOperationException(reason);
        }
    }
}
