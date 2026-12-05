/*
 * @file ComputeBindingContracts.cs
 * @description Exercises compute binding routes, written constants and buffer alias extents with authored inputs.
 * @author Damon William
 * @date 2026-12-04
 */

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.RootSignatures;
using IraRationis.Graphics.RootSignatures.Models;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Containers.Models;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Runtime.Tests.Contracts;

internal static class ComputeBindingContracts
{
    internal static void Run()
    {
        VerifyBindingRoutes();
        VerifyConstantWrites();
        VerifyBufferViews();
        VerifyStructuredReadPrefixes();

        Console.WriteLine("Compute resource routing, written constants and buffer ranges passed.");
    }

    private static void VerifyBindingRoutes()
    {
        var validation = Words(
            [24, 0, 0, 0, 0, 0, 0, 4, 24,
             3, 1, 78, 78, 2, 0,
             2, 0, 501, 501, 13, 0,
             1, 1, 14, 14, 14, 0,
             4, 2, 19, 19, 16, 0]);
        var container = new ShaderContainer([], 1, 0, [new ShaderPart("PSV0", 0, validation)]);
        var rootBlob = Container("RTS0"u8,
            [2, 2, 24, 1, 92, 0,
             0, 0, 48, 1, 0, 56,
             1, 68, 501, 0, 2,
             0, 1, 78, 1, 0, 5,
             0, 3, 3, 3, 0, 1, 8, 0, 0, 0x7F7FFFFF, 14, 1, 0]);
        var nativeRoots = Words([3, 16, 1, 78, 4, 0, 0, 2, 501, 0x0105, 4, 0, 0, 14, 0x0A00]);
        var resources = Words([0x0300, 16, 78, 4, 0x0408, 0x0002, 0, 501, 0, 0x010504,
            0x0401, 0, 14, 0, 0x0A0004]);
        var program = new NativeProgram(NativeShaderStage.Compute, true, 4, 16, 0,
            nativeRoots, resources, [64, 1, 1], []);

        var declarations = PipelineResourceTable.Read(container);
        Require(declarations[3].Shape == PipelineResourceShape.AccelerationStructure,
            "Acceleration structures retain their declared shape under the PSV raw SRV class.");

        var routes = ComputeBindingPlan.Read(container, program, rootBlob);

        Require(routes.Length == 3 && routes[0].HasCapturedHostBinding && routes[0].Declaration.Space == 1 &&
                routes[0].HostDescriptorIndex == 5 && routes[0].Guest.TryGetTableByteOffset(out var offset) && offset == 64,
            "Guest table bytes and host indices use their own coordinates.");
        Require(routes[1] is { Form: ComputeBindingForm.Constants, HostParameter: 1, ConstantWords: 2 },
            "Inline constants resolve their exact word count.");
        Require(routes[2] is { Form: ComputeBindingForm.StaticSampler, HostParameter: null, HasCapturedHostBinding: true },
            "Static samplers resolve without a descriptor heap index.");

        const int rootHeaderBytes = 44;
        const int rangeCountOffset = rootHeaderBytes + 68 + sizeof(uint);
        const int rangeRegisterOffset = rootHeaderBytes + 68 + 2 * sizeof(uint);
        const int staticSamplerRegisterOffset = rootHeaderBytes + 92 + 10 * sizeof(uint);
        const int validationUpperBoundOffset = (9 + 3) * sizeof(uint);

        var rangedValidation = (byte[])validation.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(rangedValidation.AsSpan(validationUpperBoundOffset), 79);
        var rangedContainer = container with { Parts = [new ShaderPart("PSV0", 0, rangedValidation)] };

        Require(!ComputeBindingPlan.Read(rangedContainer, program, rootBlob)[0].HasCapturedHostBinding,
            "One desktop descriptor cannot cover a wider shader declaration.");

        BinaryPrimitives.WriteUInt32LittleEndian(rootBlob.AsSpan(rangeCountOffset), 2);
        Require(ComputeBindingPlan.Read(rangedContainer, program, rootBlob)[0].HasCapturedHostBinding,
            "A full register range can be routed through one desktop range.");

        BinaryPrimitives.WriteUInt32LittleEndian(rootBlob.AsSpan(rangeRegisterOffset), 79);
        BinaryPrimitives.WriteUInt32LittleEndian(rootBlob.AsSpan(staticSamplerRegisterOffset), 15);

        var partial = ComputeBindingPlan.Read(container, program, rootBlob);
        Require(partial[0] is { HasCapturedHostBinding: false, HostDescriptorIndex: null } &&
                partial[1].HasCapturedHostBinding && !partial[2].HasCapturedHostBinding,
            "Missing desktop entries preserve guest routes without claiming host bindings.");

        Reject(() => PipelineResourceTable.Read(container with { Parts = [new ShaderPart("PSV0", 0, validation[..^1])] }));
        Reject(() => ComputeBindingPlan.Read(container, program with { RootLayout = nativeRoots[..^20] }, rootBlob));
    }

