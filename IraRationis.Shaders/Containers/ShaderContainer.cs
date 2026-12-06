// /*
//  * @file ShaderContainer.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Containers\ShaderContainer.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Text;
using IraRationis.Core.Binary;
using IraRationis.Shaders.Diagnostics;

namespace IraRationis.Shaders.Containers;

public sealed record ShaderContainer(
    byte[] Digest,
    ushort Major,
    ushort Minor,
    IReadOnlyList<ShaderPart> Parts)
{
    public ShaderPart? Part(
        string fourCc)
    {
        return Parts.FirstOrDefault(predicate: part => part.FourCc == fourCc);
    }

    public static ShaderContainer Parse(
        ReadOnlyMemory<byte> memory)
    {
        using var operation = ShaderWork.Begin(
            operation: "container-parse",
            identity: string.Empty,
            profile: string.Empty,
            workload: memory.Length);

        var result = ParseCore(memory: memory);
        operation?.Complete();

        return result;
    }

    private static ShaderContainer ParseCore(
        ReadOnlyMemory<byte> memory)
    {
        var data = memory.Span;

        if (data.Length < 32
            || !data[..4]
                .SequenceEqual(other: "DXBC"u8))
        {
            throw new InvalidDataException(message: "Not DXBC.");
        }

        var total = BinaryData.ReadUInt32(
            data: data,
            offset: 24);

        if (total < 32 || total > data.Length)
        {
            throw new InvalidDataException(message: "Invalid DXBC size.");
        }

        memory = memory[..(int)total];

        data = memory.Span;

        var count = BinaryData.ReadUInt32(
            data: data,
            offset: 28);

        if (count > 256 || 32L + 4L * count > total)
        {
            throw new InvalidDataException(message: "Invalid DXBC part table.");
        }

        var parts = new List<ShaderPart>(capacity: (int)count);

        for (var index = 0; index < count; index++)
        {
            var offset = BinaryData.ReadUInt32(
                data: data,
                offset: 32 + 4L * index);

            if (offset < 32L + 4L * count)
            {
                throw new InvalidDataException(message: "DXBC part overlaps its header or offset table.");
            }

            var tag = Encoding.Latin1.GetString(
                bytes: BinaryData.Slice(
                    data: data,
                    offset: offset,
                    size: 4));

            var size = BinaryData.ReadUInt32(
                data: data,
                offset: offset + 4L);

            BinaryData.Slice(
                data: data,
                offset: offset + 8L,
                size: size);

            var payload = memory.Slice(
                start: (int)(offset + 8L),
                length: (int)size);

            parts.Add(
                item: new ShaderPart(
                    FourCc: tag,
                    Offset: offset,
                    Data: payload));
        }

        return new ShaderContainer(
            Digest: data
                .Slice(
                    start: 4,
                    length: 16)
                .ToArray(),
            Major: BinaryData.ReadUInt16(
                data: data,
                offset: 20),
            Minor: BinaryData.ReadUInt16(
                data: data,
                offset: 22),
            Parts: parts.AsReadOnly());
    }
}
