// /*
//  * @file WaveMipReductionCompiler.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\WaveMipReductionCompiler.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using System.Numerics;

namespace IraRationis.Shaders.Compute;

/// <summary>Semantic lowering of a verified wave64 four-level image reduction.</summary>
public static class WaveMipReductionCompiler
{
    public const string ContainerHash = "D33DA892D1839F5B417206CAA5EFC0C17DC5CBB7D5AC432BB83B02DCAC326AF2";

    public const string ThreeLevelContainerHash = "EB16D6C4C6CFA365CFD9DD1E95B5ADD0980AB0C56766DB567D1BA4221E1D5B8A";

    public const int GuestConstantBytes = 96;

    public const int Levels = 4;

    public const uint Threads = 8;

    private const int VerticalStepOffset = sizeof(float);

    private const int SampleLodOffset = 2 * sizeof(float);

    // The native program samples once per lane, then uses DS swizzles (xor 1/8,
    // xor 2/16) and readlane 0/4/32/36. Use explicit shared reductions so the
    // host does not depend on wave size or wave lane ordering. Only a single
    // representative lane writes each lower mip; intermediate values are float4.
    public const string HostSource = """
                                     Texture2D<float4> Input : register(t0);
                                     SamplerState LinearClamp : register(s0);
                                     RWTexture2D<float4> Mip1 : register(u0);
                                     RWTexture2D<float4> Mip2 : register(u1);
                                     RWTexture2D<float4> Mip3 : register(u2);
                                     #ifndef IRX_THREE_LEVELS
                                     RWTexture2D<float4> Mip4 : register(u3);
                                     #endif
                                     groupshared float4 Level1[64];
                                     groupshared float4 Level2[16];
                                     groupshared float4 Level3[4];

                                     [numthreads(8,8,1)]
                                     void main(uint3 id : SV_DispatchThreadID, uint3 local : SV_GroupThreadID, uint3 group : SV_GroupID)
                                     {
                                         uint width, height;
                                         Mip1.GetDimensions(width, height);
                                         float2 uv = (float2(id.xy) + 0.5f) / float2(width, height);
                                         float4 value = Input.SampleLevel(LinearClamp, uv, 0.0f);
                                         uint index = local.y * 8 + local.x;
                                         Level1[index] = value;
                                         Mip1[id.xy] = value;
                                         GroupMemoryBarrierWithGroupSync();

                                         if (((local.x | local.y) & 1u) == 0u)
                                         {
                                             precise float4 sum = Level1[index] + Level1[index + 1];
                                             sum = sum + Level1[index + 8];
                                             sum = sum + Level1[index + 9];
                                             float4 avg = sum * 0.25f;
                                             Level2[(local.y / 2) * 4 + local.x / 2] = avg;
                                             Mip2[id.xy / 2] = avg;
                                         }
                                         GroupMemoryBarrierWithGroupSync();

                                         if (((local.x | local.y) & 3u) == 0u)
                                         {
                                             uint i = (local.y / 2) * 4 + local.x / 2;
                                             precise float4 sum = Level2[i] + Level2[i + 1];
                                             sum = sum + Level2[i + 4];
                                             sum = sum + Level2[i + 5];
                                             float4 avg = sum * 0.25f;
                                             Level3[(local.y / 4) * 2 + local.x / 4] = avg;
                                             Mip3[id.xy / 4] = avg;
                                         }
                                         #ifndef IRX_THREE_LEVELS
                                         GroupMemoryBarrierWithGroupSync();

                                         if (index == 0u)
                                         {
                                             precise float4 sum = Level3[0] + Level3[1];
                                             sum = sum + Level3[2];
                                             sum = sum + Level3[3];
                                             Mip4[group.xy] = sum * 0.25f;
                                         }
                                         #endif
                                     }
                                     """;

    public static int GetLevelCount(
        string hash)
    {
        return hash switch
        {
            ContainerHash => 4,
            ThreeLevelContainerHash => 3,
            var _ => 0
        };
    }

    public static ulong ConstantOffset(
        int levels)
    {
        if (levels is not (3 or 4))
        {
            throw new ArgumentOutOfRangeException(paramName: nameof(levels));
        }

        return (ulong)(levels + 1) * 32;
    }

    public static string GetHostSource(
        int levels)
    {
        _ = ConstantOffset(levels: levels);

        return levels == 4
            ? HostSource
            : "#define IRX_THREE_LEVELS 1\n" + HostSource;
    }

    public static bool TryValidateExtent(
        uint width,
        uint height,
        uint x,
        uint y,
        uint z)
    {
        return width is >= 16 and <= 16384
            && height is >= 16 and <= 16384
            && BitOperations.IsPow2(value: width)
            && BitOperations.IsPow2(value: height)
            && x == width / 16
            && y == height / 16
            && z == 1;
    }

    public static bool TryReadParameters(
        ReadOnlySpan<byte> bytes,
        uint width,
        uint height,
        uint singleViewSourceMip = 0)
    {
        if (bytes.Length != GuestConstantBytes
            || width == 0
            || height == 0
            || BinaryPrimitives.ReadSingleLittleEndian(source: bytes) != 2.0f / width
            || BinaryPrimitives.ReadSingleLittleEndian(source: bytes[VerticalStepOffset..]) != 2.0f / height)
        {
            return false;
        }

        // The host SRV exposes a single subresource. Both observed LOD encodings select it.
        var sampleLod = BinaryPrimitives.ReadSingleLittleEndian(source: bytes[SampleLodOffset..]);

        return sampleLod == 0.0f || sampleLod == singleViewSourceMip;
    }

    public static Vector4[][] Evaluate(
        ReadOnlySpan<Vector4> source,
        int width,
        int height,
        int levels = Levels)
    {
        _ = ConstantOffset(levels: levels);

        if (width is < 16 or > 16384
            || height is < 16 or > 16384
            || !BitOperations.IsPow2(value: (uint)width)
            || !BitOperations.IsPow2(value: (uint)height)
            || source.Length != checked(width * height))
        {
            throw new ArgumentException(message: "Four-level reduction requires a complete power-of-two input.");
        }

        var result = new Vector4[levels][];
        var previous = source;

        for (var level = 0; level < levels; level++)
        {
            var nextWidth = width / 2;
            var nextHeight = height / 2;
            var output = new Vector4[nextWidth * nextHeight];

            for (var y = 0; y < nextHeight; y++)
            {
                for (var x = 0; x < nextWidth; x++)
                {
                    var i = 2 * y * width + 2 * x;

                    output[y * nextWidth + x]
                        = (previous[index: i]
                            + previous[index: i + 1]
                            + previous[index: i + width]
                            + previous[index: i + width + 1])
                        * 0.25f;
                }
            }

            result[level] = output;
            previous = output;
            width = nextWidth;
            height = nextHeight;
        }

        return result;
    }
}
