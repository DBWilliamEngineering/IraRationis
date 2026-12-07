using System.Security.Cryptography;
using System.Text;

namespace IraRationis.Graphics.Shaders.Models;

public readonly record struct GuestStageReference(
    uint Stage,
    string Container);

public readonly record struct GuestFixedState(
    uint Kind,
    byte[] Bytes);

public readonly record struct GuestVertexElement(
    string Name,
    uint Index,
    uint Format,
    uint Slot,
    uint Offset,
    uint Class,
    uint Step);

/// <summary>A pointer-free observation of a guest PSO creation contract, not a native host PSO.</summary>
public sealed record GuestPipelineDefinition(
    bool Compute,
    bool Stream,
    bool Complete,
    uint Extensions,
    string Root,
    GuestStageReference[] Stages,
    GuestFixedState[] State,
    GuestVertexElement[] Input)
{
    public const int MaximumBytes = 1024 * 1024;

    public const int MaximumDefinitions = 131072;

    private static readonly UTF8Encoding Utf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    public byte[] Encode()
    {
        if (Stages.Length is < 1 or > 16 || State.Length > 64 || Input.Length > 64)
        {
            throw new InvalidDataException(message: "Guest pipeline component count exceeds capture bounds.");
        }

        using var stream = new MemoryStream();

        using var writer = new BinaryWriter(
            output: stream,
            encoding: Utf8,
            leaveOpen: true);

        writer.Write(buffer: "IRXGPS01"u8);
        writer.Write(value: Compute);
        writer.Write(value: Stream);
        writer.Write(value: Complete);
        writer.Write(value: Extensions);

        WriteDigest(
            writer: writer,
            value: Root);

        writer.Write(value: Stages.Length);
        var seen = new HashSet<uint>();

        foreach (var stage in Stages.OrderBy(keySelector: static stage => stage.Stage))
        {
            if (!seen.Add(item: stage.Stage))
            {
                throw new InvalidDataException(message: "Duplicate guest pipeline stage.");
            }

            writer.Write(value: stage.Stage);

            WriteDigest(
                writer: writer,
                value: stage.Container);
        }

        writer.Write(value: State.Length);
        seen.Clear();

        foreach (var state in State.OrderBy(keySelector: static state => state.Kind))
        {
            if (!seen.Add(item: state.Kind) || state.Bytes.Length > MaximumBytes - stream.Length - 8)
            {
                throw new InvalidDataException(message: "Duplicate or oversized fixed pipeline state.");
            }

            writer.Write(value: state.Kind);
            writer.Write(value: state.Bytes.Length);
            writer.Write(buffer: state.Bytes);
        }

        writer.Write(value: Input.Length);

        foreach (var element in Input)
        {
            var name = Utf8.GetBytes(s: element.Name);

            if (name.Length is < 1 or > 256
                || name
                    .AsSpan()
                    .Contains(value: (byte)0))
            {
                throw new InvalidDataException(message: "Invalid input semantic name.");
            }

            writer.Write(value: name.Length);
            writer.Write(buffer: name);
            writer.Write(value: element.Index);
            writer.Write(value: element.Format);
            writer.Write(value: element.Slot);
            writer.Write(value: element.Offset);
            writer.Write(value: element.Class);
            writer.Write(value: element.Step);
        }

        writer.Flush();

        if (stream.Length > MaximumBytes)
        {
            throw new InvalidDataException(message: "Guest pipeline definition exceeds byte budget.");
        }

        return stream.ToArray();
    }

    public static GuestPipelineDefinition Decode(
        byte[] data)
    {
        if (data.Length is < 60 or > MaximumBytes
            || !data
                .AsSpan()
                .StartsWith(value: "IRXGPS01"u8))
        {
            throw new InvalidDataException(message: "Invalid guest pipeline header.");
        }

        using var stream = new MemoryStream(
            buffer: data,
            writable: false);

        using var reader = new BinaryReader(
            input: stream,
            encoding: Utf8);

        stream.Position = 8;
        var compute = ReadFlag(reader: reader);
        var isStream = ReadFlag(reader: reader);
        var complete = ReadFlag(reader: reader);
        var extensions = reader.ReadUInt32();
        var root = ReadDigest(reader: reader);

        var stages = new GuestStageReference[ReadCount(
            reader: reader,
            minimum: 1,
            maximum: 16)];

        for (var i = 0; i < stages.Length; i++)
        {
            stages[i] = new GuestStageReference(
                Stage: reader.ReadUInt32(),
                Container: ReadDigest(reader: reader));
        }

        var states = new GuestFixedState[ReadCount(
            reader: reader,
            minimum: 0,
            maximum: 64)];

        for (var i = 0; i < states.Length; i++)
        {
            var kind = reader.ReadUInt32();

            var length = ReadCount(
                reader: reader,
                minimum: 0,
                maximum: MaximumBytes);

            if (length > stream.Length - stream.Position)
            {
                throw new InvalidDataException(message: "Truncated fixed pipeline state.");
            }

            states[i] = new GuestFixedState(
                Kind: kind,
                Bytes: ReadExact(
                    reader: reader,
                    length: length));
        }

        var input = new GuestVertexElement[ReadCount(
            reader: reader,
            minimum: 0,
            maximum: 64)];

        for (var i = 0; i < input.Length; i++)
        {
            var name = Utf8.GetString(
                bytes: ReadExact(
                    reader: reader,
                    length: ReadCount(
                        reader: reader,
                        minimum: 1,
                        maximum: 256)));

            input[i] = new GuestVertexElement(
                Name: name,
                Index: reader.ReadUInt32(),
                Format: reader.ReadUInt32(),
                Slot: reader.ReadUInt32(),
                Offset: reader.ReadUInt32(),
                Class: reader.ReadUInt32(),
                Step: reader.ReadUInt32());
        }

        var definition = new GuestPipelineDefinition(
            Compute: compute,
            Stream: isStream,
            Complete: complete,
            Extensions: extensions,
            Root: root,
            Stages: stages,
            State: states,
            Input: input);

        if (stream.Position != stream.Length
            || !data
                .AsSpan()
                .SequenceEqual(other: definition.Encode()))
        {
            throw new InvalidDataException(message: "Noncanonical guest pipeline definition.");
        }

        return definition;
    }

    private static bool ReadFlag(
        BinaryReader reader)
    {
        return reader.ReadByte() switch
        {
            0 => false,
            1 => true,
            var _ => throw new InvalidDataException(message: "Invalid guest pipeline flag.")
        };
    }

    private static int ReadCount(
        BinaryReader reader,
        int minimum,
        int maximum)
    {
        var count = reader.ReadInt32();

        if (count < minimum || count > maximum)
        {
            throw new InvalidDataException(message: "Guest pipeline count out of range.");
        }

        return count;
    }

    private static byte[] ReadExact(
        BinaryReader reader,
        int length)
    {
        var bytes = reader.ReadBytes(count: length);

        if (bytes.Length != length)
        {
            throw new EndOfStreamException(message: "Truncated guest pipeline definition.");
        }

        return bytes;
    }

    private static void WriteDigest(
        BinaryWriter writer,
        string value)
    {
        if (value.Length != 64)
        {
            throw new InvalidDataException(message: "Expected a SHA-256 identity.");
        }

        writer.Write(buffer: Convert.FromHexString(s: value));
    }

    private static string ReadDigest(
        BinaryReader reader)
    {
        return Convert.ToHexString(
            inArray: ReadExact(
                reader: reader,
                length: 32));
    }

    internal static void VerifyContracts()
    {
        var root = new string(
            c: 'A',
            count: 64);

        var vertex = new GuestStageReference(
            Stage: 1,
            Container: new string(
                c: 'B',
                count: 64));

        var pixel = new GuestStageReference(
            Stage: 2,
            Container: new string(
                c: 'C',
                count: 64));

        var definition = new GuestPipelineDefinition(
            Compute: false,
            Stream: true,
            Complete: true,
            Extensions: 0,
            Root: root,
            Stages: [pixel, vertex],
            State:
            [
                new GuestFixedState(
                    Kind: 8,
                    Bytes: [8, 0, 0, 0])
            ],
            Input:
            [
                new GuestVertexElement(
                    Name: "POSITION",
                    Index: 0,
                    Format: 2,
                    Slot: 0,
                    Offset: 0,
                    Class: 0,
                    Step: 0)
            ]);

        var bytes = definition.Encode();
        var decoded = Decode(data: bytes);

        if (!bytes
                .AsSpan()
                .SequenceEqual(other: decoded.Encode())
            || decoded.Stages[0] != vertex
            || !bytes
                .AsSpan()
                .SequenceEqual(other: (definition with { Stages = [vertex, pixel] }).Encode())
            || Identity(bytes: bytes) == Identity(bytes: (definition with { Complete = false }).Encode())
            || Identity(bytes: bytes)
            == Identity(
                bytes: (definition with
                {
                    Input =
                    [
                        new GuestVertexElement(
                            Name: "POSITION",
                            Index: 0,
                            Format: 2,
                            Slot: 0,
                            Offset: 4,
                            Class: 0,
                            Step: 0)
                    ]
                }).Encode()))
        {
            throw new InvalidOperationException(message: "Guest pipeline definition identity contract failed.");
        }

        try
        {
            _ = Decode(data: bytes[..^1]);

            throw new InvalidOperationException(message: "Truncated guest pipeline definition accepted.");
        }
        catch (EndOfStreamException)
        {
        }

        try
        {
            _ = (definition with { Stages = [vertex, vertex] }).Encode();

            throw new InvalidOperationException(message: "Duplicate guest stage accepted.");
        }
        catch (InvalidDataException)
        {
        }
    }

    public static string Identity(
        ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexString(inArray: SHA256.HashData(source: bytes));
    }

    public static byte[] ReadVerified(
        string path)
    {
        var info = new FileInfo(fileName: path);

        if (info.Length > MaximumBytes || (info.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(message: "Oversized or redirected pipeline definition.");
        }

        var data = File.ReadAllBytes(path: path);

        if (!string.Equals(
                a: Path.GetFileNameWithoutExtension(path: path),
                b: Identity(bytes: data),
                comparisonType: StringComparison.Ordinal))
        {
            throw new InvalidDataException(message: "Guest pipeline definition digest mismatch.");
        }

        return data;
    }
}
