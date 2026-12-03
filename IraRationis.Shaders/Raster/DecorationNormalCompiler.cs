/*
 * @file DecorationNormalCompiler.cs
 * @description Translates the decoration pass that writes color and tangent-space normals.
 * @author Damon William
 * @date 2026-12-02
 */

using System.Buffers.Binary;

namespace IraRationis.Shaders.Raster;

public static class DecorationNormalCompiler
{
    public const string PixelHash = "CD0BFB80B232B13E08039EEC260798A8AADD99C927722D55542B3473B5CA3A4A";
    public const int PrimaryBaseDescriptor = 0;
    public const int NormalBaseDescriptor = 1;
    public const int LayerDescriptorStart = 2;
    public const int DescriptorsPerLayer = 2;
    public const int MaximumLayers =
        (DecorationAtlasCompiler.DescriptorCount - LayerDescriptorStart) / DescriptorsPerLayer;
    public const int NormalTextureIndexOffset = 0x10;
    public const int NormalSamplerIndexOffset = 0x5C;

    private const int RecordCountOffset = 0x00;
    private const int BaseExtentOffset = 0x10;
    private const int BaseColorOffset = 0x20;
    private const int BaseNormalOffset = 0x30;
    private const int BeginOffset = 0x78;
    private const int EndOffset = 0x7C;
    private const int PassFlagsOffset = 0x80;
    private const int FlagsOffset = 0x50;
    private const int GradientOffset = 0x90;
    private const int ProjectionOffset = 0xA0;
    private const int OpacityOffset = 0xAC;
    private const int SaturationOffset = 0xBC;
    private const int DenominatorOffset = 0xC0;
    private const int EdgeOffset = 0xD0;
    private const int NormalTransformXOffset = 0x110;
    private const int NormalTransformYOffset = 0x120;
    private const int HeaderBytes = 16;
    private const uint FollowingMask = 0x00000004;
    private const uint PeriodicProjection = 0x00000020;
    private const uint TexturedNormal = 0x00200000;
    private const uint Gradient = 0x02000000;
    private const uint Dither = 0x20000000;
    private const uint ProjectionAlreadyApplied = 0x40000000;

