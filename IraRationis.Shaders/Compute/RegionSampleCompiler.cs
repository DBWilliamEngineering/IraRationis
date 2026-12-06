// /*
//  * @file RegionSampleCompiler.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\RegionSampleCompiler.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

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
    public enum Operation
    {
        Unknown = 0,

        Filtered = 1,

        Load = 2,

        LoadFlipY = 3
    }

    public const string ContainerHash = "6BA1E5D9E5EB41449EA4E37DB029F75E700CAD50CC9A6CBC161158CCFB16CB9E";

    public const string NativeHash = "4E1CAAC8B623EE5D4CB6D135E50D74E2D49102C0A89462D9942CC709A99F7E8E";

    public const string LoadContainerHash = "9AD2F116A0E0A1B2F04279F4E648760EB5685B7049CF107C1611C430C948B46A";

    public const string FlipLoadContainerHash = "59042E1E86664D160CEDE31070F76A3A7377B834859F0D9EA6D23C66B61664CD";

    private const string LoadNativeHash = "F809B3BE09BD140710AF06E24306FA8A45BF3CB6370F281114CB656A9D25C614";

    private const string FlipLoadNativeHash = "F7B16E3859F46C2CBA81FF39EB53F740861F3209FDA04889CF56759974E7507D";

    private const int DepthOffset = 8;

    private const int MipOffset = 12;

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

    // Both load variants use explicit integer coordinates and a CBV-selected mip.
    // The flipped variant computes ~y + declaredHeight, not a normalized UV inversion.
    private const string IntegerLoadSource = """
                                             Texture2D<float4> SourceImage : register(t0);
                                             RWTexture2D<float4> DestinationImage : register(u0);
                                             cbuffer RegionParameters : register(b0)
                                             {
                                                 uint4 Extent;
                                                 uint4 Origin;
                                                 uint4 Reserved0;
                                                 uint4 Reserved1;
                                             };
                                             [numthreads(8,8,1)]
                                             void main(uint3 thread : SV_DispatchThreadID)
                                             {
                                                 if (any(thread >= Extent.xyz))
                                                 {
                                                     return;
                                                 }
                                                 uint2 source = thread.xy;
                                             #if IRX_FLIP_Y
                                                 source.y = Extent.y - 1u - source.y;
                                             #endif
                                                 DestinationImage[Origin.xy + thread.xy] = SourceImage.Load(int3(source, Extent.w));
                                             }
                                             """;

    public static bool IsSupportedContainer(
        string identity)
    {
        return identity is ContainerHash or LoadContainerHash or FlipLoadContainerHash;
    }

    public static string GetHostSource(
        Operation operation)
    {
        return operation switch
        {
            Operation.Filtered => HostSource,
            Operation.Load => "#define IRX_FLIP_Y 0\n" + IntegerLoadSource,
            Operation.LoadFlipY => "#define IRX_FLIP_Y 1\n" + IntegerLoadSource,
            var _ => throw new ArgumentOutOfRangeException(paramName: nameof(operation))
        };
    }

    public static bool Matches(
        byte[] container)
    {
        return TryClassify(
            container: container,
            operation: out var _);
    }

    public static bool TryClassify(
        byte[] container,
        out Operation operation)
    {
        operation = Operation.Unknown;
        var identity = Convert.ToHexString(inArray: SHA256.HashData(source: container));

        var expected = identity switch
        {
            ContainerHash => (Operation.Filtered, NativeHash, 6U, 20U, 80),
            LoadContainerHash => (Operation.Load, LoadNativeHash, 6U, 26U, 60),
            FlipLoadContainerHash => (Operation.LoadFlipY, FlipLoadNativeHash, 9U, 26U, 60),
            var _ => (Operation.Unknown, string.Empty, 0U, 0U, 0)
        };

        if (expected.Item1 == Operation.Unknown)
        {
            return false;
        }

        var programs = NativeProgramReader.Read(container: ShaderContainer.Parse(memory: container));

        if (programs is not [var program]
            || program.Stage != NativeShaderStage.Compute
            || !program.Wave64
            || program.VectorRegisters != expected.Item3
            || program.ScalarRegisters != expected.Item4
            || program.LocalBytes != 0
            || program.Threads is not [8, 8, 1]
            || program.RootLayout.Length != expected.Item5
            || program.UsedResources.Length != expected.Item5
            || Convert.ToHexString(inArray: SHA256.HashData(source: program.Code)) != expected.Item2)
        {
            return false;
        }

        operation = expected.Item1;

        return true;
    }

    public static bool TryReadRegion(
        ReadOnlySpan<byte> bytes,
        uint destinationWidth,
        uint destinationHeight,
        uint groupsX,
        uint groupsY,
        out Region region)
    {
        return TryReadRegion(
            bytes: bytes,
            destinationWidth: destinationWidth,
            destinationHeight: destinationHeight,
            groupsX: groupsX,
            groupsY: groupsY,
            operation: Operation.Filtered,
            sourceWidth: 0,
            sourceHeight: 0,
            region: out region);
    }

    public static bool TryReadRegion(
        ReadOnlySpan<byte> bytes,
        uint destinationWidth,
        uint destinationHeight,
        uint groupsX,
        uint groupsY,
        Operation operation,
        uint sourceWidth,
        uint sourceHeight,
        out Region region)
    {
        region = default(Region);

        if (operation is not (Operation.Filtered or Operation.Load or Operation.LoadFlipY))
        {
            return false;
        }

        if (bytes.Length != ConstantBytes
            || destinationWidth is 0 or > MaximumExtent
            || destinationHeight is 0 or > MaximumExtent
            || groupsX is 0 or > 128
            || groupsY is 0 or > 128)
        {
            return false;
        }

        var width = BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[..]);
        var height = BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[(ExtentOffset + 4)..]);
        var x = BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[OriginOffset..]);
        var y = BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[(OriginOffset + 4)..]);

        if (width == 0
            || height == 0
            || x >= destinationWidth
            || y >= destinationHeight
            || width > destinationWidth - x
            || height > destinationHeight - y)
        {
            return false;
        }

        if (operation is Operation.Load or Operation.LoadFlipY)
        {
            // The current placed descriptor contract exposes mip zero only. Reject a load
            // outside that view, including the un-clipped height used by the flipped shader.
            if (BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[DepthOffset..]) == 0
                || BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[MipOffset..]) != 0
                || width > sourceWidth
                || height > sourceHeight)
            {
                return false;
            }
        }

        // The shader clips excess lanes and can also dispatch less than the declared extent.
        // Account only for the texels actually written, never the requested rectangle alone.
        width = Math.Min(
            val1: width,
            val2: groupsX * ThreadsPerAxis);

        height = Math.Min(
            val1: height,
            val2: groupsY * ThreadsPerAxis);

        if (operation is Operation.Load or Operation.LoadFlipY)
        {
            region = new Region(
                X: x,
                Y: y,
                Width: width,
                Height: height);

            return true;
        }

        for (var axis = 0; axis < 2; axis++)
        {
            var scale = BinaryPrimitives.ReadSingleLittleEndian(source: bytes[(TransformOffset + axis * 4)..]);
            var offset = BinaryPrimitives.ReadSingleLittleEndian(source: bytes[(TransformOffset + 8 + axis * 4)..]);

            if (!float.IsFinite(f: scale)
                || !float.IsFinite(f: offset)
                || !float.IsFinite(
                    f: MathF.FusedMultiplyAdd(
                        x: scale,
                        y: (axis == 0
                            ? width
                            : height)
                        - 1,
                        z: offset)))
            {
                return false;
            }
        }

        region = new Region(
            X: x,
            Y: y,
            Width: width,
            Height: height);

        return true;
    }

    public readonly record struct Region(
        uint X,
        uint Y,
        uint Width,
        uint Height);
}
