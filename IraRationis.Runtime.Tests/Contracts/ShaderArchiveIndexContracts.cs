// /*
//  * @file ShaderArchiveIndexContracts.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Contracts\ShaderArchiveIndexContracts.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file ShaderArchiveIndexContracts.cs
 * @description Checks archive identity collisions, duplicate containers and stage mismatches.
 * @author Damon William
 * @date 2026-11-28
 */

using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using IraRationis.Game.Archives;
using IraRationis.Game.Archives.Models;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Runtime.Tests.Contracts;

internal static class ShaderArchiveIndexContracts
{
    private const int ArchiveMarkerOffset = 6;

    internal static void Run()
    {
        var code = new byte[ShaderProgramIdentity.ByteCount + sizeof(uint)];
        code[0] = 1;

        if (!ShaderProgramIdentity.TryRead(
                code: code,
                identity: out var identity)
            || ShaderProgramIdentity.TryRead(
                code: code.AsSpan(
                    start: 0,
                    length: ShaderProgramIdentity.ByteCount - 1),
                identity: out var _))
        {
            throw new InvalidOperationException(message: "Shader program identity length check failed.");
        }

        var requested = new HashSet<ShaderProgramIdentity> { identity };
        var container = WrapShaderContainer(part: NativeShaderProbe.MakeFixture(code: code));
        var record = PackArchiveRecord(container: container);

        VerifySeekedPayload(
            record: record,
            container: container);

        var empty = ShaderArchiveIndex.Build(
            archive: ReadOnlyMemory<byte>.Empty,
            requested: requested);

        if (empty.Resolve(
                identity: identity,
                stage: NativeShaderStage.Compute,
                match: out var _)
            != ShaderArchiveResolution.Missing)
        {
            throw new InvalidOperationException(message: "Nonarchive bytes resolved a shader identity.");
        }

        byte[] duplicateArchive = [.. record, .. record];

        var duplicate = ShaderArchiveIndex.Build(
            archive: duplicateArchive,
            requested: requested);

        if (duplicate.Resolve(
                identity: identity,
                stage: NativeShaderStage.Compute,
                match: out var matched)
            != ShaderArchiveResolution.Resolved
            || matched is null
            || matched.ContainerSha256 != Convert.ToHexString(inArray: SHA256.HashData(source: container))
            || matched.ProgramSha256 != Convert.ToHexString(inArray: SHA256.HashData(source: code))
            || duplicate.Resolve(
                identity: identity,
                stage: NativeShaderStage.Pixel,
                match: out var _)
            != ShaderArchiveResolution.StageMismatch)
        {
            throw new InvalidOperationException(message: "Duplicate container or stage validation failed.");
        }

        code[^1] = 1;

        var conflicting
            = PackArchiveRecord(container: WrapShaderContainer(part: NativeShaderProbe.MakeFixture(code: code)));

        byte[] conflictingArchive = [.. record, .. conflicting, .. record];

        var collision = ShaderArchiveIndex.Build(
            archive: conflictingArchive,
            requested: requested);

        if (collision.Resolve(
                identity: identity,
                stage: NativeShaderStage.Compute,
                match: out var ambiguous)
            != ShaderArchiveResolution.Ambiguous
            || ambiguous is not null)
        {
            throw new InvalidOperationException(
                message: "Conflicting shader content was resolved through a shared prefix.");
        }

        Console.WriteLine(value: "Shader archive bounded seek, identity, duplicate and collision contracts passed.");
    }

    private static void VerifySeekedPayload(
        byte[] record,
        byte[] container)
    {
        using var archive = new MemoryStream(
            buffer: record,
            writable: false);

        var payload = Sgd5.ReadPayloadAt(
            file: archive,
            markerOffset: ArchiveMarkerOffset,
            maximumPayloadBytes: container.Length);

        if (payload is null
            || !payload
                .AsSpan()
                .SequenceEqual(other: container)
            || Sgd5.ReadPayloadAt(
                file: archive,
                markerOffset: ArchiveMarkerOffset,
                maximumPayloadBytes: container.Length - 1) is not null
            || Sgd5.ReadPayloadAt(
                file: archive,
                markerOffset: ArchiveMarkerOffset + 1,
                maximumPayloadBytes: container.Length) is not null)
        {
            throw new InvalidOperationException(
                message: "Direct archive read accepted an invalid marker or payload budget.");
        }

        using var truncated = new MemoryStream(
            buffer: record,
            index: 0,
            count: record.Length - 1,
            writable: false);

        if (Sgd5.ReadPayloadAt(
                file: truncated,
                markerOffset: ArchiveMarkerOffset,
                maximumPayloadBytes: container.Length) is not null)
        {
            throw new InvalidOperationException(message: "Direct archive read accepted a truncated payload.");
        }
    }

    private static byte[] WrapShaderContainer(
        byte[] part)
    {
        const int partOffset = 36;
        const int partHeaderBytes = 8;
        var container = new byte[partOffset + partHeaderBytes + part.Length];
        "DXBC"u8.CopyTo(destination: container);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: container.AsSpan(start: 24),
            value: (uint)container.Length);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: container.AsSpan(start: 28),
            value: 1);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: container.AsSpan(start: 32),
            value: partOffset);

        "DXIL"u8.CopyTo(destination: container.AsSpan(start: partOffset));

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: container.AsSpan(start: partOffset + sizeof(uint)),
            value: (uint)part.Length);

        part.CopyTo(destination: container.AsSpan(start: partOffset + partHeaderBytes));

        return container;
    }

    private static byte[] PackArchiveRecord(
        byte[] container)
    {
        const int recordHeaderBytes = 12;
        using var stream = new MemoryStream();

        using (var compressor = new DeflateStream(
                   stream: stream,
                   compressionLevel: CompressionLevel.Fastest,
                   leaveOpen: true))
        {
            compressor.Write(buffer: container);
        }

        var compressed = stream.ToArray();
        var recordSize = recordHeaderBytes + compressed.Length;
        var archive = new byte[ArchiveMarkerOffset + recordSize];

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: archive.AsSpan(start: ArchiveMarkerOffset - sizeof(uint)),
            value: (uint)recordSize);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: archive.AsSpan(start: ArchiveMarkerOffset),
            value: 0x000DDCE7);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: archive.AsSpan(start: ArchiveMarkerOffset + sizeof(uint)),
            value: (uint)recordSize);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: archive.AsSpan(start: ArchiveMarkerOffset + 2 * sizeof(uint)),
            value: (uint)container.Length);

        compressed.CopyTo(destination: archive.AsSpan(start: ArchiveMarkerOffset + recordHeaderBytes));

        return archive;
    }
}
