// /*
//  * @file BcPackExactTables.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Storage\BcPack\BcPackExactTables.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using System.Security.Cryptography;

namespace IraRationis.HLE.Storage.BcPack;

internal sealed class BcPackExactTables
{
    internal const string EnvironmentName = "IRX_BCPACK_EXACT_TABLES";

    internal const int ByteCount = 77982;

    private const string ExpectedGitBlob = "1E548501764588B06E2ED47AA7FED263CD797F3B";

    private const int DictionaryStart = 4032;

    private const int ModelCount = 16;

    private const int MaximumSymbolBits = 8;

    private const int FrequencyBuckets = MaximumSymbolBits + 1;

    private const int ProbabilityBits = 16;

    private const int ProbabilityTotal = 1 << ProbabilityBits;

    private const int SlotMask = ProbabilityTotal - 1;

    private const int SlotSuffixBits = 8;

    private const int SlotSuffixMask = (1 << SlotSuffixBits) - 1;

    private const int SlotPrefixCount = ProbabilityTotal >> SlotSuffixBits;

    private const int SymbolMask = (1 << MaximumSymbolBits) - 1;

    private const int FirstSkewedTestModel = 1;

    private const int SecondSkewedTestModel = 2;

    private static readonly Lazy<BcPackExactTables?> Local = new(valueFactory: Load);

    private readonly ushort[] _bc7History;

    private readonly byte[] _data;

    private readonly int[][] _models;

    private readonly ushort[][] _symbolRanges;

    private BcPackExactTables(
        byte[] data)
    {
        if (data.Length != ByteCount)
        {
            throw new InvalidDataException(message: "Unexpected BCPack table length.");
        }

        _data = data;
        _models = new int[MaximumSymbolBits * ModelCount][];
        _symbolRanges = new ushort[_models.Length][];

        for (var model = 0; model < _models.Length; model++)
        {
            var width = model / ModelCount + 1;
            var count = 1 << width;
            var cumulative = new int[count + 1];
            var position = 0;
            var symbol = 0;

            for (var bucket = 0; bucket <= width; bucket++)
            {
                var frequency = BinaryPrimitives.ReadUInt16LittleEndian(
                    source: data.AsSpan(start: (model * FrequencyBuckets + bucket) * sizeof(ushort)));

                if (frequency == 0)
                {
                    throw new InvalidDataException(message: "Invalid BCPack probability bucket.");
                }

                var members = 1
                    << Math.Max(
                        val1: 0,
                        val2: bucket - 1);

                for (var n = 0; n < members; n++)
                {
                    cumulative[symbol++] = position;
                    position += frequency;
                }
            }

            if (symbol != count || position != ProbabilityTotal)
            {
                throw new InvalidDataException(message: "BCPack probability total is not 65536.");
            }

            cumulative[0] = 1; // Slot zero is the record terminator, not a symbol.
            cumulative[count] = position;
            _models[model] = cumulative;
            _symbolRanges[model] = BuildSymbolRanges(cumulative: cumulative);
        }

        _bc7History = new ushort[255 * 59];
        var bc7Start = DictionaryStart + 255 * (22 + 40 + 18 + 36 + 58);

        for (var entry = 0; entry < 255; entry++)
        {
            var source = data.AsSpan(
                start: bc7Start + entry * 116,
                length: 116);

            var target = _bc7History.AsSpan(
                start: entry * 59,
                length: 59);

            for (var word = 0; word < 25; word++)
            {
                target[index: word] = BinaryPrimitives.ReadUInt16LittleEndian(source: source[(word * 2)..]);
            }

            target[index: 25] = source[index: 50];
            target[index: 26] = source[index: 51];

            for (var pixel = 0; pixel < 31; pixel++)
            {
                target[index: 27 + pixel] = BinaryPrimitives.ReadUInt16LittleEndian(source: source[(54 + pixel * 2)..]);
            }
        }
    }

    internal static bool Configured
    {
        get
        {
            return !string.IsNullOrWhiteSpace(value: Environment.GetEnvironmentVariable(variable: EnvironmentName));
        }
    }

    internal static BcPackExactTables? Instance
    {
        get
        {
            return Local.Value;
        }
    }

