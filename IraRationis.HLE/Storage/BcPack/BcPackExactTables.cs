// SPDX-License-Identifier: GPL-3.0-or-later
// Table schema reference: ReTerryDavis/ReVIctory@925ac0a, bcpack.rs.
// No external binary tables are distributed with IRX; pin and verify local data.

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
    private static readonly Lazy<BcPackExactTables?> Local = new(Load);
    private readonly ushort[] _bc7History;
    private readonly byte[] _data;
    private readonly int[][] _models;
    private readonly ushort[][] _symbolRanges;

    private BcPackExactTables(byte[] data)
    {
        if (data.Length != ByteCount)
        {
            throw new InvalidDataException("Unexpected BCPack table length.");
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
                    data.AsSpan((model * FrequencyBuckets + bucket) * sizeof(ushort)));

                if (frequency == 0)
                {
                    throw new InvalidDataException("Invalid BCPack probability bucket.");
                }

                var members = 1 << Math.Max(0, bucket - 1);

                for (var n = 0; n < members; n++)
                {
                    cumulative[symbol++] = position;
                    position += frequency;
                }
            }

            if (symbol != count || position != ProbabilityTotal)
            {
                throw new InvalidDataException("BCPack probability total is not 65536.");
            }

            cumulative[0] = 1; // Slot zero is the record terminator, not a symbol.
            cumulative[count] = position;
            _models[model] = cumulative;
            _symbolRanges[model] = BuildSymbolRanges(cumulative);
        }

        _bc7History = new ushort[255 * 59];
        var bc7Start = DictionaryStart + 255 * (22 + 40 + 18 + 36 + 58);

        for (var entry = 0; entry < 255; entry++)
        {
            var source = data.AsSpan(bc7Start + entry * 116, 116);
            var target = _bc7History.AsSpan(entry * 59, 59);

            for (var word = 0; word < 25; word++)
            {
                target[word] = BinaryPrimitives.ReadUInt16LittleEndian(source[(word * 2)..]);
            }

            target[25] = source[50];
            target[26] = source[51];

            for (var pixel = 0; pixel < 31; pixel++)
            {
                target[27 + pixel] = BinaryPrimitives.ReadUInt16LittleEndian(source[(54 + pixel * 2)..]);
            }
        }
    }

    internal static bool Configured
    {
        get
        {
            return !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EnvironmentName));
        }
    }

    internal static BcPackExactTables? Instance
    {
        get
        {
            return Local.Value;
        }
    }

    internal byte Decode(ref uint state, int model, int width)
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

    private static ushort[] BuildSymbolRanges(ReadOnlySpan<int> cumulative)
    {
        var ranges = new ushort[SlotPrefixCount];
        var lower = 0;
        var upper = 0;

        // One pass over slot prefixes and symbol boundaries. A prefix containing one symbol needs no search.
        for (var prefix = 0; prefix < ranges.Length; prefix++)
        {
            var firstSlot = prefix << SlotSuffixBits;
            var lastSlot = firstSlot | SlotSuffixMask;

            while (cumulative[lower + 1] <= firstSlot)
            {
                lower++;
            }

            while (cumulative[upper + 1] <= lastSlot)
            {
                upper++;
            }

            ranges[prefix] = (ushort)((upper << MaximumSymbolBits) | lower);
        }

        return ranges;
    }

    internal byte Rank(int format, bool alpha, byte symbol)
    {
        return _data[format switch
        {
            1 => 2304,
            3 when alpha => 2560,
            3 => 2624,
            4 => 2880,
            5 => 2944,
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        } + symbol];
    }

    internal ReadOnlySpan<byte> PlainDictionary(int format, int entry)
    {
        var (start, length) = format switch
        {
            1 => (DictionaryStart, 22),
            3 => (DictionaryStart + 255 * 22, 40),
            4 => (DictionaryStart + 255 * (22 + 40), 18),
            5 => (DictionaryStart + 255 * (22 + 40 + 18), 36),
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };

        return _data.AsSpan(start + entry * length, length);
    }

    internal ushort Control(int index)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(3008 + index * 2));
    }

    internal void ReadBc6Dictionary(int entry, Span<ushort> destination)
    {
        const int start = DictionaryStart + 255 * (22 + 40 + 18 + 36);
        var source = _data.AsSpan(start + entry * 58, 58);

        for (var word = 0; word < 12; word++)
        {
            destination[word] = BinaryPrimitives.ReadUInt16LittleEndian(source[(1 + word * 2)..]);
        }

        destination[12] = source[25];

        for (var word = 0; word < 16; word++)
        {
            destination[13 + word] = BinaryPrimitives.ReadUInt16LittleEndian(source[(26 + word * 2)..]);
        }
    }

    internal ReadOnlySpan<ushort> Bc7Dictionary(int entry)
    {
        return _bc7History.AsSpan(entry * 59, 59);
    }

    private static BcPackExactTables? Load()
    {
        var path = Environment.GetEnvironmentVariable(EnvironmentName);

        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            using var file = File.OpenRead(path);

            if (file.Length != ByteCount)
            {
                throw new InvalidDataException("Unexpected table file length.");
            }

            var bytes = new byte[ByteCount];
            file.ReadExactly(bytes);
            // Git blob hash, not an ordinary file SHA-1: validate against the pinned tree entry.
#pragma warning disable CA5350, CA5351 // Git object identity, not a cryptographic security boundary.
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
#pragma warning restore CA5350, CA5351
            hash.AppendData("blob 77982\0"u8);
            hash.AppendData(bytes);

            if (Convert.ToHexString(hash.GetHashAndReset()) != ExpectedGitBlob)
            {
                throw new InvalidDataException("Table data does not match the pinned reference blob.");
            }

            var tables = new BcPackExactTables(bytes);
            Console.WriteLine("[dstorage] Exact BCPack format tables verified; BC1/3/4/5/6/7 enabled.");

            return tables;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or
                                      InvalidDataException or CryptographicException)
        {
            Console.Error.WriteLine($"[dstorage] Exact BCPack table admission failed: {e.Message}");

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
                    (FirstSkewedTestModel, _) => 1,
                    (SecondSkewedTestModel, 0) => uniform - secondModelAdjustment,
                    (SecondSkewedTestModel, 1) => uniform + secondModelAdjustment,
                    _ => uniform
                };

                BinaryPrimitives.WriteUInt16LittleEndian(
                    data.AsSpan((model * FrequencyBuckets + bucket) * sizeof(ushort)), (ushort)frequency);
            }
        }

        // rank 0 -> zero residual; rank 1 -> adjacent pixel pair (1,0) or first quadrant pixel.
        data[2305] = 1;
        data[2881] = 1;
        data[2945] = 1;
        data[2561] = 1;
        data[2625] = 1;
        // BC7 control index 0: mode 6, one subset, no rotation.
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(3008), 0x46);
        data[DictionaryStart] = 3; // BC1 dictionary entry zero: first endpoint red = 3.
        data[DictionaryStart + 6] = 1; // first color index is one along the endpoint line.

        return new BcPackExactTables(data);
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
                    var symbol = Decode(ref state, model, width);
                    var start = cumulative[expectedSymbol];
                    var frequency = cumulative[expectedSymbol + 1] - start;
                    var expectedState = (uint)frequency * initialHighState + (uint)(slot - start);

                    if (symbol != expectedSymbol || state != expectedState)
                    {
                        throw new InvalidOperationException(
                            $"Exact entropy mismatch for width {width}, model {model}, slot {slot}.");
                    }
                }
            }
        }
    }
}
