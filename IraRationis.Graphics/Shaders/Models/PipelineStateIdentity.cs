// SPDX-License-Identifier: GPL-3.0-or-later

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

    internal static string CanonicalHash(uint kind, ReadOnlySpan<byte> bytes)
    {
        // Console stream: kind, two BOOLs, eight 40-byte blend records, tail.
        // Each target has nine 32-bit fields followed by a UINT8 write mask.
        // Only clear the three verified padding bytes after each mask.
        // Do not alter the original record or normalize unknown layouts.
        if (kind != BlendStateKind || bytes.Length != BlendRecordBytes ||
            BinaryPrimitives.ReadUInt32LittleEndian(bytes) != BlendStateKind)
        {
            return Convert.ToHexString(SHA256.HashData(bytes));
        }

        Span<byte> canonical = stackalloc byte[BlendRecordBytes];
        bytes.CopyTo(canonical);

        for (var target = 0; target < RenderTargetCount; target++)
        {
            canonical.Slice(FirstWriteMask + target * RenderTargetStride + 1, 3).Clear();
        }

        return Convert.ToHexString(SHA256.HashData(canonical));
    }

    internal static bool Matches(uint kind, ReadOnlySpan<byte> bytes, string? expected)
    {
        if (expected == null)
        {
            return false;
        }

        // Preserve exact legacy contracts while admitting verified padding variants.
        return string.Equals(CanonicalHash(kind, bytes), expected, StringComparison.Ordinal) ||
               (kind == BlendStateKind && string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), expected,
                   StringComparison.Ordinal));
    }
}
