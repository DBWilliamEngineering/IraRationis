// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using IraRationis.Shaders.Native;

namespace IraRationis.Runtime.Tests.Contracts;

internal static class Rdna2EntryPreludeTests
{
    internal static void Run()
    {
        var body = Convert.FromHexString("800383BE000081BF");
        var first = Convert.FromHexString("E23680D5963DFF03DC20FCBE0300A0BF800383BE000081BF00009FBF");
        var other = (byte[])first.Clone();
        other[8] ^= 0x31; // The unused literal does not affect V_NOP.
        Require(Rdna2EntryPrelude.TrySkip(first, out var offset) && offset == 16,
            "prelude literal and prefetch length");
        Require(Rdna2EntryPrelude.MatchesStraightLineBody(first, body), "canonical body");
        Require(Rdna2EntryPrelude.MatchesStraightLineBody(other, body), "different inert literal");
        Require(Rdna2EntryPrelude.MatchesStraightLineBody(body, body), "no prelude or padding");
        Require(!Rdna2EntryPrelude.TrySkip(first.AsSpan(0, 8), out _), "truncated literal rejected");
        other[16] ^= 1;
        Require(!Rdna2EntryPrelude.MatchesStraightLineBody(other, body), "changed executable instruction rejected");
        BinaryPrimitives.WriteUInt32LittleEndian(first.AsSpan(first.Length - 4), 0xBF800000U);
        Require(!Rdna2EntryPrelude.MatchesStraightLineBody(first, body), "non-padding trailer rejected");
        Console.WriteLine("R20 RDNA2 entry normalization and strict executable-body contracts passed (CPU only).");
    }

    private static void Require(bool condition, string description)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"RDNA2 entry contract failed: {description}.");
        }
    }
}
