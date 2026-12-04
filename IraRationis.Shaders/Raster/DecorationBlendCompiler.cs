/*
 * @file DecorationBlendCompiler.cs
 * @description Lowers the verified two-target decoration blend shader.
 * @author Damon William
 * @date 2026-12-02
 */

using System.Buffers.Binary;

namespace IraRationis.Shaders.Raster;

public static class DecorationBlendCompiler
{
    public const string VertexHash = DecorationAtlasCompiler.VertexHash;
    public const string PixelHash = "EABE3F77918002BDB698FD1529F3D3D30C16334491A7C59656DD3FD521EFA1B4";
    public const int ConstantBytes = DecorationAtlasCompiler.ConstantBytes;
    public const int MaterialBytes = DecorationAtlasCompiler.MaterialBytes;
    public const int DescriptorCount = DecorationAtlasCompiler.DescriptorCount;
    public const int UploadBytes = DecorationAtlasCompiler.UploadBytes;
    public const int LayerDescriptorStart = 2;
    public const int MaximumLayers = DescriptorCount - LayerDescriptorStart;
    public const int SecondaryBaseDescriptor = 1;
    public const int PrimaryTextureOffset = 0x00;
    public const int SecondaryTextureOffset = 0x20;
    public const int LayerSamplerOffset = 0x58;

    private const int MaterialCountOffset = 0x00;
    private const int BaseExtentOffset = 0x10;
    private const int BaseColorOffset = 0x20;
    private const int BaseSecondaryOffset = 0x40;
    private const int MaterialBeginOffset = 0x78;
    private const int MaterialEndOffset = 0x7C;
    private const int PassFlagsOffset = 0x80;
    private const int MaterialFlagsOffset = 0x50;
    private const int PrimaryOpacityOffset = 0xAC;
    private const int SaturationOffset = 0xBC;
    private const int ProjectionRowXOffset = 0xA0;
    private const int ProjectionRowYOffset = 0xB0;
    private const int ProjectionDenominatorOffset = 0xC0;
    private const int FirstEdgeOffset = 0xD0;
    private const int EdgeWordCount = 16;
    private const int PrimaryPaletteMiddleOffset = 0x64;
    private const uint PrimaryPaletteAlphaMask = 0xFF000000;
    private const uint MirrorX = 0x00000400;
    private const uint MirrorY = 0x00000800;
    private const uint SecondaryPackedColor = 0x00400000;
    // EABE3F77 writes targets 0 and 2 only. The normal source selector is
    // not read by this native pixel program; keep it in the material record.
    private const uint InactiveNormalTextureFlag = 0x00200000;
    // This tag is present in the authored case and is never read by this pixel program.
    private const uint UnusedMaterialTag = 0x01000000;
    private const uint KnownMaterialFlags = MirrorX | MirrorY | SecondaryPackedColor |
                                            InactiveNormalTextureFlag | UnusedMaterialTag;
    private const uint DependentMaskLayer = 4;
    private const int UploadHeaderBytes = 16;

