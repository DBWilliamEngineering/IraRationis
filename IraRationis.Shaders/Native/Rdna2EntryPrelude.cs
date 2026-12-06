// /*
//  * @file Rdna2EntryPrelude.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Native\Rdna2EntryPrelude.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;

namespace IraRationis.Shaders.Native;

/// <summary>Recognizes only the console's inert GFX10 entry prelude, never arbitrary unknown instructions.</summary>
public static class Rdna2EntryPrelude
{
    public static bool TrySkip(
        ReadOnlySpan<byte> code,
        out int offset)
    {
        offset = 0;

        if (code.IsEmpty || (code.Length & 3) != 0)
        {
            return false;
        }

        while (offset <= code.Length - 4
               && (Word(
                       code: code,
                       offset: offset)
                   & 0xFFFF0000U)
               == 0xD5800000U)
        {
            if (offset > code.Length - 8)
            {
                return false;
            }

            var operands = Word(
                code: code,
                offset: offset + 4);

            var literal = (operands & 511U) == 255
                || ((operands >> 9) & 511U) == 255
                || ((operands >> 18) & 511U) == 255;

            var bytes = literal
                ? 12
                : 8;

            if (offset > code.Length - bytes)
            {
                return false;
            }

            offset += bytes;
        }

        if (offset <= code.Length - 4
            && (Word(
                    code: code,
                    offset: offset)
                & 0xFFFF0000U)
            == 0xBFA00000U)
        {
            offset += 4;
        }

        return offset < code.Length;
    }

    public static bool MatchesStraightLineBody(
        ReadOnlySpan<byte> code,
        ReadOnlySpan<byte> expected)
    {
        // A validated, exact executable body ending in S_ENDPGM may have only S_CODE_END padding.
        // Never remove internal instructions or infer equivalence from a name/hash alone.
        if (expected.Length < 4
            || (expected.Length & 3) != 0
            || Word(
                code: expected,
                offset: expected.Length - 4)
            != 0xBF810000U
            || !TrySkip(
                code: code,
                offset: out var offset)
            || expected.Length > code.Length - offset
            || !code
                .Slice(
                    start: offset,
                    length: expected.Length)
                .SequenceEqual(other: expected))
        {
            return false;
        }

        for (offset += expected.Length; offset < code.Length; offset += 4)
        {
            if (Word(
                    code: code,
                    offset: offset)
                != 0xBF9F0000U)
            {
                return false;
            }
        }

        return true;
    }

    private static uint Word(
        ReadOnlySpan<byte> code,
        int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(source: code[offset..]);
    }
}
