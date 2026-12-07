// /*
//  * @file NativeProgramReader.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Native\NativeProgramReader.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using System.IO.Compression;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Diagnostics;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Shaders.Native;

public static class NativeProgramReader
{
    private const int MaximumBlobBytes = 16 * 1024 * 1024;

    private const int MaximumNativeBytes = 64 * 1024 * 1024;

    private const ulong Absent = 0xDEADBEEFDEADBEEF;

    private const string DxilPartName = "DXIL";

    private const string NativeExtractionOperation = "native-extraction";

    private const int XdatSignatureOffset = 24;

    private const int ContainerSignatureBytes = 4;

    private const int XdatCountOffset = 28;

    private const int XdatEntriesOffset = 36;

    private const int XdatEntryBytes = 12;

    private const uint XdatMaximumEntries = 64;

    private const uint XdatNativeBlobKind = 0x0D;

    private const int XdatBlobOffsetField = 4;

    private const int XdatBlobLengthField = 8;

    private const int XbchHeaderBytes = 24;

    private const int XbchVersionOffset = 4;

    private const uint XbchSupportedVersion = 3;

    private const int XbchPackedSizeOffset = 8;

    private const int XbchUnpackedSizeOffset = 16;

    private const int FssmHeaderBytes = 16;

    private const int FssmVersionOffset = 4;

    private const uint FssmSupportedVersion = 0x101;

    private const int FssmPayloadLengthOffset = 8;

    private const ulong FssmExpectedStageCount = 6;

    private const int FssmProgramRecordBytes = 0x54;

    private const int FssmCodeAddressOffset = 0;

    private const int FssmCodeLengthOffset = 8;

    private const int FssmWaveFlagsOffset = 0x14;

    private const uint FssmWave32Flag = 32;

    private const int FssmRootAddressOffset = 0x28;

    private const int FssmUsedResourceAddressOffset = 0x30;

    private const int FssmRootCountOffset = 0x38;

    private const int FssmUsedResourceCountOffset = 0x3C;

    private const int FssmLocalBytesOffset = 0x4C;

    private const int FssmRegisterFieldOffset = 0x50;

    private const uint FssmVgprCountMask = 0x3FF;

    private const uint FssmMaximumVgprs = 256;

    private const int FssmSgprCountShift = 20;

    private const uint FssmSgprCountMask = 0xFF;

    private const int Gfx10InstructionWordBytes = sizeof(uint);

    private const int FssmComputeMetadataBytes = 0x34;

    private const int FssmThreadsXOffset = 0x28;

    private const int FssmThreadsYOffset = 0x2C;

    private const int FssmThreadsZOffset = 0x30;

    private const int FssmVertexMetadataBytes = 0x18C;

    private const int FssmPixelMetadataBytes = 0x14C + 8 * 404;

    private const uint FssmMaximumResourceEntries = 65536;

    private const int FssmResourceEntryBytes = 20;

    // Stage slot offsets are format-defined, ordered by NativeShaderStage.
    private static readonly int[] SlotOffsets = [8, 16, 24, 32, 40, 48, 0x48, 0x60];

    public static IReadOnlyList<NativeProgram> Read(
        ShaderContainer container)
    {
        var part = container.Part(fourCc: DxilPartName);

        return part == null
            ? []
            : ReadPart(part: part.Data.Span);
    }

    public static IReadOnlyList<NativeProgram> ReadPart(
        ReadOnlySpan<byte> part)
    {
        using var operation = ShaderWork.Begin(
            operation: NativeExtractionOperation,
            identity: string.Empty,
            profile: string.Empty,
            workload: part.Length);

        var result = ReadPartCore(part: part);
        operation?.Complete();

        return result;
    }

