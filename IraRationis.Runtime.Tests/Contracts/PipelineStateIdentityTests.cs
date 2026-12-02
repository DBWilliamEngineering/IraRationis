// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using IraRationis.Graphics.Shaders.Models;

namespace IraRationis.Runtime.Tests.Contracts;

internal static class PipelineStateIdentityTests
{
    internal static void Run()
    {
        const string expected = "B16CD535827E38638648A7E9E800758FB23B7C226FF56FDA68D5EEE4EBDF2FEE";
        var record = new byte[336];
        BinaryPrimitives.WriteUInt32LittleEndian(record, 8);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(8), 1);
        uint[] fields = [0, 0, 2, 1, 1, 2, 1, 1, 4];

        for (var target = 0; target < 8; target++)
        {
            var start = 12 + target * 40;

            for (var field = 0; field < fields.Length; field++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(start + field * 4), fields[field]);
            }
        }

        record[48] = 15;
        Require(PipelineStateIdentity.CanonicalHash(8, record) == expected, "clean captured blend state");

        record.AsSpan(249, 3).Fill(0x80);
        var snapshot = record.ToArray();
        Require(PipelineStateIdentity.Matches(8, record, expected), "observed padding variant");
        Require(record.AsSpan().SequenceEqual(snapshot), "original evidence preserved");

        for (var target = 0; target < 8; target++)
        {
            record.AsSpan(49 + target * 40, 3).Fill((byte)(target + 1));
        }

        Require(PipelineStateIdentity.Matches(8, record, expected), "all eight padding slots normalized");
        record[248] = 1;
        Require(!PipelineStateIdentity.Matches(8, record, expected), "real write mask change rejected");
        record[248] = 0;
        record[20] = 3;
        Require(!PipelineStateIdentity.Matches(8, record, expected), "real blend factor change rejected");
        record[20] = 2;
        Require(!PipelineStateIdentity.Matches(9, record, expected), "unrecognized record kind unchanged");
        Require(!PipelineStateIdentity.Matches(8, record.AsSpan(0, 335), expected), "truncated record rejected");
        Console.WriteLine("R19.1 canonical PSO padding and semantic change contracts passed (CPU only).");
    }

    private static void Require(bool condition, string description)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"Pipeline state identity contract failed: {description}.");
        }
    }
}