    private static void VerifyConstantWrites()
    {
        const uint rootSlot = 1;
        var root = new RecordedRootState();
        root.SetConstants(rootSlot, 1, [42]);

        Require(!root.TryGetConstants(rootSlot, 0, 2, out _), "A partial write leaves the first word unavailable.");

        root.SetConstants(rootSlot, 0, [0]);
        root.SetConstants(rootSlot, 63, [11]);

        Require(root.TryGetConstants(rootSlot, 0, 2, out var words) && words.SequenceEqual([0U, 42U]) &&
                root.TryGetConstants(rootSlot, 63, 1, out var last) && last[0] == 11 &&
                !root.TryGetConstants(rootSlot, 63, 2, out _) &&
                !root.TryGetConstants(rootSlot, 0, 64, out _),
            "Explicit zero, high bit, holes and out-of-range requests remain distinct.");

        root.SetConstants(rootSlot, 0, new uint[64]);
        Require(root.TryGetConstants(rootSlot, 0, 64, out _), "A full 64-word write covers the entire span.");

        root.ClearArguments();
        Require(!root.TryGetFirstConstant(rootSlot, out _), "A root change discards prior constant words.");
    }

    private static void VerifyBufferViews()
    {
        const ulong start = 0x10000000;
        const uint bytes = 192 * 1024 * 1024;
        var buffer = new ResourceDescription
        {
            Dimension = (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_BUFFER,
            Width = bytes, Height = 1, DepthOrArraySize = 1, MipLevels = 1, SampleCount = 1,
            Layout = (uint)D3D12_TEXTURE_LAYOUT.D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
            Flags = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS
        };
        var srv = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS,
            ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_BUFFER
        };
        srv.Anonymous.Buffer.NumElements = bytes / sizeof(uint);
        srv.Anonymous.Buffer.Flags = D3D12_BUFFER_SRV_FLAGS.D3D12_BUFFER_SRV_FLAG_RAW;

        var uav = new D3D12_UNORDERED_ACCESS_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS,
            ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_BUFFER
        };
        uav.Anonymous.Buffer.NumElements = bytes / sizeof(uint);
        uav.Anonymous.Buffer.Flags = D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_RAW;

        Require(ComputeBufferViewLayout.TryRead(buffer, start, srv, out var read) &&
                ComputeBufferViewLayout.TryRead(buffer, start, uav, out var write) &&
                read.Shape == PipelineResourceShape.RawBuffer && read.Range.Bytes == bytes && !read.Writable &&
                write.Writable && write.Range == read.Range,
            "Both views describe one large arena within the guest allocation.");
        Require(ComputeBufferViewLayout.TryRead(buffer, start + bytes, uav, out var adjacent) &&
                !read.Range.Overlaps(adjacent.Range), "Adjacent byte intervals do not overlap.");

        uav.Format = DXGI_FORMAT.DXGI_FORMAT_UNKNOWN;
        uav.Anonymous.Buffer.Flags = D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_NONE;
        uav.Anonymous.Buffer.NumElements = 1;
        uav.Anonymous.Buffer.StructureByteStride = 32;
        uav.Anonymous.Buffer.FirstElement = 4;