    public const string PixelSource = DecorationGeometryCompiler.Source + """
                                                                          Texture2D<float4> Inputs[16] : register(t0);
                                                                          SamplerState Filters[16] : register(s0);
                                                                          cbuffer BlendData : register(b0) { uint4 Header; uint4 Records[285]; };

                                                                          struct Output
                                                                          {
                                                                              float4 Primary : SV_Target0;
                                                                              float4 Secondary : SV_Target2;
                                                                          };

                                                                          uint Word(uint layer, uint offset)
                                                                          {
                                                                              uint word = offset >> 2;
                                                                              return Records[layer * 19 + (word >> 2)][word & 3];
                                                                          }

                                                                          float Scalar(uint layer, uint offset) { return asfloat(Word(layer, offset)); }

                                                                          float4 Unpack(uint packed)
                                                                          {
                                                                              return float4(packed & 255u, (packed >> 8) & 255u, (packed >> 16) & 255u, packed >> 24) *
                                                                                  (1.0f / 255.0f);
                                                                          }

                                                                          float LegacyMultiply(float left, float right)
                                                                          {
                                                                              return left == 0.0f || right == 0.0f ? 0.0f : left * right;
                                                                          }

                                                                          float3 Scale(float3 rgb, float value)
                                                                          {
                                                                              return float3(LegacyMultiply(rgb.r, value), LegacyMultiply(rgb.g, value), LegacyMultiply(rgb.b, value));
                                                                          }

                                                                          float3 Palette(uint layer, uint offset, float green, float3 middle)
                                                                          {
                                                                              bool lower = green < 0.5f;
                                                                              float3 start = lower ? Unpack(Word(layer, offset)).rgb : middle;
                                                                              float3 end = lower ? middle : Unpack(Word(layer, offset + 8)).rgb;
                                                                              float progress = lower ? 2.0f * green : 2.0f * (green - 0.5f);
                                                                              return mad(end - start, progress, start);
                                                                          }

                                                                          float3 BlendPalette(uint layer, uint offset, float green, float factor, float3 color)
                                                                          {
                                                                              float4 middle = Unpack(Word(layer, offset + 4));
                                                                              if (middle.a != 0.0f)
                                                                              {
                                                                                  float weight = LegacyMultiply(middle.a, factor);
                                                                                  color = mad(Palette(layer, offset, green, middle.rgb), weight, Scale(color, 1.0f - weight));
                                                                              }

                                                                              return color;
                                                                          }

                                                                          float2 Project(uint layer, float2 uv)
                                                                          {
                                                                              uint flags = Word(layer, 0x50);
                                                                              if ((flags & 0x400u) != 0u)
                                                                              {
                                                                                  uv.x = 0.5f - abs(uv.x - 0.5f);
                                                                              }
                                                                              if ((flags & 0x800u) != 0u)
                                                                              {
                                                                                  uv.y = 0.5f - abs(uv.y - 0.5f);
                                                                              }

                                                                              return float2(mad(Scalar(layer, 0xA4), uv.y, mad(Scalar(layer, 0xA0), uv.x, Scalar(layer, 0xA8))),
                                                                                  mad(Scalar(layer, 0xB4), uv.y, mad(Scalar(layer, 0xB0), uv.x, Scalar(layer, 0xB8))));
                                                                          }

                                                                          float Coverage(uint layer, float2 uv)
                                                                          {
                                                                              float coverage = min(1.0f, Scalar(layer, 0xAC));
                                                                              [unroll] for (uint edge = 0; edge < 4; ++edge)
                                                                              {
                                                                                  uint start = 0xD0 + edge * 16;
                                                                                  float2 a = float2(Scalar(layer, start), Scalar(layer, start + 4));
                                                                                  float2 b = float2(Scalar(layer, start + 8), Scalar(layer, start + 12));
                                                                                  float cross = mad(uv.x - a.x, b.y - a.y, -LegacyMultiply(uv.y - a.y, b.x - a.x));
                                                                                  if (cross < 0.0f)
                                                                                  {
                                                                                      coverage = 0.0f;
                                                                                  }
                                                                              }

                                                                              return coverage;
                                                                          }

                                                                          float HalfTowardZero(float value)
                                                                          {
                                                                              uint nearest = f32tof16(value);
                                                                              if (abs(f16tof32(nearest)) > abs(value))
                                                                              {
                                                                                  --nearest;
                                                                              }
                                                                              return f16tof32(nearest);
                                                                          }

                                                                          float4 PackExport(float4 color)
                                                                          {
                                                                              return float4(HalfTowardZero(color.r), HalfTowardZero(color.g),
                                                                                  HalfTowardZero(color.b), HalfTowardZero(color.a));
                                                                          }

                                                                          Output main(float4 position : SV_Position, float2 uv : TEXCOORD0)
                                                                          {
                                                                              float4 secondary = 0;
                                                                              float4 primary = 0;

                                                                              [loop] for (uint layer = 0; layer < Header.x; ++layer)
                                                                              {
                                                                                  const uint primaryTextureOffset = 0x00;
                                                                                  const uint secondaryTextureOffset = 0x20;
                                                                                  const uint secondaryPackedOffset = 0x24;
                                                                                  const uint secondaryPackedFlag = 0x00400000u;
                                                                                  float2 projected = Project(layer, uv);
                                                                                  uint primarySlot = Word(layer, primaryTextureOffset);
                                                                                  float4 texel = Inputs[primarySlot].Sample(Filters[primarySlot], projected);
                                                                                  float4 secondaryValue;
                                                                                  if ((Word(layer, 0x50) & secondaryPackedFlag) != 0u)
                                                                                  {
                                                                                      secondaryValue = Unpack(Word(layer, secondaryPackedOffset));
                                                                                  }
                                                                                  else
                                                                                  {
                                                                                      uint secondarySlot = Word(layer, secondaryTextureOffset);
                                                                                      secondaryValue = Inputs[secondarySlot].Sample(Filters[secondarySlot], projected);
                                                                                  }
                                                                                  float4 middle = Unpack(Word(layer, 0x64));
                                                                                  float3 color = Scale(Palette(layer, 0x60, texel.g, middle.rgb), middle.a);
                                                                                  color = BlendPalette(layer, 0x70, texel.g, texel.r, color);
                                                                                  color = BlendPalette(layer, 0x80, texel.g, texel.b, color);
                                                                                  float saturation = Scalar(layer, 0xBC);
                                                                                  if (saturation != 1.0f)
                                                                                  {
                                                                                      color = AdjustDecorationSaturation(color, saturation);
                                                                                  }

                                                                                  float weight = LegacyMultiply(texel.a, Coverage(layer, uv));
                                                                                  if (layer == 0)
                                                                                  {
                                                                                      primary = float4(Scale(color, weight), weight);
                                                                                      secondary = secondaryValue;
                                                                                  }
                                                                                  else
                                                                                  {
                                                                                      float remainder = 1.0f - weight;
                                                                                      float alpha = mad(remainder, primary.a, weight);
                                                                                      primary = alpha != 0.0f && !isnan(alpha)
                                                                                          ? float4(mad(color, weight, Scale(primary.rgb, remainder)), alpha)
                                                                                          : 0;

                                                                                      secondary = float4(mad(secondaryValue.rgb, weight, Scale(secondary.rgb, remainder)), 1.0f);
                                                                                  }
                                                                              }

                                                                              Output result;
                                                                              result.Primary = PackExport(primary);
                                                                              result.Secondary = PackExport(secondary);
                                                                              return result;
                                                                          }
                                                                          """;

