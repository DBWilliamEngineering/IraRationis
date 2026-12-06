// /*
//  * @file CachedLutRootLayout.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Shaders\CachedLutRootLayout.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file CachedLutRootLayout.cs
 * @description Verifies the root descriptor tables associated with a known cached LUT shader.
 * @author Damon William
 * @date 2026-11-28
 */

using System.Buffers.Binary;
using IraRationis.Shaders.Containers;

namespace IraRationis.Graphics.Shaders;

internal static class CachedLutRootLayout
{
    private const uint Version11 = 2;

    private const int RootHeaderBytes = 6 * sizeof(uint);

    private const int ParameterBytes = 3 * sizeof(uint);

    private const int RangeBytes = 6 * sizeof(uint);

    private const int DescriptorTableHeaderBytes = 2 * sizeof(uint);

    private const uint DescriptorTable = 0;

    private const uint AllStagesVisibility = 0;

    internal static bool MatchesContainer(
        ReadOnlyMemory<byte> container)
    {
        try
        {
            return ShaderContainer
                    .Parse(memory: container)
                    .Part(fourCc: "RTS0") is { } part
                && MatchesSignature(signature: part.Data.Span);
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    internal static bool MatchesSignature(
        ReadOnlySpan<byte> signature)
    {
        // The console cache's native binding blob defines the actual registers and table offsets.
        // The serialized root describes the two tables and can carry different logical register numbers.
        return signature.Length >= RootHeaderBytes
            && ReadWord(
                data: signature,
                wordIndex: 0)
            == Version11
            && ReadWord(
                data: signature,
                wordIndex: 1)
            == 2
            && TrySlice(
                data: signature,
                offset: ReadWord(
                    data: signature,
                    wordIndex: 2),
                bytes: 2 * ParameterBytes,
                result: out var parameters)
            && HasDescriptorTable(
                signature: signature,
                parameter: parameters[..ParameterBytes])
            && HasDescriptorTable(
                signature: signature,
                parameter: parameters[ParameterBytes..]);
    }

    private static bool HasDescriptorTable(
        ReadOnlySpan<byte> signature,
        ReadOnlySpan<byte> parameter)
    {
        return ReadWord(
                data: parameter,
                wordIndex: 0)
            == DescriptorTable
            && ReadWord(
                data: parameter,
                wordIndex: 1)
            == AllStagesVisibility
            && TrySlice(
                data: signature,
                offset: ReadWord(
                    data: parameter,
                    wordIndex: 2),
                bytes: DescriptorTableHeaderBytes,
                result: out var table)
            && ReadWord(
                data: table,
                wordIndex: 0)
            != 0
            && TrySlice(
                data: signature,
                offset: ReadWord(
                    data: table,
                    wordIndex: 1),
                bytes: (ulong)ReadWord(
                    data: table,
                    wordIndex: 0)
                * RangeBytes,
                result: out var _);
    }

    private static uint ReadWord(
        ReadOnlySpan<byte> data,
        int wordIndex)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(source: data[(wordIndex * sizeof(uint))..]);
    }

    private static bool TrySlice(
        ReadOnlySpan<byte> data,
        uint offset,
        ulong bytes,
        out ReadOnlySpan<byte> result)
    {
        result = default(ReadOnlySpan<byte>);

        if (offset > data.Length || bytes > (ulong)data.Length - offset)
        {
            return false;
        }

        result = data.Slice(
            start: (int)offset,
            length: (int)bytes);

        return true;
    }
}
