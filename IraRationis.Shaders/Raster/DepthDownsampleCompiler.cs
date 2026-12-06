// /*
//  * @file DepthDownsampleCompiler.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Raster\DepthDownsampleCompiler.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file DepthDownsampleCompiler.cs
 * @description Lowers a verified mip-zero maximum-depth pixel program to host HLSL.
 * @author Damon William
 * @date 2026-11-28
 */

using System.Buffers.Binary;
using System.Security.Cryptography;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Shaders.Raster;

public static class DepthDownsampleCompiler
{
    public const string ContainerHash = "10B0DA73DA9EDDDED4952B02159E5E917F905F2BC28CAAD6FD29D1520C51089A";

    private const string NativeCodeHash = "BD1CE39708C7DF2D07AAA5E773BD060C21993CC14F5185037997DC758104B167";

    private const string CachedCodeHash = "80B87C3F159BA35EB388BB3984B445C998225975F9FB0FE4534B57B46DF695E7";

    private const string CachedBindingsHash = "901902006E77E790B2DFFB02B91C1481AA7C1D9BF483C9E7F1E2B4BFF720FF01";

    private const int ContainerBytes = 1420;

    private const int NativeCodeBytes = 256;

    private const int CachedCodeBytes = 320;

    private const int CachedBindingsBytes = 144;

    private const int ResourceRecordWords = 5;

    private const uint StaticSamplerBinding = 0x401;

    private const uint DescriptorTableSrvBinding = 0x300;

    private const uint StaticSamplerBindingLocation = 0x30004;

    private const uint DepthTextureRegister = 255;

    private const uint TypedTextureElementBytes = 4;

    private const uint DepthTextureBindingLocation = 0x808;

    // Matched by the full local archive container hash and verified cached vertex fetch.
    public const string VertexContainerHash = "1A3D9398072819719CFA29D1D2754CD206DC2EF24E6CC09C37C9FB31841EF284";

    public const string VertexHostSource = """
                                           struct Output
                                           {
                                               float4 Position : SV_Position;
                                               float2 Coordinates : TEXCOORD0;
                                           };
                                           Output main(float3 position : POSITION0, float2 uv : TEXCOORD0)
                                           {
                                               Output output;
                                               output.Position = float4(position, 1.0f);
                                               output.Coordinates = uv;
                                               return output;
                                           }
                                           """;

    // The host bind remaps the guest's table-0 t255, space1 to t0 and preserves s0 addressing.
    public const string HostSource = """
                                     Texture2D<float> SourceDepth : register(t0);
                                     SamplerState SourceSampler : register(s0);

                                     float main(float2 coordinates : TEXCOORD0) : SV_Depth
                                     {
                                         float4 depth = SourceDepth.GatherRed(SourceSampler, coordinates);
                                         return max(max(depth.x, depth.y), max(depth.z, depth.w));
                                     }
                                     """;

    public static bool TryTranslate(
        ReadOnlyMemory<byte> container,
        out string? source)
    {
        source = null;

        if (container.Length != ContainerBytes
            || !HasHash(
                bytes: container.Span,
                expected: ContainerHash))
        {
            return false;
        }

        var programs = NativeProgramReader.Read(container: ShaderContainer.Parse(memory: container));

        if (programs.Count != 1
            || programs[index: 0].Stage != NativeShaderStage.Pixel
            || programs[index: 0].Code.Length != NativeCodeBytes
            || !HasHash(
                bytes: programs[index: 0].Code,
                expected: NativeCodeHash)
            || !HasExpectedBindings(resources: programs[index: 0].UsedResources))
        {
            return false;
        }

        source = HostSource;

        return true;
    }

    public static bool HasVerifiedCachedProgram(
        ReadOnlySpan<byte> code,
        ReadOnlySpan<byte> bindings)
    {
        return code.Length == CachedCodeBytes
            && bindings.Length == CachedBindingsBytes
            && HasHash(
                bytes: code,
                expected: CachedCodeHash)
            && HasHash(
                bytes: bindings,
                expected: CachedBindingsHash);
    }

    private static bool HasExpectedBindings(
        ReadOnlySpan<byte> resources)
    {
        ReadOnlySpan<uint> expected =
        [
            StaticSamplerBinding, 0, 0, 0, StaticSamplerBindingLocation,
            DescriptorTableSrvBinding, 0, DepthTextureRegister, TypedTextureElementBytes, DepthTextureBindingLocation
        ];

        if (resources.Length != 2 * ResourceRecordWords * sizeof(uint))
        {
            return false;
        }

        for (var index = 0; index < expected.Length; index++)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(source: resources[(index * sizeof(uint))..])
                != expected[index: index])
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasHash(
        ReadOnlySpan<byte> bytes,
        string expected)
    {
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];

        _ = SHA256.HashData(
            source: bytes,
            destination: digest);

        return Convert.ToHexString(bytes: digest) == expected;
    }
}
