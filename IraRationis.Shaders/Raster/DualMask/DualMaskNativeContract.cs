// /*
//  * @file DualMaskNativeContract.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Raster\DualMask\DualMaskNativeContract.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Raster.NativeInstructions;

namespace IraRationis.Shaders.Raster.DualMask;

internal static class DualMaskNativeContract
{
    private const int ResourceRecordBytes = 20;

    private const int UsedSamplerSlot = 2;

    private const uint UsedSamplerRegister = 14;

    private const int ExportPatchOffset = 0x14c;

    private const int ExportPatchStride = 404;

    private const int ExportCodeOffset = 0x130;

    private const int HalfExportVariant = 4;

    internal static bool HasBindingShape(
        NativeProgram pixel)
    {
        var resources = pixel.UsedResources.AsSpan();

        return resources.Length == 4 * ResourceRecordBytes
            && BinaryPrimitives.ReadUInt32LittleEndian(source: resources) == 0x401
            && BinaryPrimitives.ReadUInt32LittleEndian(source: resources[ResourceRecordBytes..]) == 0x300
            && BinaryPrimitives.ReadUInt32LittleEndian(source: resources[(2 * ResourceRecordBytes)..]) == 0x300
            && BinaryPrimitives.ReadUInt32LittleEndian(source: resources[(3 * ResourceRecordBytes)..]) == 0x302;
    }

    internal static void Validate(
        NativeProgram vertex,
        NativeProgram pixel)
    {
        ValidateRootLayout(layout: vertex.RootLayout);
        ValidateRootLayout(layout: pixel.RootLayout);

        Require(
            condition: vertex.UsedResources.Length == 0,
            contract: "vertex resources");

        RequireWords(
            bytes: pixel.UsedResources,
            offset: 0,
            expected:
            [
                0x401, 0, 14, 0, 0x20004,
                0x300, 0, 257, 4, 0x808,
                0x300, 8, 0, 4, 0x808,
                0x302, 16, 27, 0, 0x804
            ],
            contract: "pixel resources");

        Require(
            condition: pixel.UsedResources.Length == 80,
            contract: "pixel resource count");

        ValidateVertexMetadata(metadata: vertex.StageMetadata);

        ValidatePixelMetadata(
            metadata: pixel.StageMetadata,
            code: pixel.Code);

        ValidatePixelCode(code: pixel.Code);
    }

    private static void ValidateRootLayout(
        ReadOnlySpan<byte> layout)
    {
        const int tableRecordCount = 3;
        var samplerCount = layout.Length / ResourceRecordBytes - tableRecordCount;

        Require(
            condition: layout.Length % ResourceRecordBytes == 0 && samplerCount is > UsedSamplerSlot and <= 64,
            contract: "root layout length");

        for (var samplerIndex = 0; samplerIndex < samplerCount; samplerIndex++)
        {
            var offset = samplerIndex * ResourceRecordBytes;
            var register = BinaryPrimitives.ReadUInt32LittleEndian(source: layout[(offset + 12)..]);

            Require(
                condition: samplerIndex != UsedSamplerSlot || register == UsedSamplerRegister,
                contract: "sampled sampler register");

            RequireWords(
                bytes: layout,
                offset: offset,
                expected: [4, 0, 0, register, (uint)samplerIndex << 8],
                contract: "static sampler root record");
        }

        RequireWords(
            bytes: layout,
            offset: samplerCount * ResourceRecordBytes,
            expected: [3, 0, 1, 257, 8, 3, 8, 1, 0, 8, 3, 16, 1, 27, 8],
            contract: "descriptor table root records");
    }

    private static void ValidateVertexMetadata(
        ReadOnlySpan<byte> metadata)
    {
        Require(
            condition: metadata.Length == 0x18c,
            contract: "vertex metadata length");

        RequireWords(
            bytes: metadata,
            offset: 0xc4,
            expected: [3],
            contract: "vertex input count");

        Require(
            condition: metadata
                .Slice(
                    start: 0x24,
                    length: 15)
                .SequenceEqual<byte>(
                    other: [6, 0, 7, 4, 2, 6, 1, 15, 8, 3, 6, 2, 3, 12, 1]),
            contract: "vertex input-to-VGPR mapping");

        RequireWords(
            bytes: metadata,
            offset: 0x188,
            expected: [2],
            contract: "vertex output count");

        Require(
            condition: metadata
                .Slice(
                    start: 0xc8,
                    length: 12)
                .SequenceEqual<byte>(
                    other: [6, 1, 0, 0, 0, 0, 6, 2, 1, 0, 0, 0]),
            contract: "vertex parameter export mapping");
    }