    internal byte Decode(
        ref uint state,
        int model,
        int width)
    {
        var modelIndex = (width - 1) * ModelCount + model;
        var cumulative = _models[modelIndex];
        var slot = (int)(state & SlotMask);
        var range = _symbolRanges[modelIndex][slot >> SlotSuffixBits];
        var lower = range & SymbolMask;
        var upper = range >> MaximumSymbolBits;

        while (lower < upper)
        {
            var middle = (lower + upper + 1) / 2;

            if (cumulative[middle] <= slot)
            {
                lower = middle;
            }
            else
            {
                upper = middle - 1;
            }
        }

        var start = cumulative[lower];
        var frequency = cumulative[lower + 1] - start;

        state = (uint)frequency * (state >> ProbabilityBits) + (uint)(slot - start);

        return (byte)lower;
    }

    private static ushort[] BuildSymbolRanges(
        ReadOnlySpan<int> cumulative)
    {
        var ranges = new ushort[SlotPrefixCount];
        var lower = 0;
        var upper = 0;

        // One pass over slot prefixes and symbol boundaries. A prefix containing one symbol needs no search.
        for (var prefix = 0; prefix < ranges.Length; prefix++)
        {
            var firstSlot = prefix << SlotSuffixBits;
            var lastSlot = firstSlot | SlotSuffixMask;

            while (cumulative[index: lower + 1] <= firstSlot)
            {
                lower++;
            }

            while (cumulative[index: upper + 1] <= lastSlot)
            {
                upper++;
            }

            ranges[prefix] = (ushort)((upper << MaximumSymbolBits) | lower);
        }

        return ranges;
    }

    internal byte Rank(
        int format,
        bool alpha,
        byte symbol)
    {
        return _data[format switch
            {
                1 => 2304,
                3 when alpha => 2560,
                3 => 2624,
                4 => 2880,
                5 => 2944,
                var _ => throw new ArgumentOutOfRangeException(paramName: nameof(format))
            }
            + symbol];
    }

    internal ReadOnlySpan<byte> PlainDictionary(
        int format,
        int entry)
    {
        (var start, var length) = format switch
        {
            1 => (DictionaryStart, 22),
            3 => (DictionaryStart + 255 * 22, 40),
            4 => (DictionaryStart + 255 * (22 + 40), 18),
            5 => (DictionaryStart + 255 * (22 + 40 + 18), 36),
            var _ => throw new ArgumentOutOfRangeException(paramName: nameof(format))
        };

        return _data.AsSpan(
            start: start + entry * length,
            length: length);
    }