    private static IReadOnlyList<NativeProgram> ReadPartCore(
        ReadOnlySpan<byte> part)
    {
        var programs = new List<NativeProgram>();

        if (part.Length < XdatCountOffset
            || !part
                .Slice(
                    start: XdatSignatureOffset,
                    length: ContainerSignatureBytes)
                .SequenceEqual(other: "XDAT"u8))
        {
            return programs;
        }

        var count = U32(
            data: part,
            offset: XdatCountOffset);

        if (count > XdatMaximumEntries)
        {
            throw new InvalidDataException(message: "Too many XDAT entries.");
        }

        _ = Slice(
            data: part,
            offset: XdatEntriesOffset,
            length: (ulong)XdatEntryBytes * count);

        ulong unpackedTotal = 0;

        for (var index = 0; index < count; index++)
        {
            var byteOffset = XdatEntriesOffset + XdatEntryBytes * index;

            if (U32(
                    data: part,
                    offset: byteOffset)
                != XdatNativeBlobKind)
            {
                continue;
            }

            var blob = Slice(
                data: part,
                offset: U32(
                    data: part,
                    offset: byteOffset + XdatBlobOffsetField),
                length: U32(
                    data: part,
                    offset: byteOffset + XdatBlobLengthField));

            if (blob.Length < XbchHeaderBytes
                || !blob[..ContainerSignatureBytes]
                    .SequenceEqual(other: "XBCH"u8)
                || U32(
                    data: blob,
                    offset: XbchVersionOffset)
                != XbchSupportedVersion)
            {
                throw new InvalidDataException(message: "Unsupported XBCH header.");
            }

            var unpacked = U64(
                data: blob,
                offset: XbchUnpackedSizeOffset);

            if (unpacked > MaximumBlobBytes || unpacked > MaximumNativeBytes - unpackedTotal)
            {
                throw new InvalidDataException(message: "Native shader decompression budget exceeded.");
            }

            unpackedTotal += unpacked;

            var packed = Slice(
                data: blob,
                offset: XbchHeaderBytes,
                length: U64(
                    data: blob,
                    offset: XbchPackedSizeOffset));

            using var input = new MemoryStream(
                buffer: packed.ToArray(),
                writable: false);

            using var zlib = new ZLibStream(
                stream: input,
                mode: CompressionMode.Decompress);

            var raw = new byte[(int)unpacked];

            zlib.ReadExactly(buffer: raw);

            if (zlib.ReadByte() != -1)
            {
                throw new InvalidDataException(message: "XBCH expands beyond its declared size.");
            }

            ReadFssm(
                raw: raw,
                programs: programs);
        }

        return programs;
    }