    private static void ValidatePixelMetadata(
        ReadOnlySpan<byte> metadata,
        ReadOnlySpan<byte> code)
    {
        Require(
            condition: metadata.Length == ExportPatchOffset + 8 * ExportPatchStride,
            contract: "pixel metadata length");

        RequireWords(
            bytes: metadata,
            offset: 0x124,
            expected: [1],
            contract: "pixel input count");

        Require(
            condition: metadata
                .Slice(
                    start: 0x24,
                    length: 8)
                .SequenceEqual<byte>(other: [6, 2, 3, 0, 0, 0, 2, 2]),
            contract: "pixel TEXCOORD attribute");

        RequireWords(
            bytes: metadata,
            offset: 0x134,
            expected: [2, 0x10],
            contract: "perspective-center input and depth/coverage control");

        RequireWords(
            bytes: metadata,
            offset: 0x148,
            expected: [6, ExportCodeOffset / 4],
            contract: "export patch length and offset");

        for (var renderTarget = 1; renderTarget < 8; renderTarget++)
        {
            RequireWords(
                bytes: metadata,
                offset: ExportPatchOffset + renderTarget * ExportPatchStride,
                expected: [uint.MaxValue],
                contract: "additional pixel render target");
        }

        const int variantOffset = ExportPatchOffset + 4 + HalfExportVariant * 40;
        const int exportCodeBytes = 6 * sizeof(uint);

        Require(
            condition: code.Length >= ExportCodeOffset + exportCodeBytes,
            contract: "export code length");

        Require(
            condition: metadata
                .Slice(
                    start: variantOffset,
                    length: exportCodeBytes)
                .SequenceEqual(
                    other: code.Slice(
                        start: ExportCodeOffset,
                        length: exportCodeBytes)),
            contract: "matching FP16 export patch");
    }