    public const string PixelSource = DecorationGeometryCompiler.Source + """
                                                                          #ifdef IRX_DECORATION_FAMILY
                                                                          Texture2D<float4> Inputs[32] : register(t0);
                                                                          SamplerState Filters[32] : register(s0);
                                                                          ByteAddressBuffer MaterialData : register(t32);
                                                                          #else
                                                                          Texture2D<float4> Inputs[16] : register(t0);
                                                                          SamplerState Filters[16] : register(s0);
                                                                          ByteAddressBuffer MaterialData : register(t16);
                                                                          #endif

                                                                          #if defined(IRX_DECORATION_PACKED_CHANNELS) && !defined(IRX_DECORATION_FAMILY)
                                                                          #define IRX_DECORATION_OUTPUTS 21
                                                                          #endif

                                                                          static const uint HeaderBytes = 16;
                                                                          static const uint MaterialBytes = 304;
                                                                          static const uint FirstLayerDescriptor = 2;
                                                                          static const uint LayerDescriptorStride = 2;
                                                                          static const uint PrimaryBase = 0;
                                                                          static const uint NormalBase = 1;
                                                                          static const uint LayerNormalDescriptor = 1;
                                                                          static const uint FlagsOffset = 0x50u;
                                                                          static const uint NormalColorOffset = 0x14u;
                                                                          static const uint PrimaryColorOffset = 0x04u;
                                                                          static const uint PrimaryTextureOffset = 0x00u;
                                                                          static const uint PrimaryPaletteOffset = 0x60u;
                                                                          static const uint RedPaletteOffset = 0x70u;
                                                                          static const uint BluePaletteOffset = 0x80u;
                                                                          static const uint GradientOffset = 0x90u;
                                                                          static const uint ProjectionRowX = 0xA0u;
                                                                          static const uint ProjectionRowY = 0xB0u;
                                                                          static const uint ProjectionDenominator = 0xC0u;
                                                                          static const uint OpacityOffset = 0xACu;
                                                                          static const uint SaturationOffset = 0xBCu;
                                                                          static const uint FirstEdgeOffset = 0xD0u;
                                                                          static const uint EdgeStrideBytes = 16;
                                                                          static const uint NormalTransformX = 0x110u;
                                                                          static const uint NormalTransformY = 0x120u;
                                                                          static const uint PeriodicProjectionFlag = 0x20u;
                                                                          static const uint MirrorUFlag = 0x400u;
                                                                          static const uint MirrorVFlag = 0x800u;
                                                                          static const uint ConstantColorFlag = 0x00100000u;
                                                                          static const uint NormalSourceFlag = 0x00200000u;
                                                                          static const uint GradientFlag = 0x02000000u;
                                                                          static const uint MultiplyFlag = 0x04000000u;
                                                                          static const uint ScreenFlag = 0x08000000u;
                                                                          static const uint OverlayFlag = 0x10000000u;
                                                                          static const uint ProjectionAlreadyAppliedFlag = 0x40000000u;
                                                                          static const uint UnpremultiplyFlag = 8u;
                                                                          static const float MinimumAlphaDivisor = 0.0001f;
                                                                          static const float GradientLengthSquaredMinimum = 0.0001f;

                                                                          struct Output
                                                                          {
                                                                              float4 Color : SV_Target0;
                                                                          #ifdef IRX_DECORATION_OUTPUTS
                                                                          #if (IRX_DECORATION_OUTPUTS & 2)
                                                                              float4 Normal : SV_Target1;
                                                                          #endif
                                                                          #if (IRX_DECORATION_OUTPUTS & 4)
                                                                              float4 Second : SV_Target2;
                                                                          #endif
                                                                          #if (IRX_DECORATION_OUTPUTS & 8)
                                                                              float4 Third : SV_Target3;
                                                                          #endif
                                                                          #if (IRX_DECORATION_OUTPUTS & 16)
                                                                              float4 Fourth : SV_Target4;
                                                                          #endif
                                                                          #else
                                                                              float4 Normal : SV_Target1;
                                                                          #endif
                                                                          };

                                                                          uint Word(uint layer, uint byteOffset)
                                                                          {
                                                                              uint materialByteOffset = HeaderBytes + layer * MaterialBytes + byteOffset;
                                                                              return MaterialData.Load(materialByteOffset);
                                                                          }

                                                                          float Scalar(uint layer, uint offset)
                                                                          {
                                                                              return asfloat(Word(layer, offset));
                                                                          }

                                                                          float4 UnpackBytes(uint packed)
                                                                          {
                                                                              return float4(packed & 255u, (packed >> 8) & 255u, (packed >> 16) & 255u, packed >> 24);
                                                                          }

                                                                          float4 UnpackColor(uint packed)
                                                                          {
                                                                              return UnpackBytes(packed) * (1.0f / 255.0f);
                                                                          }

                                                                          float LegacyMultiply(float left, float right)
                                                                          {
                                                                              uint active = uint(left != 0.0f) & uint(right != 0.0f);
                                                                              return asfloat(asuint(left * right) & (0u - active));
                                                                          }

                                                                          float3 Scale(float3 value, float factor)
                                                                          {
                                                                              uint3 active = uint3(value != 0.0f) & uint(factor != 0.0f);
                                                                              return asfloat(asuint(value * factor) & (0u - active));
                                                                          }

                                                                          float2 Project(uint layer, uint flags, float2 uv)
                                                                          {
                                                                              if ((flags & MirrorUFlag) != 0u)
                                                                              {
                                                                                  uv.x = 0.5f - abs(uv.x - 0.5f);
                                                                              }
                                                                              if ((flags & MirrorVFlag) != 0u)
                                                                              {
                                                                                  uv.y = 0.5f - abs(uv.y - 0.5f);
                                                                              }
                                                                              if ((flags & ProjectionAlreadyAppliedFlag) == 0u)
                                                                              {
                                                                                  float2 projected = float2(
                                                                                      mad(Scalar(layer, ProjectionRowX + 4), uv.y,
                                                                                          mad(Scalar(layer, ProjectionRowX), uv.x, Scalar(layer, ProjectionRowX + 8))),
                                                                                      mad(Scalar(layer, ProjectionRowY + 4), uv.y,
                                                                                          mad(Scalar(layer, ProjectionRowY), uv.x, Scalar(layer, ProjectionRowY + 8))));
                                                                          #ifdef IRX_DECORATION_OUTPUTS
                                                                                  float denominator = mad(Scalar(layer, ProjectionDenominator + 4), uv.y,
                                                                                      mad(Scalar(layer, ProjectionDenominator), uv.x, Scalar(layer, ProjectionDenominator + 8)));
                                                                                  float inverse = rcp(denominator);
                                                                                  projected = float2(LegacyMultiply(projected.x, inverse), LegacyMultiply(projected.y, inverse));
                                                                          #endif
                                                                                  uv = projected;
                                                                              }
                                                                              if ((flags & PeriodicProjectionFlag) != 0u)
                                                                              {
                                                                                  float2 period = float2(Scalar(layer, ProjectionRowX), Scalar(layer, ProjectionRowY + 4));
                                                                                  float2 low = uv - period;
                                                                                  float2 high = uv + period;
                                                                                  uv = float2(low.x > 0.0f ? low.x : uv.x, low.y > 0.0f ? low.y : uv.y);
                                                                                  uv = float2(high.x < 1.0f ? high.x : uv.x, high.y < 1.0f ? high.y : uv.y);
                                                                              }
                                                                              return uv;
                                                                          }

                                                                          float Coverage(uint layer, float2 uv)
                                                                          {
                                                                              float coverage = min(Scalar(layer, OpacityOffset), 1.0f);
                                                                              [unroll] for (uint edge = 0; edge < 4; ++edge)
                                                                              {
                                                                                  uint offset = FirstEdgeOffset + edge * EdgeStrideBytes;
                                                                                  float2 from = float2(Scalar(layer, offset), Scalar(layer, offset + 4));
                                                                                  float2 to = float2(Scalar(layer, offset + 8), Scalar(layer, offset + 12));
                                                                                  float2 delta = to - from;
                                                                                  float2 relativeUv = uv - from;
                                                                                  float side = mad(relativeUv.x, delta.y, -LegacyMultiply(relativeUv.y, delta.x));
                                                                                  if (side < 0.0f)
                                                                                  {
                                                                                      coverage = 0.0f;
                                                                                  }
                                                                              }
                                                                              return coverage;
                                                                          }

                                                                          float3 Palette(uint layer, uint offset, float green, float3 middle)
                                                                          {
                                                                              bool lowerHalf = green < 0.5f;
                                                                              float3 first = lowerHalf ? UnpackBytes(Word(layer, offset)).rgb : middle;
                                                                              float3 last = lowerHalf ? middle : UnpackBytes(Word(layer, offset + 8)).rgb;
                                                                              float progress = lowerHalf ? green + green : (green - 0.5f) * 2.0f;
                                                                              return mad(last - first, progress, first) * (1.0f / 255.0f);
                                                                          }

                                                                          void ApplyPalette(uint layer, uint offset, float green, float value, float originalAlpha, inout float4 color)
                                                                          {
                                                                              float4 middle = UnpackBytes(Word(layer, offset + 4));
                                                                              if (middle.a != 0.0f)
                                                                              {
                                                                                  float weight = LegacyMultiply(middle.a * (1.0f / 255.0f), value);
                                                                                  float remainder = mad(-middle.a * (1.0f / 255.0f), value, 1.0f);
                                                                                  color.rgb = mad(color.rgb, remainder, Scale(Palette(layer, offset, green, middle.rgb), weight));
                                                                                  color.a = min(max(color.a, value), originalAlpha);
                                                                              }
                                                                          }

                                                                          float4 PrimaryMaterial(uint layer, uint flags, uint slot, float2 uv)
                                                                          {
                                                                              float4 value = 0;
                                                                              [branch] if ((flags & ConstantColorFlag) != 0u)
                                                                              {
                                                                                  value = UnpackColor(Word(layer, PrimaryColorOffset));
                                                                              }
                                                                              else if ((flags & GradientFlag) != 0u)
                                                                              {
                                                                                  float2 start = float2(Scalar(layer, GradientOffset), Scalar(layer, GradientOffset + 4));
                                                                                  float2 end = float2(Scalar(layer, GradientOffset + 8), Scalar(layer, GradientOffset + 12));
                                                                                  float2 axis = end - start;
                                                                                  float lengthSquared = mad(axis.x, axis.x, LegacyMultiply(axis.y, axis.y));
                                                                                  float amount = 0.0f;
                                                                                  if (lengthSquared > GradientLengthSquaredMinimum)
                                                                                  {
                                                                                      float2 local = uv - start;
                                                                                      amount = saturate(LegacyMultiply(mad(axis.x, local.x, LegacyMultiply(axis.y, local.y)),
                                                                                          rcp(lengthSquared)));
                                                                                  }
                                                                                  float2 distance = float2(LegacyMultiply(amount, axis.x), LegacyMultiply(amount, axis.y));
                                                                                  float ramp = LegacyMultiply(sqrt(mad(distance.x, distance.x, LegacyMultiply(distance.y, distance.y))),
                                                                                      rsqrt(lengthSquared));
                                                                                  float4 first = UnpackBytes(Word(layer, PrimaryPaletteOffset));
                                                                                  float4 last = UnpackBytes(Word(layer, PrimaryPaletteOffset + 4));
                                                                                  value = mad(last - first, ramp, first) * (1.0f / 255.0f);
                                                                                  if (Word(layer, PrimaryTextureOffset) != 0u)
                                                                                  {
                                                                                      value.a = LegacyMultiply(value.a, Inputs[slot].Sample(Filters[slot], uv).a);
                                                                                  }
                                                                              }
                                                                              else
                                                                              {
                                                                                  float4 texel = Inputs[slot].Sample(Filters[slot], uv);
                                                                                  float4 middle = UnpackBytes(Word(layer, PrimaryPaletteOffset + 4));
                                                                                  if (middle.a != 0.0f)
                                                                                  {
                                                                                      value = float4(Scale(Palette(layer, PrimaryPaletteOffset, texel.g, middle.rgb),
                                                                                          middle.a * (1.0f / 255.0f)), texel.a);
                                                                                  }
                                                                                  ApplyPalette(layer, RedPaletteOffset, texel.g, texel.r, texel.a, value);
                                                                                  ApplyPalette(layer, BluePaletteOffset, texel.g, texel.b, texel.a, value);
                                                                                  if (middle.a == 0.0f && (Word(layer, RedPaletteOffset + 4) >> 24) == 0u &&
                                                                                      (Word(layer, BluePaletteOffset + 4) >> 24) == 0u)
                                                                                  {
                                                                                      value = texel;
                                                                                  }
                                                                              }
                                                                              float saturationMultiplier = Scalar(layer, SaturationOffset);
                                                                              if (saturationMultiplier != 1.0f)
                                                                              {
                                                                                  value.rgb = AdjustDecorationSaturation(value.rgb, saturationMultiplier);
                                                                              }
                                                                              return value;
                                                                          }

                                                                          float4 BlendColor(uint flags, float4 baseColor, float3 layer, float coverage)
                                                                          {
                                                                              if ((flags & MultiplyFlag) != 0u)
                                                                              {
                                                                                  layer = float3(LegacyMultiply(layer.r, baseColor.r), LegacyMultiply(layer.g, baseColor.g),
                                                                                      LegacyMultiply(layer.b, baseColor.b));
                                                                              }
                                                                              else if ((flags & ScreenFlag) != 0u)
                                                                              {
                                                                                  layer = mad(1.0f - layer, baseColor.rgb - 1.0f, 1.0f);
                                                                              }
                                                                              else if ((flags & OverlayFlag) != 0u)
                                                                              {
                                                                                  float3 screen = mad(1.0f - layer, 2.0f * (baseColor.rgb - 1.0f), 1.0f);
                                                                                  float3 multiply = layer * (2.0f * baseColor.rgb);
                                                                                  layer = float3(baseColor.r < 0.5f ? multiply.r : screen.r,
                                                                                      baseColor.g < 0.5f ? multiply.g : screen.g, baseColor.b < 0.5f ? multiply.b : screen.b);
                                                                              }
                                                                              float remainder = 1.0f - coverage;
                                                                              float alpha = mad(remainder, baseColor.a, coverage);
                                                                              return alpha != 0.0f && !isnan(alpha) ? float4(mad(layer, coverage, Scale(baseColor.rgb, remainder)), alpha) : 0;
                                                                          }

                                                                          float3 CompositeNormal(float3 baseNormal, float detailX, float detailY, float detailZ, float coverage)
                                                                          {
                                                                              float2 baseXY = mad(baseNormal.xy, 2.0f, -1.0f);
                                                                              float baseZ = baseNormal.z + baseNormal.z;
                                                                              float2 scaledDetail = float2(LegacyMultiply(detailX, coverage), LegacyMultiply(detailY, coverage));
                                                                              detailZ = mad(detailZ, coverage, 1.0f - coverage);
                                                                              float rotatedZ = mad(baseZ, detailZ, mad(baseXY.x, -scaledDetail.x, -LegacyMultiply(baseXY.y, scaledDetail.y)));
                                                                              float inverseBaseZ = rcp(baseZ);
                                                                              float rotatedX = mad(detailX, coverage, LegacyMultiply(LegacyMultiply(rotatedZ, baseXY.x), inverseBaseZ));
                                                                              float rotatedY = mad(detailY, coverage, LegacyMultiply(LegacyMultiply(rotatedZ, baseXY.y), inverseBaseZ));
                                                                              rotatedZ -= detailZ;
                                                                              float lengthSquared = mad(rotatedZ, rotatedZ, mad(rotatedX, rotatedX, LegacyMultiply(rotatedY, rotatedY)));
                                                                              float inverseLength = rsqrt(lengthSquared);
                                                                              return float3(
                                                                                  LegacyMultiply(LegacyMultiply(0.5f, rotatedX), inverseLength) + 0.5f,
                                                                                  LegacyMultiply(LegacyMultiply(0.5f, rotatedY), inverseLength) + 0.5f,
                                                                                  mad(LegacyMultiply(0.5f, rotatedZ), inverseLength, 0.5f));
                                                                          }

                                                                          float3 ReadNormal(uint layer, uint flags, uint slot, float2 uv)
                                                                          {
                                                                              float3 encoded = UnpackColor(Word(layer, NormalColorOffset)).rgb;
                                                                          #ifdef IRX_DECORATION_FAMILY
                                                                              [branch] if ((flags & NormalSourceFlag) == 0u)
                                                                          #else
                                                                              [branch] if ((flags & NormalSourceFlag) != 0u)
                                                                          #endif
                                                                              {
                                                                                  encoded = float3(Inputs[slot].Sample(Filters[slot], uv).rg, 1.0f);
                                                                              }
                                                                              float3 detail = mad(encoded, 2.0f, -1.0f);
                                                                              float detailX = mad(Scalar(layer, NormalTransformX + 4), detail.y,
                                                                                  LegacyMultiply(Scalar(layer, NormalTransformX), detail.x));
                                                                              float detailY = mad(Scalar(layer, NormalTransformY + 4), detail.y,
                                                                                  LegacyMultiply(Scalar(layer, NormalTransformY), detail.x));
                                                                              return float3(detailX, detailY, detail.z);
                                                                          }

                                                                          float4 PackExport(float4 color)
                                                                          {
                                                                              uint4 nearest = f32tof16(color);
                                                                              nearest -= uint4(abs(f16tof32(nearest)) > abs(color));
                                                                              return f16tof32(nearest);
                                                                          }

                                                                          #ifdef IRX_DECORATION_OUTPUTS
                                                                          #ifdef IRX_DECORATION_FAMILY
                                                                          static const uint SecondBase = 2u;
                                                                          static const uint ThirdBase = 3u;
                                                                          static const uint FourthBase = 4u;
                                                                          #else
                                                                          static const uint SecondBase = 1u;
                                                                          static const uint FourthBase = 2u;
                                                                          #endif
                                                                          static const uint NormalTextureOffset = 0x10u;
                                                                          static const uint SecondTextureOffset = 0x20u;
                                                                          static const uint ThirdTextureOffset = 0x30u;
                                                                          static const uint FourthTextureOffset = 0x40u;
                                                                          static const uint PackedSecondFlag = 0x00400000u;
                                                                          static const uint PackedFourthFlag = 0x01000000u;

                                                                          float4 ReadChannel(uint layer, uint flags, uint packedFlag, uint textureOffset, float2 uv)
                                                                          {
                                                                              float4 value = UnpackColor(Word(layer, textureOffset + 4));
                                                                              [branch] if ((flags & packedFlag) == 0u)
                                                                              {
                                                                                  uint slot = Word(layer, textureOffset);
                                                                                  value = Inputs[slot].Sample(Filters[slot], uv);
                                                                              }

                                                                              return value;
                                                                          }

                                                                          float FollowingMaskCoverage(uint maskLayer, float2 uv, float coverage)
                                                                          {
                                                                              float maskOpacity = Scalar(maskLayer, OpacityOffset);
                                                                              [branch] if (maskOpacity != 0.0f)
                                                                              {
                                                                                  uint maskFlags = Word(maskLayer, FlagsOffset);
                                                                                  float2 maskCoord = uv;
                                                                                  if ((maskFlags & ProjectionAlreadyAppliedFlag) == 0u)
                                                                                  {
                                                                                      float2 projected = ProjectDecorationCoordinates(uv,
                                                                                          float3(Scalar(maskLayer, ProjectionRowX), Scalar(maskLayer, ProjectionRowX + 4), Scalar(maskLayer, ProjectionRowX + 8)),
                                                                                          float3(Scalar(maskLayer, ProjectionRowY), Scalar(maskLayer, ProjectionRowY + 4), Scalar(maskLayer, ProjectionRowY + 8)));
                                                                                      maskCoord = DivideDecorationCoordinates(uv, projected,
                                                                                          float3(Scalar(maskLayer, ProjectionDenominator), Scalar(maskLayer, ProjectionDenominator + 4), Scalar(maskLayer, ProjectionDenominator + 8)));
                                                                                  }
                                                                                  uint slot = Word(maskLayer, PrimaryTextureOffset);
                                                                                  float maskAlpha = Inputs[slot].Sample(Filters[slot], maskCoord).a;
                                                                                  if ((maskFlags & 0x80000000u) != 0u)
                                                                                  {
                                                                                      maskAlpha = 1.0f - maskAlpha;
                                                                                  }
                                                                                  coverage = LegacyMultiply(coverage, mad(-(1.0f - maskAlpha), maskOpacity, 1.0f));
                                                                              }
                                                                              return coverage;
                                                                          }

                                                                          Output main(float4 position : SV_Position, float2 uv : TEXCOORD0)
                                                                          {
                                                                              uint4 header = MaterialData.Load4(0);
                                                                              bool readsBase = (header.y & 1u) != 0u;
                                                                              uint maskSlots = header.y >> 1u;
                                                                              float4 color = 0;
                                                                          #if (IRX_DECORATION_OUTPUTS & 2)
                                                                              float3 normal = 0;
                                                                          #endif
                                                                          #if (IRX_DECORATION_OUTPUTS & 4)
                                                                              float4 second = 0;
                                                                          #endif
                                                                          #if (IRX_DECORATION_OUTPUTS & 8)
                                                                              float4 third = 0;
                                                                          #endif
                                                                          #if (IRX_DECORATION_OUTPUTS & 16)
                                                                              float4 fourth = 0;
                                                                          #endif
                                                                              [branch] if (readsBase)
                                                                              {
                                                                                  float2 baseUv = position.xy * rcp(float(header.z));
                                                                                  color = Inputs[PrimaryBase].Sample(Filters[PrimaryBase], baseUv);
                                                                          #if (IRX_DECORATION_OUTPUTS & 2)
                                                                                  normal = Inputs[NormalBase].Sample(Filters[NormalBase], baseUv).rgb;
                                                                          #endif
                                                                          #if (IRX_DECORATION_OUTPUTS & 4)
                                                                                  second = Inputs[SecondBase].Sample(Filters[SecondBase], baseUv);
                                                                          #endif
                                                                          #if (IRX_DECORATION_OUTPUTS & 8)
                                                                                  third = Inputs[ThirdBase].Sample(Filters[ThirdBase], baseUv);
                                                                          #endif
                                                                          #if (IRX_DECORATION_OUTPUTS & 16)
                                                                                  fourth = Inputs[FourthBase].Sample(Filters[FourthBase], baseUv);
                                                                          #endif
                                                                              }
                                                                              [loop] for (uint layer = 0; layer < header.x; ++layer)
                                                                              {
                                                                                  if ((maskSlots & (1u << layer)) != 0u)
                                                                                  {
                                                                                      continue;
                                                                                  }
                                                                                  uint flags = Word(layer, FlagsOffset);
                                                                                  float2 projected = Project(layer, flags, uv);
                                                                                  float4 material = PrimaryMaterial(layer, flags, Word(layer, PrimaryTextureOffset), projected);
                                                                                  float opacity = Coverage(layer, uv);
                                                                                  uint maskLayer = layer + 1u;
                                                                                  if ((maskSlots & (1u << maskLayer)) != 0u)
                                                                                  {
                                                                                      opacity = FollowingMaskCoverage(maskLayer, uv, opacity);
                                                                                  }
                                                                                  float coverage = LegacyMultiply(material.a, opacity);
                                                                          #if (IRX_DECORATION_OUTPUTS & 2)
                                                                                  float3 detail = ReadNormal(layer, flags, Word(layer, NormalTextureOffset), projected);
                                                                          #endif
                                                                          #if (IRX_DECORATION_OUTPUTS & 4)
                                                                                  float4 secondLayer = ReadChannel(layer, flags, PackedSecondFlag, SecondTextureOffset, projected);
                                                                          #endif
                                                                          #if (IRX_DECORATION_OUTPUTS & 8)
                                                                                  float4 thirdLayer = ReadChannel(layer, flags, PackedSecondFlag, ThirdTextureOffset, projected);
                                                                          #endif
                                                                          #if (IRX_DECORATION_OUTPUTS & 16)
                                                                                  float4 fourthLayer = ReadChannel(layer, flags, PackedFourthFlag, FourthTextureOffset, projected);
                                                                          #endif
                                                                                  [branch] if (layer == 0 && !readsBase)
                                                                                  {
                                                                                      color = float4(Scale(material.rgb, coverage), coverage);
                                                                          #if (IRX_DECORATION_OUTPUTS & 2)
                                                                                      float halfCoverage = LegacyMultiply(0.5f, coverage);
                                                                                      normal = float3(LegacyMultiply(halfCoverage, detail.x) + 0.5f,
                                                                                          LegacyMultiply(halfCoverage, detail.y) + 0.5f, mad(detail.z - 1.0f, coverage, 1.0f));
                                                                          #endif
                                                                          #if (IRX_DECORATION_OUTPUTS & 4)
                                                                                      second = secondLayer;
                                                                          #endif
                                                                          #if (IRX_DECORATION_OUTPUTS & 8)
                                                                                      third = thirdLayer;
                                                                          #endif
                                                                          #if (IRX_DECORATION_OUTPUTS & 16)
                                                                                      fourth = fourthLayer;
                                                                          #endif
                                                                                  }
                                                                                  else
                                                                                  {
                                                                                      color = BlendColor(flags, color, material.rgb, coverage);
                                                                          #if (IRX_DECORATION_OUTPUTS & 2)
                                                                                      normal = CompositeNormal(normal, detail.x, detail.y, detail.z, coverage);
                                                                          #endif
                                                                          #if (IRX_DECORATION_OUTPUTS & 28)
                                                                                      float remainder = 1.0f - coverage;
                                                                          #endif
                                                                          #if (IRX_DECORATION_OUTPUTS & 4)
                                                                                      second = float4(mad(secondLayer.rgb, coverage, Scale(second.rgb, remainder)), 1.0f);
                                                                          #endif
                                                                          #if (IRX_DECORATION_OUTPUTS & 8)
                                                                                      third = mad(thirdLayer, coverage,
                                                                                          float4(Scale(third.rgb, remainder), LegacyMultiply(third.a, remainder)));
                                                                          #endif
                                                                          #if (IRX_DECORATION_OUTPUTS & 16)
                                                                                      float green = LegacyMultiply(fourth.g, float(coverage == 0.0f)) +
                                                                                          LegacyMultiply(fourthLayer.g, float(coverage > 0.0f));
                                                                                      fourth = float4(
                                                                                          mad(fourthLayer.r, coverage, LegacyMultiply(fourth.r, remainder)),
                                                                                          green,
                                                                                          mad(fourthLayer.b, coverage, LegacyMultiply(fourth.b, remainder)),
                                                                                          1.0f);
                                                                          #endif
                                                                                  }
                                                                              }
                                                                              if ((header.w & UnpremultiplyFlag) != 0u)
                                                                              {
                                                                                  color.rgb = Scale(color.rgb, rcp(max(MinimumAlphaDivisor, color.a)));
                                                                              }

                                                                              Output result;
                                                                              result.Color = PackExport(color);
                                                                          #if (IRX_DECORATION_OUTPUTS & 2)
                                                                              result.Normal = PackExport(float4(normal, 1.0f));
                                                                          #endif
                                                                          #if (IRX_DECORATION_OUTPUTS & 4)
                                                                              result.Second = PackExport(second);
                                                                          #endif
                                                                          #if (IRX_DECORATION_OUTPUTS & 8)
                                                                              result.Third = PackExport(third);
                                                                          #endif
                                                                          #if (IRX_DECORATION_OUTPUTS & 16)
                                                                              result.Fourth = PackExport(fourth);
                                                                          #endif
                                                                              return result;
                                                                          }
                                                                          #else
                                                                          Output main(float4 position : SV_Position, float2 uv : TEXCOORD0)
                                                                          {
                                                                              uint4 header = MaterialData.Load4(0);
                                                                              float4 color = 0;
                                                                              float3 normal = 0;
                                                                              [branch] if (header.y != 0)
                                                                              {
                                                                                  float2 baseUv = position.xy * rcp(float(header.z));
                                                                                  color = Inputs[PrimaryBase].Sample(Filters[PrimaryBase], baseUv);
                                                                                  normal = Inputs[NormalBase].Sample(Filters[NormalBase], baseUv).rgb;
                                                                              }
                                                                              [loop] for (uint layer = 0; layer < header.x; ++layer)
                                                                              {
                                                                                  uint flags = Word(layer, FlagsOffset);
                                                                                  uint primarySlot = FirstLayerDescriptor + layer * LayerDescriptorStride;
                                                                                  float2 projected = Project(layer, flags, uv);
                                                                                  float4 material = PrimaryMaterial(layer, flags, primarySlot, projected);
                                                                                  float coverage = LegacyMultiply(material.a, Coverage(layer, uv));
                                                                                  float3 detail = ReadNormal(layer, flags, primarySlot + LayerNormalDescriptor, projected);
                                                                                  bool first = layer == 0 && header.y == 0;
                                                                                  [branch] if (first)
                                                                                  {
                                                                                      float halfCoverage = LegacyMultiply(0.5f, coverage);
                                                                                      color = float4(Scale(material.rgb, coverage), coverage);
                                                                                      normal = float3(LegacyMultiply(halfCoverage, detail.x) + 0.5f,
                                                                                          LegacyMultiply(halfCoverage, detail.y) + 0.5f, mad(detail.z - 1.0f, coverage, 1.0f));
                                                                                  }
                                                                                  else
                                                                                  {
                                                                                      color = BlendColor(flags, color, material.rgb, coverage);
                                                                                      normal = CompositeNormal(normal, detail.x, detail.y, detail.z, coverage);
                                                                                  }
                                                                              }
                                                                              if ((header.w & UnpremultiplyFlag) != 0u)
                                                                              {
                                                                                  color.rgb = Scale(color.rgb, rcp(max(MinimumAlphaDivisor, color.a)));
                                                                              }

                                                                              Output result;
                                                                              result.Color = PackExport(color);
                                                                              result.Normal = PackExport(float4(normal, 1.0f));
                                                                              return result;
                                                                          }
                                                                          #endif
                                                                          """;