    private static void ReadFssm(
        ReadOnlySpan<byte> raw,
        List<NativeProgram> programs)
    {
        if (raw.Length < FssmHeaderBytes
            || !raw[..ContainerSignatureBytes]
                .SequenceEqual(other: "FSSM"u8)
            || U32(
                data: raw,
                offset: FssmVersionOffset)
            != FssmSupportedVersion
            || U64(
                data: raw,
                offset: FssmPayloadLengthOffset)
            != (ulong)raw.Length - FssmHeaderBytes)
        {
            throw new InvalidDataException(message: "Unsupported FSSM header.");
        }

        var payload = raw[FssmHeaderBytes..];

        if (U64(
                data: payload,
                offset: 0)
            != FssmExpectedStageCount)
        {
            throw new InvalidDataException(message: "Unexpected FSSM stage count.");
        }

        for (var index = 0; index < SlotOffsets.Length; index++)
        {
            var offset = U64(
                data: payload,
                offset: SlotOffsets[index]);

            if (offset == Absent)
            {
                continue;
            }

            var record = Slice(
                data: payload,
                offset: offset,
                length: FssmProgramRecordBytes);

            var code = Slice(
                data: payload,
                offset: U64(
                    data: record,
                    offset: FssmCodeAddressOffset),
                length: U64(
                    data: record,
                    offset: FssmCodeLengthOffset));

            if (code.IsEmpty || (code.Length & (Gfx10InstructionWordBytes - 1)) != 0 || code.Length > MaximumBlobBytes)
            {
                throw new InvalidDataException(message: "Invalid GFX10 code length.");
            }

            var registers = U32(
                data: record,
                offset: FssmRegisterFieldOffset);

            if ((registers & FssmVgprCountMask) > FssmMaximumVgprs)
            {
                throw new InvalidDataException(message: "Invalid VGPR count.");
            }

            var root = ReadTable(
                payload: payload,
                offset: U64(
                    data: record,
                    offset: FssmRootAddressOffset),
                count: U32(
                    data: record,
                    offset: FssmRootCountOffset));

            var used = ReadTable(
                payload: payload,
                offset: U64(
                    data: record,
                    offset: FssmUsedResourceAddressOffset),
                count: U32(
                    data: record,
                    offset: FssmUsedResourceCountOffset));

            var stage = (NativeShaderStage)index;

            var stageMetadata = ReadStageMetadata(
                payload: payload,
                recordOffset: offset,
                stage: stage);

            uint[]? threads = null;

            if (stage == NativeShaderStage.Compute)
            {
                var io = Slice(
                    data: payload,
                    offset: offset + FssmProgramRecordBytes,
                    length: FssmComputeMetadataBytes);

                threads =
                [
                    U32(
                        data: io,
                        offset: FssmThreadsXOffset),
                    U32(
                        data: io,
                        offset: FssmThreadsYOffset),
                    U32(
                        data: io,
                        offset: FssmThreadsZOffset)
                ];
            }

            if (programs.Sum(
                    selector: program =>
                        (long)program.Code.Length
                        + program.RootLayout.Length
                        + program.UsedResources.Length
                        + program.StageMetadata.Length)
                + code.Length
                + root.Length
                + used.Length
                + stageMetadata.Length
                > MaximumNativeBytes)
            {
                throw new InvalidDataException(message: "Native program retention budget exceeded.");
            }

            programs.Add(
                item: new NativeProgram(
                    Stage: stage,
                    Wave64: (U32(
                            data: record,
                            offset: FssmWaveFlagsOffset)
                        & FssmWave32Flag)
                    == 0,
                    VectorRegisters: registers & FssmVgprCountMask,
                    ScalarRegisters: (registers >> FssmSgprCountShift) & FssmSgprCountMask,
                    LocalBytes: U32(
                        data: record,
                        offset: FssmLocalBytesOffset),
                    RootLayout: root,
                    UsedResources: used,
                    Threads: threads,
                    Code: code.ToArray())
                {
                    StageMetadata = stageMetadata
                });
        }
    }

    private static byte[] ReadStageMetadata(
        ReadOnlySpan<byte> payload,
        ulong recordOffset,
        NativeShaderStage stage)
    {
        var length = stage switch
        {
            NativeShaderStage.Vertex => FssmVertexMetadataBytes,
            NativeShaderStage.Pixel => FssmPixelMetadataBytes,
            NativeShaderStage.Compute => FssmComputeMetadataBytes,
            var _ => 0
        };

        var metadataOffset = recordOffset + FssmProgramRecordBytes;

        if (length == 0
            || metadataOffset > (ulong)payload.Length
            || (ulong)length > (ulong)payload.Length - metadataOffset)
        {
            return [];
        }

        return payload
            .Slice(
                start: (int)metadataOffset,
                length: length)
            .ToArray();
    }

    private static byte[] ReadTable(
        ReadOnlySpan<byte> payload,
        ulong offset,
        uint count)
    {
        return count switch
        {
            0 => [],
            > FssmMaximumResourceEntries =>
                throw new InvalidDataException(message: "Excessive shader resource table count."),
            var _ => Slice(
                    data: payload,
                    offset: offset,
                    length: (ulong)FssmResourceEntryBytes * count)
                .ToArray()
        };
    }

    private static ReadOnlySpan<byte> Slice(
        ReadOnlySpan<byte> data,
        ulong offset,
        ulong length)
    {
        if (offset > (ulong)data.Length || length > (ulong)data.Length - offset)
        {
            throw new InvalidDataException(message: "Shader native record outside container.");
        }

        return data.Slice(
            start: (int)offset,
            length: (int)length);
    }

    private static uint U32(
        ReadOnlySpan<byte> data,
        int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(
            source: Slice(
                data: data,
                offset: (ulong)offset,
                length: 4));
    }

    private static ulong U64(
        ReadOnlySpan<byte> data,
        int offset)
    {
        return BinaryPrimitives.ReadUInt64LittleEndian(
            source: Slice(
                data: data,
                offset: (ulong)offset,
                length: 8));
    }
}