    internal ushort Control(
        int index)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(source: _data.AsSpan(start: 3008 + index * 2));
    }

    internal void ReadBc6Dictionary(
        int entry,
        Span<ushort> destination)
    {
        const int start = DictionaryStart + 255 * (22 + 40 + 18 + 36);

        var source = _data.AsSpan(
            start: start + entry * 58,
            length: 58);

        for (var word = 0; word < 12; word++)
        {
            destination[index: word] = BinaryPrimitives.ReadUInt16LittleEndian(source: source[(1 + word * 2)..]);
        }

        destination[index: 12] = source[index: 25];

        for (var word = 0; word < 16; word++)
        {
            destination[index: 13 + word] = BinaryPrimitives.ReadUInt16LittleEndian(source: source[(26 + word * 2)..]);
        }
    }

    internal ReadOnlySpan<ushort> Bc7Dictionary(
        int entry)
    {
        return _bc7History.AsSpan(
            start: entry * 59,
            length: 59);
    }

    private static BcPackExactTables? Load()
    {
        var path = Environment.GetEnvironmentVariable(variable: EnvironmentName);

        if (string.IsNullOrWhiteSpace(value: path))
        {
            return null;
        }

        try
        {
            using var file = File.OpenRead(path: path);

            if (file.Length != ByteCount)
            {
                throw new InvalidDataException(message: "Unexpected table file length.");
            }

            var bytes = new byte[ByteCount];
            file.ReadExactly(buffer: bytes);

            // Git blob hash, not an ordinary file SHA-1: validate against the pinned tree entry.
            #pragma warning disable CA5350, CA5351 // Git object identity, not a cryptographic security boundary.
            using var hash = IncrementalHash.CreateHash(hashAlgorithm: HashAlgorithmName.SHA1);
            #pragma warning restore CA5350, CA5351
            hash.AppendData(data: "blob 77982\0"u8);
            hash.AppendData(data: bytes);

            if (Convert.ToHexString(inArray: hash.GetHashAndReset()) != ExpectedGitBlob)
            {
                throw new InvalidDataException(message: "Table data does not match the pinned reference blob.");
            }

            var tables = new BcPackExactTables(data: bytes);
            Console.WriteLine(value: "[dstorage] Exact BCPack format tables verified; BC1/3/4/5/6/7 enabled.");

            return tables;
        }
        catch (Exception e) when (e is IOException
                                      or UnauthorizedAccessException
                                      or ArgumentException
                                      or InvalidDataException
                                      or CryptographicException)
        {
            Console.Error.WriteLine(value: $"[dstorage] Exact BCPack table admission failed: {e.Message}");

            return null;
        }
    }

    // Deterministic synthetic table construction for reconstruction tests. Never used by title execution.
    internal static BcPackExactTables CreateTestTables()
    {
        var data = new byte[ByteCount];

        for (var model = 0; model < MaximumSymbolBits * ModelCount; model++)
        {
            var width = model / ModelCount + 1;
            var uniform = ProbabilityTotal >> width;
            var secondModelAdjustment = SlotSuffixMask / 2;

            for (var bucket = 0; bucket <= width; bucket++)
            {
                var frequency = (model % ModelCount, bucket) switch
                {
                    (FirstSkewedTestModel, 0) => ProbabilityTotal - ((1 << width) - 1),
                    (FirstSkewedTestModel, var _) => 1,
                    (SecondSkewedTestModel, 0) => uniform - secondModelAdjustment,
                    (SecondSkewedTestModel, 1) => uniform + secondModelAdjustment,
                    var _ => uniform
                };

                BinaryPrimitives.WriteUInt16LittleEndian(
                    destination: data.AsSpan(start: (model * FrequencyBuckets + bucket) * sizeof(ushort)),
                    value: (ushort)frequency);
            }
        }

        // rank 0 -> zero residual; rank 1 -> adjacent pixel pair (1,0) or first quadrant pixel.
        data[2305] = 1;
        data[2881] = 1;
        data[2945] = 1;
        data[2561] = 1;
        data[2625] = 1;

        // BC7 control index 0: mode 6, one subset, no rotation.
        BinaryPrimitives.WriteUInt16LittleEndian(
            destination: data.AsSpan(start: 3008),
            value: 0x46);

        data[DictionaryStart] = 3; // BC1 dictionary entry zero: first endpoint red = 3.
        data[DictionaryStart + 6] = 1; // first color index is one along the endpoint line.

        return new BcPackExactTables(data: data);
    }

    internal void VerifyEntropyLookup()
    {
        const uint initialHighState = 256;

        for (var width = 1; width <= MaximumSymbolBits; width++)
        {
            for (var model = 0; model <= SecondSkewedTestModel; model++)
            {
                var cumulative = _models[(width - 1) * ModelCount + model];
                var expectedSymbol = 0;

                // Sweep valid slots independently of the prefix table to verify the symbol and the next rANS state.
                for (var slot = 1; slot < ProbabilityTotal; slot++)
                {
                    if (slot == cumulative[expectedSymbol + 1])
                    {
                        expectedSymbol++;
                    }

                    var state = (initialHighState << ProbabilityBits) | (uint)slot;

                    var symbol = Decode(
                        state: ref state,
                        model: model,
                        width: width);

                    var start = cumulative[expectedSymbol];
                    var frequency = cumulative[expectedSymbol + 1] - start;
                    var expectedState = (uint)frequency * initialHighState + (uint)(slot - start);

                    if (symbol != expectedSymbol || state != expectedState)
                    {
                        throw new InvalidOperationException(
                            message: $"Exact entropy mismatch for width {width}, model {model}, slot {slot}.");
                    }
                }
            }
        }
    }
}
