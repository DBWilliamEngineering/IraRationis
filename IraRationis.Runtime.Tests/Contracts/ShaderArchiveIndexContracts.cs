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

        if (!ShaderProgramIdentity.TryRead(code, out var identity) ||
            ShaderProgramIdentity.TryRead(code.AsSpan(0, ShaderProgramIdentity.ByteCount - 1), out _))
        {
            throw new InvalidOperationException("Shader program identity length check failed.");
        }

        var requested = new HashSet<ShaderProgramIdentity> { identity };
        var container = WrapShaderContainer(NativeShaderProbe.MakeFixture(code));
        var record = PackArchiveRecord(container);
        VerifySeekedPayload(record, container);
        var empty = ShaderArchiveIndex.Build(ReadOnlyMemory<byte>.Empty, requested);

        if (empty.Resolve(identity, NativeShaderStage.Compute, out _) != ShaderArchiveResolution.Missing)
        {
            throw new InvalidOperationException("Nonarchive bytes resolved a shader identity.");
        }

        byte[] duplicateArchive = [.. record, .. record];
        var duplicate = ShaderArchiveIndex.Build(duplicateArchive, requested);

        if (duplicate.Resolve(identity, NativeShaderStage.Compute, out var matched) != ShaderArchiveResolution.Resolved
            ||
            matched is null || matched.ContainerSha256 != Convert.ToHexString(SHA256.HashData(container)) ||
            matched.ProgramSha256 != Convert.ToHexString(SHA256.HashData(code)) ||
            duplicate.Resolve(identity, NativeShaderStage.Pixel, out _) != ShaderArchiveResolution.StageMismatch)
        {
            throw new InvalidOperationException("Duplicate container or stage validation failed.");
        }

        code[^1] = 1;
        var conflicting = PackArchiveRecord(WrapShaderContainer(NativeShaderProbe.MakeFixture(code)));
        byte[] conflictingArchive = [.. record, .. conflicting, .. record];
        var collision = ShaderArchiveIndex.Build(conflictingArchive, requested);

        if (collision.Resolve(identity, NativeShaderStage.Compute, out var ambiguous)
            != ShaderArchiveResolution.Ambiguous ||
            ambiguous is not null)
        {
            throw new InvalidOperationException("Conflicting shader content was resolved through a shared prefix.");
        }

        Console.WriteLine("Shader archive bounded seek, identity, duplicate and collision contracts passed.");
    }

    private static void VerifySeekedPayload(byte[] record, byte[] container)
    {
        using var archive = new MemoryStream(record, false);
        var payload = Sgd5.ReadPayloadAt(archive, ArchiveMarkerOffset, container.Length);

        if (payload is null || !payload.AsSpan().SequenceEqual(container) ||
            Sgd5.ReadPayloadAt(archive, ArchiveMarkerOffset, container.Length - 1) is not null ||
            Sgd5.ReadPayloadAt(archive, ArchiveMarkerOffset + 1, container.Length) is not null)
        {
            throw new InvalidOperationException("Direct archive read accepted an invalid marker or payload budget.");
        }

        using var truncated = new MemoryStream(record, 0, record.Length - 1, false);

        if (Sgd5.ReadPayloadAt(truncated, ArchiveMarkerOffset, container.Length) is not null)
        {
            throw new InvalidOperationException("Direct archive read accepted a truncated payload.");
        }
    }

    private static byte[] WrapShaderContainer(byte[] part)
    {
        const int partOffset = 36;
        const int partHeaderBytes = 8;
        var container = new byte[partOffset + partHeaderBytes + part.Length];
        "DXBC"u8.CopyTo(container);
        BinaryPrimitives.WriteUInt32LittleEndian(container.AsSpan(24), (uint)container.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(container.AsSpan(28), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(container.AsSpan(32), partOffset);
        "DXIL"u8.CopyTo(container.AsSpan(partOffset));
        BinaryPrimitives.WriteUInt32LittleEndian(container.AsSpan(partOffset + sizeof(uint)), (uint)part.Length);
        part.CopyTo(container.AsSpan(partOffset + partHeaderBytes));

        return container;
    }

    private static byte[] PackArchiveRecord(byte[] container)
    {
        const int recordHeaderBytes = 12;
        using var stream = new MemoryStream();

        using (var compressor = new DeflateStream(stream, CompressionLevel.Fastest, true))
        {
            compressor.Write(container);
        }

        var compressed = stream.ToArray();
        var recordSize = recordHeaderBytes + compressed.Length;
        var archive = new byte[ArchiveMarkerOffset + recordSize];
        BinaryPrimitives.WriteUInt32LittleEndian(archive.AsSpan(ArchiveMarkerOffset - sizeof(uint)), (uint)recordSize);
        BinaryPrimitives.WriteUInt32LittleEndian(archive.AsSpan(ArchiveMarkerOffset), 0x000DDCE7);
        BinaryPrimitives.WriteUInt32LittleEndian(archive.AsSpan(ArchiveMarkerOffset + sizeof(uint)), (uint)recordSize);
        BinaryPrimitives.WriteUInt32LittleEndian(archive.AsSpan(ArchiveMarkerOffset + 2 * sizeof(uint)),
            (uint)container.Length);
        compressed.CopyTo(archive.AsSpan(ArchiveMarkerOffset + recordHeaderBytes));

        return archive;
    }
}
