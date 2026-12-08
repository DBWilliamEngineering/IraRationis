using System.Buffers.Binary;
using System.Text;

namespace IraRationis.Shaders.Containers;

public readonly record struct ShaderSignatureElement(
    string Name, uint Index, uint System, uint Component, uint Register, byte Mask,
    byte ReadWriteMask, uint Stream, uint MinimumPrecision);

/// <summary>Checked extended DXBC signature records. Signature semantics do not establish native register inputs.</summary>
public static class ShaderSignature
{
    private const int HeaderBytes = 8;
    private const int RecordBytes = 32;
    private const int MaximumElements = 128;
    private const int MaximumNameBytes = 127;

    public static ShaderSignatureElement[] Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderBytes)
        {
            throw new InvalidDataException("Truncated extended shader signature.");
        }
        var count = Word(data, 0);
        if (count > MaximumElements || Word(data, 4) != HeaderBytes)
        {
            throw new NotSupportedException("Unsupported extended shader signature layout.");
        }
        var end = HeaderBytes + RecordBytes * (int)count;
        if (end > data.Length)
        {
            throw new InvalidDataException("Truncated extended shader signature records.");
        }
        var result = new ShaderSignatureElement[(int)count];
        var semanticKeys = new HashSet<(uint Stream, string Name, uint Index)>();
        var registerMasks = new Dictionary<(uint Stream, uint Register), byte>();
        for (var index = 0; index < result.Length; index++)
        {
            var record = data.Slice(HeaderBytes + index * RecordBytes, RecordBytes);
            var nameOffset = Word(record, 4);
            if (nameOffset < end || nameOffset >= data.Length)
            {
                throw new InvalidDataException("Extended shader signature name outside string table.");
            }
            var nameBytes = data[(int)nameOffset..];
            var length = nameBytes[..Math.Min(nameBytes.Length, MaximumNameBytes + 1)].IndexOf((byte)0);
            if (length <= 0)
            {
                throw new InvalidDataException("Invalid extended shader signature name extent.");
            }
            foreach (var character in nameBytes[..length])
            {
                if (!((character >= (byte)'A' && character <= (byte)'Z')
                    || (character >= (byte)'a' && character <= (byte)'z')
                    || (character >= (byte)'0' && character <= (byte)'9') || character == (byte)'_'))
                {
                    throw new NotSupportedException("Unsupported extended shader signature name.");
                }
            }
            var name = Encoding.ASCII.GetString(nameBytes[..length]);
            var stream = Word(record, 0);
            var semanticIndex = Word(record, 8);
            var register = Word(record, 20);
            var mask = record[24];
            if (mask is 0 or > 15 || record[25] > 15 || stream > 3
                || !semanticKeys.Add((stream, name.ToUpperInvariant(), semanticIndex)))
            {
                throw new InvalidDataException("Invalid or duplicate extended shader semantic.");
            }
            var key = (stream, register);
            // System outputs such as depth use UINT_MAX, not a regular vector register.
            if (register != uint.MaxValue)
            {
                registerMasks.TryGetValue(key, out var previous);
                if ((previous & mask) != 0)
                {
                    throw new InvalidDataException("Overlapping extended shader signature registers.");
                }
                registerMasks[key] = (byte)(previous | mask);
            }
            result[index] = new ShaderSignatureElement(name, semanticIndex, Word(record, 12),
                Word(record, 16), register, mask, record[25], stream, Word(record, 28));
        }
        return result;
    }

    public static bool Matches(ReadOnlySpan<ShaderSignatureElement> actual,
        ReadOnlySpan<(string Name, uint Index, uint System, uint Component, uint Register, uint Mask)> expected)
    {
        if (actual.Length != expected.Length)
        {
            return false;
        }
        // The exact semantic/register mapping matters, not serialization order.
        foreach (var element in actual)
        {
            var matched = false;
            foreach (var candidate in expected)
            {
                if (element.Name == candidate.Name && element.Index == candidate.Index
                    && element.System == candidate.System && element.Component == candidate.Component
                    && element.Register == candidate.Register && element.Mask == candidate.Mask
                    && element.Stream == 0 && element.MinimumPrecision == 0)
                {
                    matched = true;
                    break;
                }
            }
            if (!matched)
            {
                return false;
            }
        }
        return true;
    }

    private static uint Word(ReadOnlySpan<byte> data, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    }
}
