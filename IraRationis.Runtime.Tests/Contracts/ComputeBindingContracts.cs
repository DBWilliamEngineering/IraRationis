// /*
//  * @file ComputeBindingContracts.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Contracts\ComputeBindingContracts.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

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

        Console.WriteLine(value: "Compute resource routing, written constants and buffer ranges passed.");
    }

    private static void VerifyBindingRoutes()
    {
        var validation = Words(
            words:
            [
                24, 0, 0, 0, 0, 0, 0, 4, 24,
                3, 1, 78, 78, 2, 0,
                2, 0, 501, 501, 13, 0,
                1, 1, 14, 14, 14, 0,
                4, 2, 19, 19, 16, 0
            ]);

        var container = new ShaderContainer(
            Digest: [],
            Major: 1,
            Minor: 0,
            Parts:
            [
                new ShaderPart(
                    FourCc: "PSV0",
                    Offset: 0,
                    Data: validation)
            ]);

        var rootBlob = Container(
            tag: "RTS0"u8,
            payload:
            [
                2, 2, 24, 1, 92, 0,
                0, 0, 48, 1, 0, 56,
                1, 68, 501, 0, 2,
                0, 1, 78, 1, 0, 5,
                0, 3, 3, 3, 0, 1, 8, 0, 0, 0x7F7FFFFF, 14, 1, 0
            ]);

        var nativeRoots = Words(words: [3, 16, 1, 78, 4, 0, 0, 2, 501, 0x0105, 4, 0, 0, 14, 0x0A00]);

        var resources = Words(
            words:
            [
                0x0300, 16, 78, 4, 0x0408, 0x0002, 0, 501, 0, 0x010504,
                0x0401, 0, 14, 0, 0x0A0004
            ]);

        var program = new NativeProgram(
            Stage: NativeShaderStage.Compute,
            Wave64: true,
            VectorRegisters: 4,
            ScalarRegisters: 16,
            LocalBytes: 0,
            RootLayout: nativeRoots,
            UsedResources: resources,
            Threads: [64, 1, 1],
            Code: []);

        var declarations = PipelineResourceTable.Read(container: container);

        Require(
            condition: declarations[index: 3].Shape == PipelineResourceShape.AccelerationStructure,
            message: "Acceleration structures retain their declared shape under the PSV raw SRV class.");

        var routes = ComputeBindingPlan.Read(
            container: container,
            program: program,
            root: rootBlob);

        Require(
            condition: routes.Length == 3
            && routes[index: 0].HasCapturedHostBinding
            && routes[index: 0].Declaration.Space == 1
            && routes[index: 0].HostDescriptorIndex == 5
            && routes[index: 0]
                .Guest.TryGetTableByteOffset(offset: out var offset)
            && offset == 64,
            message: "Guest table bytes and host indices use their own coordinates.");

        Require(
            condition: routes[index: 1] is { Form: ComputeBindingForm.Constants, HostParameter: 1, ConstantWords: 2 },
            message: "Inline constants resolve their exact word count.");

        Require(
            condition: routes[index: 2] is
                { Form: ComputeBindingForm.StaticSampler, HostParameter: null, HasCapturedHostBinding: true },
            message: "Static samplers resolve without a descriptor heap index.");

        const int rootHeaderBytes = 44;
        const int rangeCountOffset = rootHeaderBytes + 68 + sizeof(uint);
        const int rangeRegisterOffset = rootHeaderBytes + 68 + 2 * sizeof(uint);
        const int staticSamplerRegisterOffset = rootHeaderBytes + 92 + 10 * sizeof(uint);
        const int validationUpperBoundOffset = (9 + 3) * sizeof(uint);

        var rangedValidation = (byte[])validation.Clone();

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: rangedValidation.AsSpan(start: validationUpperBoundOffset),
            value: 79);

        var rangedContainer = container with
        {
            Parts =
            [
                new ShaderPart(
                    FourCc: "PSV0",
                    Offset: 0,
                    Data: rangedValidation)
            ]
        };

        Require(
            condition: !ComputeBindingPlan
                .Read(
                    container: rangedContainer,
                    program: program,
                    root: rootBlob)[index: 0].HasCapturedHostBinding,
            message: "One desktop descriptor cannot cover a wider shader declaration.");

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: rootBlob.AsSpan(start: rangeCountOffset),
            value: 2);

        Require(
            condition: ComputeBindingPlan
                .Read(
                    container: rangedContainer,
                    program: program,
                    root: rootBlob)[index: 0].HasCapturedHostBinding,
            message: "A full register range can be routed through one desktop range.");

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: rootBlob.AsSpan(start: rangeRegisterOffset),
            value: 79);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: rootBlob.AsSpan(start: staticSamplerRegisterOffset),
            value: 15);

        var partial = ComputeBindingPlan.Read(
            container: container,
            program: program,
            root: rootBlob);

        Require(
            condition: partial[index: 0] is { HasCapturedHostBinding: false, HostDescriptorIndex: null }
            && partial[index: 1].HasCapturedHostBinding
            && !partial[index: 2].HasCapturedHostBinding,
            message: "Missing desktop entries preserve guest routes without claiming host bindings.");

        Reject(
            operation: () => PipelineResourceTable.Read(
                container: container with
                {
                    Parts =
                    [
                        new ShaderPart(
                            FourCc: "PSV0",
                            Offset: 0,
                            Data: validation[..^1])
                    ]
                }));

        Reject(
            operation: () => ComputeBindingPlan.Read(
                container: container,
                program: program with { RootLayout = nativeRoots[..^20] },
                root: rootBlob));
    }

    private static void VerifyConstantWrites()
    {
        const uint rootSlot = 1;
        var root = new RecordedRootState();

        root.SetConstants(
            slot: rootSlot,
            offset: 1,
            values: [42]);

        Require(
            condition: !root.TryGetConstants(
                slot: rootSlot,
                offset: 0,
                count: 2,
                words: out var _),
            message: "A partial write leaves the first word unavailable.");

        root.SetConstants(
            slot: rootSlot,
            offset: 0,
            values: [0]);

        root.SetConstants(
            slot: rootSlot,
            offset: 63,
            values: [11]);

        Require(
            condition: root.TryGetConstants(
                slot: rootSlot,
                offset: 0,
                count: 2,
                words: out var words)
            && words.SequenceEqual(other: [0U, 42U])
            && root.TryGetConstants(
                slot: rootSlot,
                offset: 63,
                count: 1,
                words: out var last)
            && last[index: 0] == 11
            && !root.TryGetConstants(
                slot: rootSlot,
                offset: 63,
                count: 2,
                words: out var _)
            && !root.TryGetConstants(
                slot: rootSlot,
                offset: 0,
                count: 64,
                words: out var _),
            message: "Explicit zero, high bit, holes and out-of-range requests remain distinct.");

        root.SetConstants(
            slot: rootSlot,
            offset: 0,
            values: new uint[64]);

        Require(
            condition: root.TryGetConstants(
                slot: rootSlot,
                offset: 0,
                count: 64,
                words: out var _),
            message: "A full 64-word write covers the entire span.");

        root.ClearArguments();

        Require(
            condition: !root.TryGetFirstConstant(
                slot: rootSlot,
                value: out var _),
            message: "A root change discards prior constant words.");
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

        Require(
            condition: ComputeBufferViewLayout.TryRead(
                resource: buffer,
                address: start,
                view: srv,
                result: out var read)
            && ComputeBufferViewLayout.TryRead(
                resource: buffer,
                address: start,
                view: uav,
                result: out var write)
            && read.Shape == PipelineResourceShape.RawBuffer
            && read.Range.Bytes == bytes
            && !read.Writable
            && write.Writable
            && write.Range == read.Range,
            message: "Both views describe one large arena within the guest allocation.");

        Require(
            condition: ComputeBufferViewLayout.TryRead(
                resource: buffer,
                address: start + bytes,
                view: uav,
                result: out var adjacent)
            && !read.Range.Overlaps(other: adjacent.Range),
            message: "Adjacent byte intervals do not overlap.");

        uav.Format = DXGI_FORMAT.DXGI_FORMAT_UNKNOWN;
        uav.Anonymous.Buffer.Flags = D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_NONE;
        uav.Anonymous.Buffer.NumElements = 1;
        uav.Anonymous.Buffer.StructureByteStride = 32;
        uav.Anonymous.Buffer.FirstElement = 4;

        Require(
            condition: ComputeBufferViewLayout.TryRead(
                resource: buffer,
                address: start,
                view: uav,
                result: out var structured)
            && structured.Shape == PipelineResourceShape.StructuredBuffer
            && structured.Range
            == new GuestBufferRange(
                Start: start + 128,
                Bytes: 32)
            && structured.Range.Overlaps(other: read.Range),
            message: "Structured stride controls extent even when its backing overlaps a raw view.");

        uav.Anonymous.Buffer.FirstElement = ulong.MaxValue;

        Require(
            condition: !ComputeBufferViewLayout.TryRead(
                resource: buffer,
                address: start,
                view: uav,
                result: out var _)
            && !ComputeBufferViewLayout.TryRead(
                resource: buffer,
                address: (ulong)nint.MaxValue - 3,
                view: srv,
                result: out var _),
            message: "Overflowing descriptor and allocation extents are rejected.");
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

        Require(
            condition: StructuredShaderReadView.TryGetPrefix(
                resource: resource,
                address: address,
                view: view,
                stride: 8,
                count: 3,
                prefix: out var prefix)
            && prefix
            == new GuestBufferRange(
                Start: address + 16,
                Bytes: 24),
            message: "Structured read prefix uses view-relative offsets.");

        Require(
            condition: !StructuredShaderReadView.TryGetPrefix(
                resource: resource,
                address: address,
                view: view,
                stride: 8,
                count: 7,
                prefix: out var _)
            && !StructuredShaderReadView.TryGetPrefix(
                resource: resource,
                address: address,
                view: view,
                stride: 8,
                count: 0,
                prefix: out var _)
            && !StructuredShaderReadView.TryGetPrefix(
                resource: resource,
                address: address,
                view: view,
                stride: 4,
                count: 3,
                prefix: out var _),
            message: "Structured read rejects invalid count and stride.");

        view.Anonymous.Buffer.FirstElement = 3;

        Require(
            condition: !StructuredShaderReadView.TryGetPrefix(
                resource: resource,
                address: address,
                view: view,
                stride: 8,
                count: 1,
                prefix: out var _),
            message: "The complete declared view must fit, not just the requested prefix.");

        view.Anonymous.Buffer.FirstElement = ulong.MaxValue;

        Require(
            condition: !StructuredShaderReadView.TryGetPrefix(
                resource: resource,
                address: address,
                view: view,
                stride: 8,
                count: 1,
                prefix: out var _),
            message: "Structured read rejects overflow.");

        view.Anonymous.Buffer.FirstElement = 0;
        view.Anonymous.Buffer.Flags = D3D12_BUFFER_SRV_FLAGS.D3D12_BUFFER_SRV_FLAG_RAW;

        Require(
            condition: !StructuredShaderReadView.TryGetPrefix(
                resource: resource,
                address: address,
                view: view,
                stride: 8,
                count: 1,
                prefix: out var _),
            message: "Structured read rejects raw flags.");

        view.Anonymous.Buffer.Flags = D3D12_BUFFER_SRV_FLAGS.D3D12_BUFFER_SRV_FLAG_NONE;

        Require(
            condition: !StructuredShaderReadView.TryGetPrefix(
                resource: resource,
                address: (ulong)nint.MaxValue - 3,
                view: view,
                stride: 8,
                count: 1,
                prefix: out var _),
            message: "Structured read rejects overflowing allocations.");

        Console.WriteLine(value: "DGTE structured shader read prefix contracts passed.");
    }

    private static byte[] Container(
        ReadOnlySpan<byte> tag,
        uint[] payload)
    {
        const int partOffset = 36;
        const int partHeaderBytes = 8;
        var bytes = new byte[partOffset + partHeaderBytes + payload.Length * sizeof(uint)];
        "DXBC"u8.CopyTo(destination: bytes);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: bytes.AsSpan(start: 24),
            value: (uint)bytes.Length);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: bytes.AsSpan(start: 28),
            value: 1);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: bytes.AsSpan(start: 32),
            value: partOffset);

        tag.CopyTo(destination: bytes.AsSpan(start: partOffset));

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: bytes.AsSpan(start: partOffset + sizeof(uint)),
            value: (uint)payload.Length * sizeof(uint));

        MemoryMarshal
            .AsBytes(span: payload.AsSpan())
            .CopyTo(destination: bytes.AsSpan(start: partOffset + partHeaderBytes));

        return bytes;
    }

    private static byte[] Words(
        uint[] words)
    {
        return MemoryMarshal
            .AsBytes(span: words.AsSpan())
            .ToArray();
    }

    private static void Reject(
        Action operation)
    {
        try
        {
            operation();
        }
        catch (InvalidDataException)
        {
            return;
        }

        throw new InvalidOperationException(message: "Invalid compute metadata produced a binding plan.");
    }

    private static void Require(
        bool condition,
        string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: message);
        }
    }
}
