// /*
//  * @file PlanarNativeMetadata.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Raster\PlanarColor\PlanarNativeMetadata.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using IraRationis.Shaders.Native;

namespace IraRationis.Shaders.Raster.PlanarColor;

internal static class PlanarNativeMetadata
{
    private const int VertexMetadataBytes = 0x18c;

    private const int PixelMetadataBytes = 0x14c + 8 * 404;

    private const int ExportPatchOffset = 0x14c;

    private const int ExportPatchBytes = 404;

    private const int ExportInstructionOffset = 0x160;

    private const int HalfExportVariant = 4;

    internal static void Validate(
        NativeProgram vertex,
        NativeProgram pixel)
    {
        ValidateVertex(metadata: vertex.StageMetadata);

        ValidatePixel(
            metadata: pixel.StageMetadata,
            code: pixel.Code);
    }

    private static void ValidateVertex(
        ReadOnlySpan<byte> metadata)
    {
        RequireExtent(
            data: metadata,
            bytes: VertexMetadataBytes,
            field: "vertex");

        RequireWord(
            data: metadata,
            offset: 0xc4,
            expected: 3,
            field: "vertex input count");

        RequireBytes(
            data: metadata,
            offset: 0x24,
            expected:
            [
                6, 0, 7, 4, 2,
                6, 1, 3, 8, 1,
                6, 2, 15, 12, 3
            ],
            field: "vertex semantic-to-VGPR mapping");

        RequireWord(
            data: metadata,
            offset: 0x188,
            expected: 2,
            field: "vertex output count");

        RequireBytes(
            data: metadata,
            offset: 0xc8,
            expected:
            [
                6, 1, 0, 0, 0, 0,
                6, 2, 1, 0, 0, 0
            ],
            field: "vertex parameter export mapping");
    }

    private static void ValidatePixel(
        ReadOnlySpan<byte> metadata,
        ReadOnlySpan<byte> code)
    {
        RequireExtent(
            data: metadata,
            bytes: PixelMetadataBytes,
            field: "pixel");

        RequireWord(
            data: metadata,
            offset: 0x124,
            expected: 2,
            field: "pixel input count");

        RequireBytes(
            data: metadata,
            offset: 0x24,
            expected:
            [
                6, 1, 15, 0, 0, 0, 1, 2,
                6, 2, 15, 1, 0, 0, 2, 2
            ],
            field: "pixel attribute mapping");

        RequireWord(
            data: metadata,
            offset: 0x134,
            expected: 2,
            field: "pixel perspective-center barycentrics");

        RequireWord(
            data: metadata,
            offset: 0x138,
            expected: 0x10,
            field: "pixel depth and coverage control");

        ValidateHalfExport(
            metadata: metadata,
            code: code);
    }

    private static void ValidateHalfExport(
        ReadOnlySpan<byte> metadata,
        ReadOnlySpan<byte> code)
    {
        RequireWord(
            data: metadata,
            offset: 0x148,
            expected: 6,
            field: "pixel export patch length");

        RequireWord(
            data: metadata,
            offset: ExportPatchOffset,
            expected: ExportInstructionOffset / 4,
            field: "pixel export patch offset");

        for (var renderTarget = 1; renderTarget < 8; renderTarget++)
        {
            RequireWord(
                data: metadata,
                offset: ExportPatchOffset + renderTarget * ExportPatchBytes,
                expected: uint.MaxValue,
                field: "additional pixel render target");
        }

        ReadOnlySpan<uint> halfExport =
        [
            0xbf800000, 0xbf800000,
            0x5e000702, 0x5e020b04,
            0xf8001c0f, 0x00000100
        ];

        RequireExtent(
            data: code,
            bytes: ExportInstructionOffset + halfExport.Length * 4,
            field: "pixel export code");

        var variantOffset = ExportPatchOffset + 4 + HalfExportVariant * 40;

        for (var instructionIndex = 0; instructionIndex < halfExport.Length; instructionIndex++)
        {
            var instructionOffset = instructionIndex * 4;

            RequireWord(
                data: metadata,
                offset: variantOffset + instructionOffset,
                expected: halfExport[index: instructionIndex],
                field: "pixel FP16 export patch");

            RequireWord(
                data: code,
                offset: ExportInstructionOffset + instructionOffset,
                expected: halfExport[index: instructionIndex],
                field: "pixel FP16 export instructions");
        }
    }

