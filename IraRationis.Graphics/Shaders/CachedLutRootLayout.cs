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

    internal static bool MatchesContainer(ReadOnlyMemory<byte> container)
    {
        try
        {
            return ShaderContainer.Parse(container).Part("RTS0") is { } part &&
                   MatchesSignature(part.Data.Span);
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    internal static bool MatchesSignature(ReadOnlySpan<byte> signature)
    {
        // The console cache's native binding blob defines the actual registers and table offsets.
        // The serialized root describes the two tables and can carry different logical register numbers.
        return signature.Length >= RootHeaderBytes && ReadWord(signature, 0) == Version11 &&
               ReadWord(signature, 1) == 2 &&
               TrySlice(signature, ReadWord(signature, 2), 2 * ParameterBytes, out var parameters) &&
               HasDescriptorTable(signature, parameters[..ParameterBytes]) &&
               HasDescriptorTable(signature, parameters[ParameterBytes..]);
    }

    private static bool HasDescriptorTable(ReadOnlySpan<byte> signature, ReadOnlySpan<byte> parameter)
    {
        return ReadWord(parameter, 0) == DescriptorTable && ReadWord(parameter, 1) == AllStagesVisibility &&
               TrySlice(signature, ReadWord(parameter, 2), DescriptorTableHeaderBytes, out var table) &&
               ReadWord(table, 0) != 0 &&
               TrySlice(signature, ReadWord(table, 1), (ulong)ReadWord(table, 0) * RangeBytes, out _);
    }

    private static uint ReadWord(ReadOnlySpan<byte> data, int wordIndex)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(data[(wordIndex * sizeof(uint))..]);
    }

    private static bool TrySlice(ReadOnlySpan<byte> data, uint offset, ulong bytes, out ReadOnlySpan<byte> result)
    {
        result = default;

        if (offset > data.Length || bytes > (ulong)data.Length - offset)
        {
            return false;
        }

        result = data.Slice((int)offset, (int)bytes);

        return true;
    }
}
