/*
 * @file EntityMaskClearDepthCompiler.cs
 * @description Lowers the verified fullscreen entity-mask clear and depth-copy shader pair to host HLSL.
 * @author Damon William
 * @date 2026-11-29
 */

using System.Security.Cryptography;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Shaders.Raster;

public static class EntityMaskClearDepthCompiler
{
    public const string VertexContainerHash = "6C20755EACBE6C41F11B0B340B2B8E3F11272D4DDC0AA4B14B97A308C8433A8A";
    public const string PixelContainerHash = "DD91E1F16BCCB932F8D88C2307AC2E0BE2D56DDB6EAFBD99CCB6805152307BB7";

    private const int VertexContainerBytes = 1516;
    private const int PixelContainerBytes = 2056;
    private const string VertexNativeCodeHash = "B95F9C67B81BFFA4D9DDFF3AF736F61FD33DDD681C13D993DE6FBE551596D9E5";
    private const string PixelNativeCodeHash = "3A54079CACDE94EAE3F6A9900AA1918B143CA32FB04D8C47EBDAC21309B165A7";
    private const string NativeRootLayoutHash = "245CB7366D909540496C3C913F12A41B32302FFB2D232F66BA6F7ECF4DA02739";
    private const string PixelUsedResourcesHash = "B60B69585E579F847CEE02E37BA0D7A2A630B65141D13281FC75913301AD3D6F";

    private const string Varyings = """
                                    struct FullscreenVertex
                                    {
                                        float4 Position : SV_Position;
                                        float2 TextureCoordinate : TEXCOORD0;
                                    };
                                    """ + "\n";

    public const string VertexSource = Varyings + """
                                                  FullscreenVertex main(uint vertexId : SV_VertexID)
                                                  {
                                                      float2 uv = float2(vertexId & 2u, (vertexId << 1u) & 2u);
                                                      FullscreenVertex output;
                                                      output.Position = float4(uv.x * 2.0f - 1.0f, 1.0f - uv.y * 2.0f, 0.0f, 1.0f);
                                                      output.TextureCoordinate = uv;
                                                      return output;
                                                  }
                                                  """;

    // Host t0 maps guest t136, space1 at table 1 byte 0. Host s0 must match guest static sampler s0 at index 1.
    public const string PixelSource = Varyings + """
                                                 Texture2D<float> SourceDepth : register(t0);
                                                 SamplerState DepthSampler : register(s0);

                                                 struct ClearOutput
                                                 {
                                                     float4 Color0 : SV_Target0;
                                                     float2 Color1 : SV_Target1;
                                                     float4 Color2 : SV_Target2;
                                                     float Depth : SV_Depth;
                                                 };

                                                 ClearOutput main(FullscreenVertex input)
                                                 {
                                                     ClearOutput output;
                                                     output.Color0 = 0.0f;
                                                     output.Color1 = 0.0f;
                                                     output.Color2 = 0.0f;
                                                     output.Depth = SourceDepth.SampleLevel(DepthSampler, input.TextureCoordinate, 0.0f);
                                                     return output;
                                                 }
                                                 """;

    public static bool TryTranslate(ReadOnlyMemory<byte> vertex, ReadOnlyMemory<byte> pixel,
        out string? vertexSource, out string? pixelSource)
    {
        vertexSource = null;
        pixelSource = null;

        if (vertex.Length != VertexContainerBytes || pixel.Length != PixelContainerBytes ||
            !HasHash(vertex.Span, VertexContainerHash) || !HasHash(pixel.Span, PixelContainerHash))
        {
            return false;
        }

        var vertexPrograms = NativeProgramReader.Read(ShaderContainer.Parse(vertex));
        var pixelPrograms = NativeProgramReader.Read(ShaderContainer.Parse(pixel));

        if (vertexPrograms.Count != 1 || pixelPrograms.Count != 1 ||
            !MatchesProgram(vertexPrograms[0], NativeShaderStage.Vertex, VertexNativeCodeHash) ||
            !MatchesProgram(pixelPrograms[0], NativeShaderStage.Pixel, PixelNativeCodeHash) ||
            vertexPrograms[0].UsedResources.Length != 0 ||
            !HasHash(pixelPrograms[0].UsedResources, PixelUsedResourcesHash))
        {
            return false;
        }

        vertexSource = VertexSource;
        pixelSource = PixelSource;

        return true;
    }

    private static bool MatchesProgram(NativeProgram program, NativeShaderStage stage, string codeHash)
    {
        return program.Stage == stage && HasHash(program.Code, codeHash) &&
               HasHash(program.RootLayout, NativeRootLayoutHash);
    }

    private static bool HasHash(ReadOnlySpan<byte> bytes, string expected)
    {
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        _ = SHA256.HashData(bytes, digest);

        return Convert.ToHexString(digest) == expected;
    }
}
