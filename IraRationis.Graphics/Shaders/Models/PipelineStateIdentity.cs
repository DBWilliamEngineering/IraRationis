// /*
//  * @file PipelineStateIdentity.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Shaders\Models\PipelineStateIdentity.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Buffers.Binary;
using System.Security.Cryptography;

namespace IraRationis.Graphics.Shaders.Models;

/// <summary>Hashes known pipeline ABI layouts without their non-semantic padding.</summary>
internal static class PipelineStateIdentity
{
    private const uint BlendStateKind = 8;

    private const int BlendRecordBytes = 336;

    private const int FirstWriteMask = 48;

    private const int RenderTargetStride = 40;

    private const int RenderTargetCount = 8;

    internal static string CanonicalHash(
        uint kind,
        ReadOnlySpan<byte> bytes)
    {
        // Console stream: kind, two BOOLs, eight 40-byte blend records, tail.
        // Each target has nine 32-bit fields followed by a UINT8 write mask.
        // Only clear the three verified padding bytes after each mask.
        // Do not alter the original record or normalize unknown layouts.
        if (kind != BlendStateKind
            || bytes.Length != BlendRecordBytes
            || BinaryPrimitives.ReadUInt32LittleEndian(source: bytes) != BlendStateKind)
        {
            return Convert.ToHexString(inArray: SHA256.HashData(source: bytes));
        }

        Span<byte> canonical = stackalloc byte[BlendRecordBytes];
        bytes.CopyTo(destination: canonical);

        for (var target = 0; target < RenderTargetCount; target++)
        {
            canonical
                .Slice(
                    start: FirstWriteMask + target * RenderTargetStride + 1,
                    length: 3)
                .Clear();
        }

        return Convert.ToHexString(inArray: SHA256.HashData(source: canonical));
    }

    internal static bool Matches(
        uint kind,
        ReadOnlySpan<byte> bytes,
        string? expected)
    {
        if (expected == null)
        {
            return false;
        }

        // Preserve exact legacy contracts while admitting verified padding variants.
        return string.Equals(
                a: CanonicalHash(
                    kind: kind,
                    bytes: bytes),
                b: expected,
                comparisonType: StringComparison.Ordinal)
            || (kind == BlendStateKind
                && string.Equals(
                    a: Convert.ToHexString(inArray: SHA256.HashData(source: bytes)),
                    b: expected,
                    comparisonType: StringComparison.Ordinal));
    }
}
