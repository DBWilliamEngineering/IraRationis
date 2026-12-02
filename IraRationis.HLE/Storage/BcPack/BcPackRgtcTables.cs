// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json;

namespace IraRationis.HLE.Storage.BcPack;

// Local, independently verified codebooks only. No guessed or fitted title data is embedded.
internal sealed class BcPackRgtcTables
{
    private static readonly Lazy<BcPackRgtcTables?> Bc4 = new(() => Load("IRX_BCPACK_BC4_TABLES"));
    private static readonly Lazy<BcPackRgtcTables?> Bc5 = new(() => Load("IRX_BCPACK_BC5_TABLES"));
    private readonly byte[] _pairs;
    private readonly uint?[] _presets;

    private BcPackRgtcTables(byte[] pairs, uint?[] presets)
    {
        _pairs = pairs;
        _presets = presets;
    }

    internal static bool HasTables(ulong mode)
    {
        return TryGet(mode, out _);
    }

    internal static bool TryGet(ulong mode, out BcPackRgtcTables? tables)
    {
        tables = mode switch { 8 => Bc4.Value, 10 => Bc5.Value, _ => null };

        return tables != null;
    }

    internal static bool TryCreate(ReadOnlySpan<byte> pairs, ReadOnlySpan<uint?> presets,
        out BcPackRgtcTables? tables)
    {
        tables = null;

        if (pairs.Length != 64 || presets.Length != 256)
        {
            return false;
        }

        ulong used = 0;

        foreach (var pair in pairs)
        {
            if (pair >= 64 || (used & (1UL << pair)) != 0)
            {
                return false;
            }

            used |= 1UL << pair;
        }

        tables = new BcPackRgtcTables(pairs.ToArray(), presets.ToArray());

        return true;
    }

    internal byte Pair(byte symbol)
    {
        return _pairs[symbol];
    }

    internal bool TryPreset(int slot, out uint endpoints)
    {
        var value = _presets[slot & 255];
        endpoints = value.GetValueOrDefault();

        return value.HasValue;
    }

    private static BcPackRgtcTables? Load(string variable)
    {
        var path = Environment.GetEnvironmentVariable(variable);

        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(path);

            if (stream.Length > 32768)
            {
                throw new InvalidDataException("RGTC table file exceeds 32 KiB.");
            }

            using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 4 });
            var root = doc.RootElement;
            var pairs = root.GetProperty("pairCodes");
            var presets = root.GetProperty("presetEndpoints");

            if (pairs.GetArrayLength() != 64 || presets.GetArrayLength() != 256)
            {
                throw new InvalidDataException("RGTC table length mismatch.");
            }

            var p = new byte[64];
            var e = new uint?[256];

            for (var i = 0; i < p.Length; i++)
            {
                p[i] = pairs[i].GetByte();
            }

            for (var i = 0; i < e.Length; i++)
            {
                e[i] = presets[i].ValueKind == JsonValueKind.Null ? null : presets[i].GetUInt32();
            }

            if (!TryCreate(p, e, out var tables))
            {
                throw new InvalidDataException("RGTC pair codes must be a permutation of 0..63.");
            }

            Console.WriteLine($"[dstorage] R25 loaded local RGTC codebook: {variable}.");

            return tables;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or
                                              InvalidOperationException or KeyNotFoundException or ArgumentException
                                              or FormatException or OverflowException)
        {
            Console.Error.WriteLine($"[dstorage] R25 RGTC codebook refused: {variable}; {exception.Message}.");

            return null;
        }
    }
}