    private static void ValidatePixelCode(
        ReadOnlySpan<byte> code)
    {
        var reader = new RasterInstructionReader(code: code);
        const uint zero = 128;
        const uint one = 242;
        const uint scalarLiteral = 255;
        const uint firstMask = 40;
        const uint secondMask = 20;
        const uint sampler = 0;
        const uint coordinates = 2;

        reader.IdentityHeader();
        reader.Prefetch(distance: 3);

        reader.Move32(
            destination: 2,
            source: 9);

        reader.Move32(
            destination: 9,
            source: zero);

        reader.Move32(
            destination: 124,
            source: 2);

        reader.LoadDescriptor(
            destination: firstMask,
            pointerBase: 8,
            dwords: 8,
            byteOffset: 0);

        reader.LoadDescriptor(
            destination: secondMask,
            pointerBase: 8,
            dwords: 8,
            byteOffset: 0x20);

        reader.Interpolate(
            destination: 3,
            attribute: 0,
            component: 1,
            secondPhase: false);

        reader.Interpolate(
            destination: 2,
            attribute: 0,
            component: 0,
            secondPhase: false);

        reader.Move32(
            destination: 2,
            source: scalarLiteral,
            literal: 0x18f00000);

        reader.Move32(
            destination: 1,
            source: scalarLiteral,
            literal: 0x00c00000);

        reader.MoveSmallInteger(
            destination: 0,
            value: 0x0400);

        reader.Interpolate(
            destination: 3,
            attribute: 0,
            component: 1,
            secondPhase: true);

        reader.Interpolate(
            destination: 2,
            attribute: 0,
            component: 0,
            secondPhase: true);

        reader.Move32(
            destination: 3,
            source: zero);

        reader.Wait(counters: 0xc07f);

        reader.SampleLodZeroAlpha(
            destination: 1,
            resourceBase: firstMask,
            samplerBase: sampler,
            coordinateBase: coordinates);

        reader.SampleLodZeroAlpha(
            destination: 0,
            resourceBase: secondMask,
            samplerBase: sampler,
            coordinateBase: coordinates);

        reader.VectorNoOperation();

        reader.LoadDescriptor(
            destination: 0,
            pointerBase: 8,
            dwords: 4,
            byteOffset: 0x40);

        reader.Log2(
            destination: 2,
            source: zero);

        reader.Wait(counters: 0xc07f);

        reader.LoadBuffer(
            destination: 0,
            descriptorBase: 0,
            dwords: 4,
            byteOffset: 0x30);

        reader.Wait(counters: 0xc07f);

        const uint vector0 = 256;
        const uint vector1 = 257;
        const uint vector2 = 258;
        const uint vector3 = 259;
        const uint vector5 = 261;
        const uint vector6 = 262;
        const uint vector7 = 263;

        reader.Reciprocal(
            destination: 3,
            source: 2);

        reader.Reciprocal(
            destination: 4,
            source: 3);

        reader.MultiplyLegacy(
            destination: 3,
            left: vector2,
            rightVector: 3);

        reader.Exp2(
            destination: 3,
            source: vector3);

        reader.MultiplyLegacy(
            destination: 2,
            left: vector2,
            rightVector: 4);

        reader.Exp2(
            destination: 2,
            source: vector2);

        reader.Subtract(
            destination: 5,
            left: one,
            rightVector: 3);

        reader.Reciprocal(
            destination: 6,
            source: vector5);

        reader.Subtract(
            destination: 7,
            left: one,
            rightVector: 2);

        reader.Log2(
            destination: 5,
            source: vector5);

        reader.FusedMultiplyAdd(
            destination: 3,
            left: vector3,
            right: vector6,
            addend: 1);

        reader.Log2(
            destination: 6,
            source: vector7);

        reader.Maximum(
            destination: 3,
            left: zero,
            rightVector: 3);

        reader.MultiplyLegacy(
            destination: 5,
            left: 2,
            rightVector: 5);

        reader.Log2(
            destination: 3,
            source: vector3);

        reader.MultiplyLegacy(
            destination: 6,
            left: 3,
            rightVector: 6);

        reader.Exp2(
            destination: 5,
            source: vector5);

        reader.Exp2(
            destination: 6,
            source: vector6);

        reader.MultiplyLegacy(
            destination: 3,
            left: 2,
            rightVector: 3);

        reader.Exp2(
            destination: 3,
            source: vector3);

        reader.Reciprocal(
            destination: 6,
            source: vector6);

        reader.MultiplyLegacy(
            destination: 3,
            left: vector3,
            rightVector: 5);

        reader.Reciprocal(
            destination: 5,
            source: vector7);

        reader.MultiplyLegacy(
            destination: 3,
            left: vector3,
            rightVector: 6);

        reader.Maximum(
            destination: 3,
            left: zero,
            rightVector: 3);

        reader.FusedMultiplyAdd(
            destination: 2,
            left: vector2,
            right: vector5,
            addend: 0,
            negations: 5);

        reader.Log2(
            destination: 3,
            source: vector3);

        reader.MultiplyLegacy(
            destination: 3,
            left: vector3,
            rightVector: 4);

        reader.Exp2(
            destination: 3,
            source: vector3);

        reader.Add(
            destination: 2,
            left: vector2,
            rightVector: 3);

        reader.MoveVector32(
            destination: 3,
            source: one);

        reader.Wait(counters: 0x3f71);

        reader.FusedMultiplyAdd(
            destination: 2,
            left: vector1,
            right: vector2,
            addend: 0);

        reader.Wait(counters: 0x3f70);

        reader.AccumulateNegatedProduct(
            destination: 2,
            left: vector0,
            right: vector2);

        reader.ScalarNoOperation();
        reader.ScalarNoOperation();

        reader.PackHalfTowardZero(
            destination: 0,
            left: vector2,
            rightVector: 2);

        reader.PackHalfTowardZero(
            destination: 1,
            left: vector2,
            rightVector: 3);

        reader.Export(
            target: 0,
            first: 0,
            second: 1,
            third: 0,
            fourth: 0,
            done: true,
            compressed: true,
            validMask: true);

        reader.End();
        reader.Padding();
    }

    private static void RequireWords(
        ReadOnlySpan<byte> bytes,
        int offset,
        ReadOnlySpan<uint> expected,
        string contract)
    {
        Require(
            condition: offset >= 0
            && offset <= bytes.Length
            && expected.Length <= (bytes.Length - offset) / sizeof(uint),
            contract: contract);

        for (var index = 0; index < expected.Length; index++)
        {
            Require(
                condition: BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[(offset + index * sizeof(uint))..])
                == expected[index: index],
                contract: contract);
        }
    }

    private static void Require(
        bool condition,
        string contract)
    {
        if (!condition)
        {
            throw new NotSupportedException(message: $"Unsupported dual-mask rectangle {contract}.");
        }
    }
}
