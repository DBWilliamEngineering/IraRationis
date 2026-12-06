// /*
//  * @file StencilMaskedDilationCompiler.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\StencilMaskedDilationCompiler.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Shaders.Compute;

/// <summary>
///     Bounded stencil-masked image dilation, recovered by differential instruction execution.
///     Candidate lowering only; no guest dispatch admission or authoritative writer publication.
/// </summary>
public static class StencilMaskedDilationCompiler
{
    public const int GuestConstantBytes = 144;

    public const uint ThreadsPerAxis = 8;

    public const int MaximumRadius = 7;

    public const uint MaximumExtent = 16384;

    private const string CodeHash = "4F75A019CE199BBBCE987BD16FB0D4DD6090FD50454BE57826C8A335D8B946D4";

    private const string LayoutHash = "D93AD6537A75666ECAF690B612520448E2052F432247209399C43DBE6D26D4CF";

    private const string ResourcesHash = "BB4795CF97AF4809DA089F8BE4346713EE19C531B69EA23BF24ED77ADE2BEE74";

    // Host b0 is compacted from the validated guest parameter block. Default SRV component mapping
    // exposes the X32_TYPELESS_G8X24_UINT stencil component as G. A separate plane-1 SRV is required.
    // In-place UAV reads only marked pixels; writes only unmarked pixels, so those sets are disjoint.
    // Requires a typed-load-capable RGBA8_UNORM UAV and valid, stable producer contents.
    public const string HostSource = """
                                     Texture2D<uint4> Stencil : register(t0);
                                     RWTexture2D<float4> Color : register(u0);
                                     cbuffer Parameters : register(b0) { uint Extent; uint BitIndex; };
                                     static const int2 Directions[8] = {
                                         int2(0,1), int2(1,1), int2(1,0), int2(1,-1),
                                         int2(0,-1), int2(-1,-1), int2(-1,0), int2(-1,1)
                                     };
                                     [numthreads(8,8,1)]
                                     void main(uint3 id : SV_DispatchThreadID)
                                     {
                                         if (id.x >= Extent || id.y >= Extent || id.z != 0 || BitIndex > 7) { return; }
                                         int2 p = int2(id.xy);
                                         uint mask = 1u << BitIndex;
                                         if ((Stencil.Load(int3(p,0)).g & mask) != 0) { return; }
                                         [loop] for (int r = 1; r <= 7; ++r)
                                         {
                                             precise float4 total = 0;
                                             uint count = 0;
                                             [unroll] for (int d = 0; d < 8; ++d)
                                             {
                                                 int2 q = p + r * Directions[d];
                                                 if (q.x > 0 && q.y > 0 && q.x < int(Extent) && q.y < int(Extent))
                                                 {
                                                     if ((Stencil.Load(int3(q,0)).g & mask) != 0)
                                                     {
                                                         total += Color[q];
                                                         ++count;
                                                     }
                                                 }
                                             }
                                             if (count != 0) { Color[p] = total / float(count); return; }
                                         }
                                     }
                                     """;
    private static readonly (int X, int Y)[] Directions =
        [(0, 1), (1, 1), (1, 0), (1, -1), (0, -1), (-1, -1), (-1, 0), (-1, 1)];

    public static bool Matches(
        ReadOnlyMemory<byte> container)
    {
        try
        {
            var programs = NativeProgramReader.Read(container: ShaderContainer.Parse(memory: container));

            return programs.Count == 1 && Matches(program: programs[index: 0]);
        }
        catch (Exception exception) when (exception is InvalidDataException
                                              or IOException
                                              or ArgumentException
                                              or NotSupportedException
                                              or OverflowException)
        {
            return false;
        }
    }

    public static bool Matches(
        NativeProgram program)
    {
        return program.Stage == NativeShaderStage.Compute
            && program.Wave64
            && program.LocalBytes == 0
            && program.VectorRegisters == 24
            && program.ScalarRegisters == 49
            && program.Threads is [8, 8, 1]
            && program.Code.Length == 8960
            && program.RootLayout.Length == 400
            && program.UsedResources.Length == 60
            && HashMatches(
                bytes: program.Code,
                expected: CodeHash)
            && HashMatches(
                bytes: program.RootLayout,
                expected: LayoutHash)
            && HashMatches(
                bytes: program.UsedResources,
                expected: ResourcesHash);
    }

    private static bool HashMatches(
        ReadOnlySpan<byte> bytes,
        string expected)
    {
        return Convert.ToHexString(inArray: SHA256.HashData(source: bytes)) == expected;
    }

    public static bool TryReadParameters(
        ReadOnlySpan<byte> guestConstants,
        uint width,
        uint height,
        uint groupsX,
        uint groupsY,
        uint groupsZ,
        out uint extent,
        out uint bit)
    {
        extent = 0;
        bit = 0;

        if (guestConstants.Length != GuestConstantBytes)
        {
            return false;
        }

        var bound = BinaryPrimitives.ReadUInt32LittleEndian(source: guestConstants[0x10..]);
        var index = BinaryPrimitives.ReadUInt32LittleEndian(source: guestConstants[0x74..]);

        // Only the real eight-bit stencil plane is admitted, even though the ISA masks a 32-bit shift.
        if (bound is 0 or > MaximumExtent
            || bound != width
            || bound != height
            || bound % ThreadsPerAxis != 0
            || groupsX != bound / ThreadsPerAxis
            || groupsY != groupsX
            || groupsZ != 1
            || index > 7)
        {
            return false;
        }

        extent = bound;
        bit = index;

        return true;
    }

    // CPU oracle for bounded, immutable inputs. It never reads colors from pixels that it can write.
    public static bool TryEvaluatePixel(
        ReadOnlySpan<byte> stencil,
        ReadOnlySpan<Vector4> colors,
        int extent,
        int x,
        int y,
        uint bit,
        out Vector4 output)
    {
        output = default(Vector4);

        if (extent <= 0
            || extent > MaximumExtent
            || (uint)x >= (uint)extent
            || (uint)y >= (uint)extent
            || bit > 7
            || stencil.Length != (long)extent * extent
            || colors.Length != stencil.Length)
        {
            return false;
        }

        var mask = 1U << (int)bit;

        if ((stencil[index: y * extent + x] & mask) != 0)
        {
            return false;
        }

        for (var radius = 1; radius <= MaximumRadius; radius++)
        {
            var sum = Vector4.Zero;
            var count = 0;

            foreach (var direction in Directions)
            {
                var nx = x + radius * direction.X;
                var ny = y + radius * direction.Y;

                // Native comparisons exclude coordinate zero from neighbor reads.
                if (nx <= 0 || ny <= 0 || nx >= extent || ny >= extent)
                {
                    continue;
                }

                var index = ny * extent + nx;

                if ((stencil[index: index] & mask) == 0)
                {
                    continue;
                }

                sum += colors[index: index];
                count++;
            }

            if (count != 0)
            {
                output = sum / count;

                return true;
            }
        }

        return false;
    }
}