    public static bool TryPack(ReadOnlySpan<byte> constants, ReadOnlySpan<byte> materials, Span<byte> upload,
        out uint begin, out uint end, out uint baseColorIndex, out uint baseNormalIndex,
        out bool readsBaseColor, out bool readsBaseNormal, out string reason)
    {
        begin = end = baseColorIndex = baseNormalIndex = 0;
        readsBaseColor = readsBaseNormal = false;
        reason = "decoration normal constants or material extent";

        if (constants.Length != DecorationAtlasCompiler.ConstantBytes ||
            materials.Length % DecorationAtlasCompiler.MaterialBytes != 0 ||
            upload.Length != DecorationAtlasCompiler.UploadBytes)
        {
            return false;
        }

        var recordCount = Word(constants, RecordCountOffset);
        var extent = Word(constants, BaseExtentOffset);
        begin = Word(constants, BeginOffset);
        end = Word(constants, EndOffset);

        if (begin > end || end > recordCount || recordCount > materials.Length / DecorationAtlasCompiler.MaterialBytes
            ||
            end - begin > MaximumLayers)
        {
            reason = "decoration normal material range exceeds the retained table or descriptor budget";

            return false;
        }

        readsBaseColor = readsBaseNormal = begin != 0 || begin == end;

        if (readsBaseColor && extent == 0)
        {
            reason = "decoration normal base extent is zero";

            return false;
        }

        for (var index = begin; index < end; index++)
        {
            var offset = (int)index * DecorationAtlasCompiler.MaterialBytes;
            var layer = materials.Slice(offset, DecorationAtlasCompiler.MaterialBytes);

            if (!ValidateMaterialLayer(layer, false))
            {
                reason = $"decoration normal material {index} has unsupported projection, dither, saturation or data";

                return false;
            }

            if (index + 1 < recordCount &&
                (Word(materials, offset + DecorationAtlasCompiler.MaterialBytes + FlagsOffset) & FollowingMask) != 0)
            {
                reason = $"decoration normal material {index} uses a following mask";

                return false;
            }
        }

        var firstByte = (int)begin * DecorationAtlasCompiler.MaterialBytes;
        var byteCount = (int)(end - begin) * DecorationAtlasCompiler.MaterialBytes;

        upload.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(upload, end - begin);
        BinaryPrimitives.WriteUInt32LittleEndian(upload[sizeof(uint)..], readsBaseColor ? 1U : 0U);
        BinaryPrimitives.WriteUInt32LittleEndian(upload[(2 * sizeof(uint))..], extent);
        BinaryPrimitives.WriteUInt32LittleEndian(upload[(3 * sizeof(uint))..], Word(constants, PassFlagsOffset));
        materials.Slice(firstByte, byteCount).CopyTo(upload[HeaderBytes..]);

        baseColorIndex = Word(constants, BaseColorOffset);
        baseNormalIndex = Word(constants, BaseNormalOffset);
        reason = "";

        return true;
    }

