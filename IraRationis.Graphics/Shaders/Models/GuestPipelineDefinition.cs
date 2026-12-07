using System.Security.Cryptography;
using System.Text;

namespace IraRationis.Graphics.Shaders.Models;

public readonly record struct GuestStageReference(uint Stage, string Container);
public readonly record struct GuestFixedState(uint Kind, byte[] Bytes);
public readonly record struct GuestVertexElement(string Name, uint Index, uint Format, uint Slot, uint Offset, uint Class, uint Step);

/// <summary>A pointer-free observation of a guest PSO creation contract, not a native host PSO.</summary>
public sealed record GuestPipelineDefinition(
    bool Compute, bool Stream, bool Complete, uint Extensions, string Root,
    GuestStageReference[] Stages, GuestFixedState[] State, GuestVertexElement[] Input)
{
    public const int MaximumBytes = 1024 * 1024;
    public const int MaximumDefinitions = 131072;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public byte[] Encode()
    {
        if (Stages.Length is < 1 or > 16 || State.Length > 64 || Input.Length > 64)
        {
            throw new InvalidDataException("Guest pipeline component count exceeds capture bounds.");
        }
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Utf8, leaveOpen: true);
        writer.Write("IRXGPS01"u8);
        writer.Write(Compute);
        writer.Write(Stream);
        writer.Write(Complete);
        writer.Write(Extensions);
        WriteDigest(writer, Root);
        writer.Write(Stages.Length);
        var seen = new HashSet<uint>();
        foreach (var stage in Stages.OrderBy(static stage => stage.Stage))
        {
            if (!seen.Add(stage.Stage))
            {
                throw new InvalidDataException("Duplicate guest pipeline stage.");
            }
            writer.Write(stage.Stage);
            WriteDigest(writer, stage.Container);
        }
        writer.Write(State.Length);
        seen.Clear();
        foreach (var state in State.OrderBy(static state => state.Kind))
        {
            if (!seen.Add(state.Kind) || state.Bytes.Length > MaximumBytes - stream.Length - 8)
            {
                throw new InvalidDataException("Duplicate or oversized fixed pipeline state.");
            }
            writer.Write(state.Kind);
            writer.Write(state.Bytes.Length);
            writer.Write(state.Bytes);
        }
        writer.Write(Input.Length);
        foreach (var element in Input)
        {
            var name = Utf8.GetBytes(element.Name);
            if (name.Length is < 1 or > 256 || name.AsSpan().Contains((byte)0))
            {
                throw new InvalidDataException("Invalid input semantic name.");
            }
            writer.Write(name.Length);
            writer.Write(name);
            writer.Write(element.Index);
            writer.Write(element.Format);
            writer.Write(element.Slot);
            writer.Write(element.Offset);
            writer.Write(element.Class);
            writer.Write(element.Step);
        }
        writer.Flush();
        if (stream.Length > MaximumBytes)
        {
            throw new InvalidDataException("Guest pipeline definition exceeds byte budget.");
        }
        return stream.ToArray();
    }

    public static GuestPipelineDefinition Decode(byte[] data)
    {
        if (data.Length is < 60 or > MaximumBytes || !data.AsSpan().StartsWith("IRXGPS01"u8))
        {
            throw new InvalidDataException("Invalid guest pipeline header.");
        }
        using var stream = new MemoryStream(data, writable: false);
        using var reader = new BinaryReader(stream, Utf8);
        stream.Position = 8;
        var compute = ReadFlag(reader);
        var isStream = ReadFlag(reader);
        var complete = ReadFlag(reader);
        var extensions = reader.ReadUInt32();
        var root = ReadDigest(reader);
        var stages = new GuestStageReference[ReadCount(reader, 1, 16)];
        for (var i = 0; i < stages.Length; i++)
        {
            stages[i] = new(reader.ReadUInt32(), ReadDigest(reader));
        }
        var states = new GuestFixedState[ReadCount(reader, 0, 64)];
        for (var i = 0; i < states.Length; i++)
        {
            var kind = reader.ReadUInt32();
            var length = ReadCount(reader, 0, MaximumBytes);
            if (length > stream.Length - stream.Position)
            {
                throw new InvalidDataException("Truncated fixed pipeline state.");
            }
            states[i] = new(kind, ReadExact(reader, length));
        }
        var input = new GuestVertexElement[ReadCount(reader, 0, 64)];
        for (var i = 0; i < input.Length; i++)
        {
            var name = Utf8.GetString(ReadExact(reader, ReadCount(reader, 1, 256)));
            input[i] = new(name, reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadUInt32(),
                reader.ReadUInt32(), reader.ReadUInt32(), reader.ReadUInt32());
        }
        var definition = new GuestPipelineDefinition(compute, isStream, complete, extensions, root, stages, states, input);
        if (stream.Position != stream.Length || !data.AsSpan().SequenceEqual(definition.Encode()))
        {
            throw new InvalidDataException("Noncanonical guest pipeline definition.");
        }
        return definition;
    }

    private static bool ReadFlag(BinaryReader reader)
    {
        return reader.ReadByte() switch
        {
            0 => false,
            1 => true,
            _ => throw new InvalidDataException("Invalid guest pipeline flag.")
        };
    }

    private static int ReadCount(BinaryReader reader, int minimum, int maximum)
    {
        var count = reader.ReadInt32();
        if (count < minimum || count > maximum)
        {
            throw new InvalidDataException("Guest pipeline count out of range.");
        }
        return count;
    }

    private static byte[] ReadExact(BinaryReader reader, int length)
    {
        var bytes = reader.ReadBytes(length);
        if (bytes.Length != length)
        {
            throw new EndOfStreamException("Truncated guest pipeline definition.");
        }
        return bytes;
    }

    private static void WriteDigest(BinaryWriter writer, string value)
    {
        if (value.Length != 64)
        {
            throw new InvalidDataException("Expected a SHA-256 identity.");
        }
        writer.Write(Convert.FromHexString(value));
    }

    private static string ReadDigest(BinaryReader reader)
    {
        return Convert.ToHexString(ReadExact(reader, 32));
    }

    internal static void VerifyContracts()
    {
        var root = new string('A', 64);
        var vertex = new GuestStageReference(1, new string('B', 64));
        var pixel = new GuestStageReference(2, new string('C', 64));
        var definition = new GuestPipelineDefinition(false, true, true, 0, root,
            [pixel, vertex], [new(8, [8, 0, 0, 0])], [new("POSITION", 0, 2, 0, 0, 0, 0)]);
        var bytes = definition.Encode();
        var decoded = Decode(bytes);
        if (!bytes.AsSpan().SequenceEqual(decoded.Encode()) || decoded.Stages[0] != vertex
            || !bytes.AsSpan().SequenceEqual((definition with { Stages = [vertex, pixel] }).Encode())
            || Identity(bytes) == Identity((definition with { Complete = false }).Encode())
            || Identity(bytes) == Identity((definition with { Input = [new("POSITION", 0, 2, 0, 4, 0, 0)] }).Encode()))
        {
            throw new InvalidOperationException("Guest pipeline definition identity contract failed.");
        }
        try
        {
            _ = Decode(bytes[..^1]);
            throw new InvalidOperationException("Truncated guest pipeline definition accepted.");
        }
        catch (EndOfStreamException)
        {
        }
        try
        {
            _ = (definition with { Stages = [vertex, vertex] }).Encode();
            throw new InvalidOperationException("Duplicate guest stage accepted.");
        }
        catch (InvalidDataException)
        {
        }
    }

    public static string Identity(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public static byte[] ReadVerified(string path)
    {
        var info = new FileInfo(path);
        if (info.Length > MaximumBytes || (info.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException("Oversized or redirected pipeline definition.");
        }
        var data = File.ReadAllBytes(path);
        if (!string.Equals(Path.GetFileNameWithoutExtension(path), Identity(data), StringComparison.Ordinal))
        {
            throw new InvalidDataException("Guest pipeline definition digest mismatch.");
        }
        return data;
    }
}