        Require(ComputeBufferViewLayout.TryRead(buffer, start, uav, out var structured) &&
                structured.Shape == PipelineResourceShape.StructuredBuffer &&
                structured.Range == new GuestBufferRange(start + 128, 32) && structured.Range.Overlaps(read.Range),
            "Structured stride controls extent even when its backing overlaps a raw view.");

        uav.Anonymous.Buffer.FirstElement = ulong.MaxValue;
        Require(!ComputeBufferViewLayout.TryRead(buffer, start, uav, out _) &&
                !ComputeBufferViewLayout.TryRead(buffer, (ulong)nint.MaxValue - 3, srv, out _),
            "Overflowing descriptor and allocation extents are rejected.");
    }

    private static void VerifyStructuredReadPrefixes()
    {
        const ulong address = 0x10000000;
        var resource = new ResourceDescription
        {
            Dimension = (uint)D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_BUFFER,
            Layout = (uint)D3D12_TEXTURE_LAYOUT.D3D12_TEXTURE_LAYOUT_ROW_MAJOR,
            Width = 64, Height = 1, DepthOrArraySize = 1, MipLevels = 1, SampleCount = 1
        };
        var view = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_UNKNOWN,
            ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_BUFFER,
            Shader4ComponentMapping = 5768
        };
        view.Anonymous.Buffer.FirstElement = 2;
        view.Anonymous.Buffer.NumElements = 6;
        view.Anonymous.Buffer.StructureByteStride = 8;

        Require(StructuredShaderReadView.TryGetPrefix(resource, address, view, 8, 3, out var prefix) &&
                prefix == new GuestBufferRange(address + 16, 24), "Structured read prefix uses view-relative offsets.");
        Require(!StructuredShaderReadView.TryGetPrefix(resource, address, view, 8, 7, out _) &&
                !StructuredShaderReadView.TryGetPrefix(resource, address, view, 8, 0, out _) &&
                !StructuredShaderReadView.TryGetPrefix(resource, address, view, 4, 3, out _),
            "Structured read rejects invalid count and stride.");
        view.Anonymous.Buffer.FirstElement = 3;
        Require(!StructuredShaderReadView.TryGetPrefix(resource, address, view, 8, 1, out _),
            "The complete declared view must fit, not just the requested prefix.");
        view.Anonymous.Buffer.FirstElement = ulong.MaxValue;
        Require(!StructuredShaderReadView.TryGetPrefix(resource, address, view, 8, 1, out _),
            "Structured read rejects overflow.");
        view.Anonymous.Buffer.FirstElement = 0;
        view.Anonymous.Buffer.Flags = D3D12_BUFFER_SRV_FLAGS.D3D12_BUFFER_SRV_FLAG_RAW;
        Require(!StructuredShaderReadView.TryGetPrefix(resource, address, view, 8, 1, out _),
            "Structured read rejects raw flags.");
        view.Anonymous.Buffer.Flags = D3D12_BUFFER_SRV_FLAGS.D3D12_BUFFER_SRV_FLAG_NONE;
        Require(!StructuredShaderReadView.TryGetPrefix(resource, (ulong)nint.MaxValue - 3, view, 8, 1, out _),
            "Structured read rejects overflowing allocations.");
        Console.WriteLine("DGTE structured shader read prefix contracts passed.");
    }

    private static byte[] Container(ReadOnlySpan<byte> tag, uint[] payload)
    {
        const int partOffset = 36;
        const int partHeaderBytes = 8;
        var bytes = new byte[partOffset + partHeaderBytes + payload.Length * sizeof(uint)];
        "DXBC"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(24), (uint)bytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(28), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(32), partOffset);
        tag.CopyTo(bytes.AsSpan(partOffset));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(partOffset + sizeof(uint)), (uint)payload.Length * sizeof(uint));
        MemoryMarshal.AsBytes(payload.AsSpan()).CopyTo(bytes.AsSpan(partOffset + partHeaderBytes));

        return bytes;
    }

    private static byte[] Words(uint[] words)
    {
        return MemoryMarshal.AsBytes(words.AsSpan()).ToArray();
    }

    private static void Reject(Action operation)
    {
        try
        {
            operation();
        }
        catch (InvalidDataException)
        {
            return;
        }

        throw new InvalidOperationException("Invalid compute metadata produced a binding plan.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