    public static bool NeedsPrimaryTexture(ReadOnlySpan<byte> layer)
    {
        return DecorationAtlasCompiler.NeedsTexture(layer);
    }

    public static bool NeedsNormalTexture(ReadOnlySpan<byte> layer)
    {
        return (Word(layer, FlagsOffset) & TexturedNormal) != 0;
    }

    internal static bool ValidateMaterialLayer(ReadOnlySpan<byte> layer, bool packedChannels,
        bool validateNormalTransforms = false)
    {
        var flags = Word(layer, FlagsOffset);
        var opacity = Float(layer, OpacityOffset);
        var projects = (flags & ProjectionAlreadyApplied) == 0;

        if ((flags & Dither) != 0 || !float.IsFinite(opacity) || opacity < 0.0f ||
            !float.IsFinite(Float(layer, SaturationOffset)) || !Finite(layer, EdgeOffset, 16) ||
            ((!packedChannels || validateNormalTransforms) &&
             (!Finite(layer, NormalTransformXOffset, 2) || !Finite(layer, NormalTransformYOffset, 2))) ||
            ((flags & DecorationAtlasCompiler.ConstantColor) == 0 && (flags & Gradient) != 0 &&
             !Finite(layer, GradientOffset, 4)) ||
            (projects && (!Finite(layer, ProjectionOffset, 3) || !Finite(layer, ProjectionOffset + 16, 3))) ||
            ((flags & PeriodicProjection) != 0 &&
             (!float.IsFinite(Float(layer, ProjectionOffset)) ||
              !float.IsFinite(Float(layer, ProjectionOffset + 16 + sizeof(float))))))
        {
            return false;
        }

        if (packedChannels)
        {
            return !projects || Finite(layer, DenominatorOffset, 3);
        }

        return !projects ||
               (Float(layer, DenominatorOffset) == 0.0f && Float(layer, DenominatorOffset + sizeof(float)) == 0.0f &&
                Float(layer, DenominatorOffset + 2 * sizeof(float)) == 1.0f);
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
        for (var component = 0; component < count; component++)
        {
            if (!float.IsFinite(Float(bytes, offset + component * sizeof(float))))
            {
                return false;
            }
        }

        return true;
    }
}