    private static void RequireExtent(
        ReadOnlySpan<byte> data,
        int bytes,
        string field)
    {
        if (data.Length < bytes)
        {
            throw new InvalidDataException(message: $"Planar-color {field} metadata is truncated or unavailable.");
        }
    }

    private static void RequireWord(
        ReadOnlySpan<byte> data,
        int offset,
        uint expected,
        string field)
    {
        if (BinaryPrimitives.ReadUInt32LittleEndian(source: data[offset..]) != expected)
        {
            throw new NotSupportedException(message: $"Unsupported planar-color {field}.");
        }
    }

    private static void RequireBytes(
        ReadOnlySpan<byte> data,
        int offset,
        ReadOnlySpan<byte> expected,
        string field)
    {
        if (!data
                .Slice(
                    start: offset,
                    length: expected.Length)
                .SequenceEqual(other: expected))
        {
            throw new NotSupportedException(message: $"Unsupported planar-color {field}.");
        }
    }

    internal static void VerifyAuthoredContracts()
    {
        var vertex = new byte[VertexMetadataBytes];
        var pixel = new byte[PixelMetadataBytes];
        var code = new byte[ExportInstructionOffset + 24];

        Convert
            .FromHexString(s: "0600070402060103080106020F0C03")
            .CopyTo(
                array: vertex,
                index: 0x24);

        Convert
            .FromHexString(s: "060100000000060201000000")
            .CopyTo(
                array: vertex,
                index: 0xc8);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: vertex.AsSpan(start: 0xc4),
            value: 3);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: vertex.AsSpan(start: 0x188),
            value: 2);

        Convert
            .FromHexString(s: "06010F000000010206020F0100000202")
            .CopyTo(
                array: pixel,
                index: 0x24);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: pixel.AsSpan(start: 0x124),
            value: 2);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: pixel.AsSpan(start: 0x134),
            value: 2);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: pixel.AsSpan(start: 0x138),
            value: 0x10);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: pixel.AsSpan(start: 0x148),
            value: 6);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: pixel.AsSpan(start: ExportPatchOffset),
            value: ExportInstructionOffset / 4);

        for (var renderTarget = 1; renderTarget < 8; renderTarget++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: pixel.AsSpan(start: ExportPatchOffset + renderTarget * ExportPatchBytes),
                value: uint.MaxValue);
        }

        var export = Convert.FromHexString(s: "000080BF000080BF0207005E040B025E0F1C00F800010000");

        export.CopyTo(
            array: pixel,
            index: ExportPatchOffset + 4 + HalfExportVariant * 40);

        export.CopyTo(
            array: code,
            index: ExportInstructionOffset);

        ValidateVertex(metadata: vertex);

        ValidatePixel(
            metadata: pixel,
            code: code);

        vertex[0x27] = 8;

        try
        {
            ValidateVertex(metadata: vertex);

            throw new InvalidOperationException(message: "Planar semantic remapping was accepted.");
        }
        catch (NotSupportedException)
        {
        }

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: pixel.AsSpan(start: 0x134),
            value: 0x20);

        try
        {
            ValidatePixel(
                metadata: pixel,
                code: code);

            throw new InvalidOperationException(message: "Planar non-perspective barycentrics were accepted.");
        }
        catch (NotSupportedException)
        {
        }

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: pixel.AsSpan(start: 0x134),
            value: 2);

        code[ExportInstructionOffset + 20] = 2;

        try
        {
            ValidatePixel(
                metadata: pixel,
                code: code);

            throw new InvalidOperationException(message: "Planar export source mutation was accepted.");
        }
        catch (NotSupportedException)
        {
        }

        try
        {
            ValidatePixel(
                metadata: pixel.AsSpan(
                    start: 0,
                    length: PixelMetadataBytes - 1),
                code: code);

            throw new InvalidOperationException(message: "Truncated planar metadata was accepted.");
        }
        catch (InvalidDataException)
        {
        }
    }
}
