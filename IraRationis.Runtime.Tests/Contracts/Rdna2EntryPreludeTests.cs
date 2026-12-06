// /*
//  * @file Rdna2EntryPreludeTests.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Contracts\Rdna2EntryPreludeTests.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using IraRationis.Shaders.Native;

namespace IraRationis.Runtime.Tests.Contracts;

internal static class Rdna2EntryPreludeTests
{
    internal static void Run()
    {
        var body = Convert.FromHexString(s: "800383BE000081BF");
        var first = Convert.FromHexString(s: "E23680D5963DFF03DC20FCBE0300A0BF800383BE000081BF00009FBF");
        var other = (byte[])first.Clone();
        other[8] ^= 0x31; // The unused literal does not affect V_NOP.

        Require(
            condition: Rdna2EntryPrelude.TrySkip(
                code: first,
                offset: out var offset)
            && offset == 16,
            description: "prelude literal and prefetch length");

        Require(
            condition: Rdna2EntryPrelude.MatchesStraightLineBody(
                code: first,
                expected: body),
            description: "canonical body");

        Require(
            condition: Rdna2EntryPrelude.MatchesStraightLineBody(
                code: other,
                expected: body),
            description: "different inert literal");

        Require(
            condition: Rdna2EntryPrelude.MatchesStraightLineBody(
                code: body,
                expected: body),
            description: "no prelude or padding");

        Require(
            condition: !Rdna2EntryPrelude.TrySkip(
                code: first.AsSpan(
                    start: 0,
                    length: 8),
                offset: out var _),
            description: "truncated literal rejected");

        other[16] ^= 1;

        Require(
            condition: !Rdna2EntryPrelude.MatchesStraightLineBody(
                code: other,
                expected: body),
            description: "changed executable instruction rejected");

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: first.AsSpan(start: first.Length - 4),
            value: 0xBF800000U);

        Require(
            condition: !Rdna2EntryPrelude.MatchesStraightLineBody(
                code: first,
                expected: body),
            description: "non-padding trailer rejected");

        Console.WriteLine(
            value: "R20 RDNA2 entry normalization and strict executable-body contracts passed (CPU only).");
    }

    private static void Require(
        bool condition,
        string description)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: $"RDNA2 entry contract failed: {description}.");
        }
    }
}