    public static bool TryPack(ReadOnlySpan<byte> constants, ReadOnlySpan<byte> materials, Span<byte> upload,
        out uint layerCount, out uint baseColorIndex, out uint baseSecondaryIndex, out string reason)
    {
        layerCount = 0;
        baseColorIndex = 0;
        baseSecondaryIndex = 0;
        reason = "constant or material extent";

        if (constants.Length != ConstantBytes || materials.Length % MaterialBytes != 0 || upload.Length != UploadBytes)
        {
            return false;
        }

        var count = Word(constants, MaterialCountOffset);
        var begin = Word(constants, MaterialBeginOffset);
        var end = Word(constants, MaterialEndOffset);
        var extent = Word(constants, BaseExtentOffset);

        if (begin != 0 || end is 0 or > MaximumLayers || end > count || count > materials.Length / MaterialBytes ||
            extent == 0 || Word(constants, PassFlagsOffset) != 0)
        {
            reason = "unsupported range or pass flags for packed-secondary decoration blend";

            return false;
        }

        for (var index = 0; index < end; index++)
        {
            var recordOffset = index * MaterialBytes;
            var layer = materials.Slice(recordOffset, MaterialBytes);
            var flags = Word(layer, MaterialFlagsOffset);
            var unsupportedFlags = flags & ~KnownMaterialFlags;
            var opacity = Float(layer, PrimaryOpacityOffset);

            if (unsupportedFlags != 0)
            {
                reason = $"material {index} unsupported flags=0x{unsupportedFlags:X8}; allFlags=0x{flags:X8}";

                return false;
            }

            if (!float.IsFinite(opacity) || opacity < 0 || !float.IsFinite(Float(layer, SaturationOffset)))
            {
                reason = $"material {index} invalid opacity or saturation";

                return false;
            }

            if ((Word(layer, PrimaryPaletteMiddleOffset) & PrimaryPaletteAlphaMask) == 0)
            {
                reason = $"material {index} unsupported primary palette alpha";

                return false;
            }

            if (!Finite(layer, FirstEdgeOffset, EdgeWordCount))
            {
                reason = $"material {index} nonfinite edge data";

                return false;
            }

            if (!Finite(layer, ProjectionRowXOffset, 3) || !Finite(layer, ProjectionRowYOffset, 3) ||
                Float(layer, ProjectionDenominatorOffset) != 0 || Float(layer, ProjectionDenominatorOffset + 4) != 0 ||
                Float(layer, ProjectionDenominatorOffset + 8) != 1)
            {
                reason = $"material {index} unsupported projection";

                return false;
            }

            if (index + 1 < count &&
                (Word(materials, recordOffset + MaterialBytes + MaterialFlagsOffset) & DependentMaskLayer) != 0)
            {
                reason = $"material {index} uses an unsupported following mask";

                return false;
            }
        }

        upload.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(upload, end);
        BinaryPrimitives.WriteUInt32LittleEndian(upload[4..], extent);
        materials[..checked((int)end * MaterialBytes)].CopyTo(upload[UploadHeaderBytes..]);

        layerCount = end;
        baseColorIndex = Word(constants, BaseColorOffset);
        baseSecondaryIndex = Word(constants, BaseSecondaryOffset);
        reason = "";

        return true;
    }

    public static bool NeedsSecondaryTexture(ReadOnlySpan<byte> layer)
    {
        return (Word(layer, MaterialFlagsOffset) & SecondaryPackedColor) == 0;
    }

    private static uint Word(ReadOnlySpan<byte> bytes, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
    }

    private static float Float(ReadOnlySpan<byte> bytes, int offset)
    {
        return BinaryPrimitives.ReadSingleLittleEndian(bytes[offset..]);
    }

    private static bool Finite(ReadOnlySpan<byte> bytes, int offset, int count)
    {
        for (var index = 0; index < count; index++)
        {
            if (!float.IsFinite(Float(bytes, offset + index * sizeof(float))))
            {
                return false;
            }
        }

        return true;
    }
}
