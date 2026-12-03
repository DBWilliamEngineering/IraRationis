/*
 * @file RegionSampleCompiler.cs
 * @description Lowers the verified native rectangular level-zero sampling program.
 * @author Damon William
 * @date 2026-12-03
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using System.Buffers.Binary;
using System.Security.Cryptography;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Shaders.Compute;

public static class RegionSampleCompiler
{
    public const string ContainerHash = "6BA1E5D9E5EB41449EA4E37DB029F75E700CAD50CC9A6CBC161158CCFB16CB9E";
    public const string NativeHash = "4E1CAAC8B623EE5D4CB6D135E50D74E2D49102C0A89462D9942CC709A99F7E8E";
    public const string RootHash = "6D7FD31D026631AB5C796B657D85159D02FA2ECB33A912BA8B2C1C88A1AD6159";
    public const int ConstantBytes = 64;
    public const uint ThreadsPerAxis = 8;
    public const int MaximumExtent = 1024;
    public const ulong SourceOffset = 0;
    public const ulong DestinationOffset = 32;
    public const ulong ConstantsOffset = 64;
    private const int ExtentOffset = 0;
    private const int OriginOffset = 16;
    private const int TransformOffset = 32;

    // Native: bounds check; FMA normalized UV; image_sample_lz; integer destination
    // origin addition; image_store. Static sampler words 92/C00000/18500000/0.
    public const string HostSource = """
                                     Texture2D<float4> SourceImage : register(t0);
                                     RWTexture2D<float4> DestinationImage : register(u0);
                                     SamplerState SourceSampler : register(s0);
                                     cbuffer RegionParameters : register(b0)
                                     {
                                         uint4 Extent;
                                         uint4 Origin;
                                         float4 Transform;
                                         uint4 Reserved;
                                     };
                                     [numthreads(8,8,1)]
                                     void main(uint3 thread : SV_DispatchThreadID)
                                     {
                                         if (any(thread.xy >= Extent.xy))
                                             return;
                                         float2 uv = mad(float2(thread.xy), Transform.xy, Transform.zw);
                                         DestinationImage[Origin.xy + thread.xy] = SourceImage.SampleLevel(SourceSampler, uv, 0.0f);
                                     }
                                     """;

    public static bool Matches(byte[] container)
    {
        if (Convert.ToHexString(SHA256.HashData(container)) != ContainerHash)
        {
            return false;
        }

        var programs = NativeProgramReader.Read(ShaderContainer.Parse(container));

        return programs is [var program] && program.Stage == NativeShaderStage.Compute && program.Wave64 &&
               program.VectorRegisters == 6 && program.ScalarRegisters == 20 && program.LocalBytes == 0 &&
               program.Threads is [8, 8, 1] && program.RootLayout.Length == 80 && program.UsedResources.Length == 80 &&
               Convert.ToHexString(SHA256.HashData(program.Code)) == NativeHash;
    }

    public static bool TryReadRegion(ReadOnlySpan<byte> bytes, uint destinationWidth, uint destinationHeight,
        uint groupsX, uint groupsY, out Region region)
    {
        region = default;

        if (bytes.Length != ConstantBytes || destinationWidth is 0 or > MaximumExtent ||
            destinationHeight is 0 or > MaximumExtent || groupsX is 0 or > 128 || groupsY is 0 or > 128)
        {
            return false;
        }

        var width = BinaryPrimitives.ReadUInt32LittleEndian(bytes[..]);
        var height = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(ExtentOffset + 4)..]);
        var x = BinaryPrimitives.ReadUInt32LittleEndian(bytes[OriginOffset..]);
        var y = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(OriginOffset + 4)..]);

        if (width == 0 || height == 0 || x >= destinationWidth || y >= destinationHeight ||
            width > destinationWidth - x || height > destinationHeight - y)
        {
            return false;
        }

        // The shader clips excess lanes and can also dispatch less than the declared extent.
        // Account only for the texels actually written, never the requested rectangle alone.
        width = Math.Min(width, groupsX * ThreadsPerAxis);
        height = Math.Min(height, groupsY * ThreadsPerAxis);

        for (var axis = 0; axis < 2; axis++)
        {
            var scale = BinaryPrimitives.ReadSingleLittleEndian(bytes[(TransformOffset + axis * 4)..]);
            var offset = BinaryPrimitives.ReadSingleLittleEndian(bytes[(TransformOffset + 8 + axis * 4)..]);

            if (!float.IsFinite(scale) || !float.IsFinite(offset) ||
                !float.IsFinite(MathF.FusedMultiplyAdd(scale, (axis == 0 ? width : height) - 1, offset)))
            {
                return false;
            }
        }

        region = new Region(x, y, width, height);

        return true;
    }

    public readonly record struct Region(uint X, uint Y, uint Width, uint Height);
}
