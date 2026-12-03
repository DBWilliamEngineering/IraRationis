/*
 * @file DecorationAtlasCompiler.cs
 * @description Translates and admits materials for the verified native color atlas.
 * @author Damon William
 * @date 2026-12-03
 *
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using System.Buffers.Binary;

namespace IraRationis.Shaders.Raster;

public static class DecorationAtlasCompiler
{
    public const string VertexHash = "09653D01707F785D014B58B292F487D7C5ACF4F1D1208BAA1AE3FD516E9D9FCB";
    public const string PixelHash = "7701DF719F1FA351C6038DD6D467F46BAF4D5FCBE98F7484739BFEEDEAF8DA59";
    public const int MaterialBytes = 304;
    public const int ConstantBytes = 144;
    public const int DescriptorCount = 16;
    public const int MaximumLayers = DescriptorCount - 1;
    public const int UploadBytes = 16 + MaximumLayers * MaterialBytes;
    public const uint ConstantColor = 0x00100000;
    public const uint PeriodicProjection = 0x00000020;
    public const uint NoProjection = 0x40000000;
    public const uint FollowingMask = 0x00000004;
    public const uint InvertMask = 0x80000000;
    private const uint Gradient = 0x02000000;
    private const uint Mirror = 0xC00;
    private const uint Blend = 0x1C000000;
    private const uint Dither = 0x20000000;
    private const int UploadOptionsOffset = sizeof(uint);
    private const uint ReadBaseBit = 1;
    private const int MaskSlotsShift = 1;
    // Every use of the current-layer flag word in the verified pixel shader is masked.
    private const uint ImplementedLayerEffects =
        ConstantColor | Gradient | NoProjection | Mirror | Blend | PeriodicProjection;
    private const uint NativeLayerEffects = ImplementedLayerEffects | Dither;
    private const int FlagsOffset = 0x50;
    private const int GradientOffset = 0x90;
    private const int ProjectionRowXOffset = 0xA0;
    private const int ProjectionRowYOffset = 0xB0;
    private const int ProjectionDenominatorOffset = 0xC0;
    private const int OpacityOffset = 0xAC;
    private const int SaturationOffset = 0xBC;
    private const int EdgeOffset = 0xD0;
    private const int EdgeComponentCount = 16;

    // Native VS: x = vertex & 2; y = (vertex << 1) & 2; pos = (2x-1, 1-2y, .1, 1).
    public const string VertexSource = """
                                       struct Output { float4 Position : SV_Position; float2 UV : TEXCOORD0; };
                                       Output main(uint id : SV_VertexID)
                                       {
                                           Output o;
                                           o.UV = float2(id & 2u, (id << 1u) & 2u);
                                           o.Position = float4(o.UV.x * 2.0f - 1.0f, 1.0f - o.UV.y * 2.0f, 0.1f, 1.0f);
                                           return o;
                                       }
                                       """;

    public const string PixelSource = DecorationGeometryCompiler.Source + """
                                                                          Texture2D<float4> Inputs[16] : register(t0);
                                                                          SamplerState Filters[16] : register(s0);
                                                                          struct AtlasConstants { uint4 Header; uint4 Records[285]; };
                                                                          ConstantBuffer<AtlasConstants> AtlasData : register(b0);

                                                                          static const uint MaterialFlagsOffset = 0x50;
                                                                          static const uint ProjectionXOffset = 0xA0;
                                                                          static const uint ProjectionYOffset = 0xB0;
                                                                          static const uint ProjectionDenominatorOffset = 0xC0;
                                                                          static const uint MaterialOpacityOffset = 0xAC;
                                                                          static const uint MaterialSaturationOffset = 0xBC;
                                                                          static const uint BypassProjection = 0x40000000u;
                                                                          static const uint InvertMaskAlpha = 0x80000000u;

                                                                          uint ReadMaterialWord(uint layerIndex, uint byteOffset)
                                                                          {
                                                                              const uint vectorsPerMaterial = 19;
                                                                              uint wordIndex = byteOffset >> 2;
                                                                              uint4 words = AtlasData.Records[layerIndex * vectorsPerMaterial + (wordIndex >> 2)];
                                                                              return words[wordIndex & 3u];
                                                                          }
                                                                          float ReadMaterialScalar(uint layerIndex, uint byteOffset)
                                                                          {
                                                                              return asfloat(ReadMaterialWord(layerIndex, byteOffset));
                                                                          }
                                                                          float4 UnpackColor(uint packed)
                                                                          {
                                                                              return float4(packed & 255, (packed >> 8) & 255, (packed >> 16) & 255, packed >> 24);
                                                                          }
                                                                          float4 Color(uint packed) { return UnpackColor(packed) * (1.0f / 255.0f); }
                                                                          float LegacyMul(float a,float b) { return a == 0.0f || b == 0.0f ? 0.0f : a*b; }
                                                                          float3 LegacyMul3(float3 a,float b) { return float3(LegacyMul(a.x,b),LegacyMul(a.y,b),LegacyMul(a.z,b)); }
                                                                          float3 ProjectionRow(uint layer, uint offset)
                                                                          {
                                                                              return float3(ReadMaterialScalar(layer, offset), ReadMaterialScalar(layer, offset + 4), ReadMaterialScalar(layer, offset + 8));
                                                                          }
                                                                          float3 Palette(uint layer, uint offset, float green, float3 middle)
                                                                          {
                                                                              float3 bytes = green < 0.5f
                                                                                  ? lerp(UnpackColor(ReadMaterialWord(layer, offset)).rgb, middle, green * 2.0f)
                                                                                  : lerp(middle, UnpackColor(ReadMaterialWord(layer, offset + 8)).rgb, (green - 0.5f) * 2.0f);
                                                                              return bytes * (1.0f / 255.0f);
                                                                          }
                                                                          float4 ApplySecondaryPalette(uint layer, uint offset, float4 texel, float channel,
                                                                              float4 middle, float4 material)
                                                                          {
                                                                              float midpointAlpha = middle.a * (1.0f / 255.0f);
                                                                              float weight = LegacyMul(midpointAlpha, channel);
                                                                              float3 color = Palette(layer, offset, texel.g, middle.rgb);
                                                                              material.rgb = mad(material.rgb, mad(-midpointAlpha, channel, 1.0f), LegacyMul3(color, weight));
                                                                              material.a = min(max(material.a, channel), texel.a);
                                                                              return material;
                                                                          }
                                                                          float HalfRtz(float value)
                                                                          {
                                                                              uint bits = asuint(value), sign = (bits >> 16) & 0x8000u;
                                                                              uint exponent = (bits >> 23) & 255u, mantissa = bits & 0x7fffffu;
                                                                              uint h = sign;
                                                                              if (exponent == 255u) h |= 0x7c00u | (mantissa == 0u ? 0u : ((mantissa >> 13) | 0x0200u));
                                                                              else if (exponent >= 143u) h |= 0x7bffu;
                                                                              else if (exponent >= 113u) h |= ((exponent - 112u) << 10) | (mantissa >> 13);
                                                                              else if (exponent >= 103u) h |= (mantissa | 0x800000u) >> (126u - exponent);
                                                                              return f16tof32(h);
                                                                          }
                                                                          float4 main(float4 position : SV_Position, float2 uv : TEXCOORD0) : SV_Target0
                                                                          {
                                                                              // Native first material at index zero replaces the base sample unconditionally.
                                                                              float4 accum = 0;
                                                                              bool readsBase = (AtlasData.Header.y & 1u) != 0;
                                                                              uint maskSlots = AtlasData.Header.y >> 1u;
                                                                              [branch] if (readsBase) accum = Inputs[0].Sample(Filters[0], position.xy / float(AtlasData.Header.z));
                                                                              [loop] for (uint layerIndex = 0; layerIndex < AtlasData.Header.x; ++layerIndex)
                                                                              {
                                                                                  if ((maskSlots & (1u << layerIndex)) != 0)
                                                                                      continue;

                                                                                  uint flags = ReadMaterialWord(layerIndex, MaterialFlagsOffset);
                                                                                  uint maskLayer = layerIndex + 1;
                                                                                  bool hasMask = (maskSlots & (1u << maskLayer)) != 0;
                                                                                  float2 coord = uv;
                                                                                  if ((flags & 0x400) != 0) coord.x = 0.5f - abs(coord.x - 0.5f);
                                                                                  if ((flags & 0x800) != 0) coord.y = 0.5f - abs(coord.y - 0.5f);
                                                                                  if ((flags & BypassProjection) == 0)
                                                                                  {
                                                                                      float2 projected = ProjectDecorationCoordinates(coord,
                                                                                          ProjectionRow(layerIndex, ProjectionXOffset), ProjectionRow(layerIndex, ProjectionYOffset));
                                                                                      coord = DivideDecorationCoordinates(coord, projected,
                                                                                          ProjectionRow(layerIndex, ProjectionDenominatorOffset));
                                                                                  }
                                                                                  if ((flags & 0x20) != 0)
                                                                                  {
                                                                                      float2 period = float2(ReadMaterialScalar(layerIndex, ProjectionXOffset),
                                                                                          ReadMaterialScalar(layerIndex, ProjectionYOffset + 4));
                                                                                      coord = ApplyDecorationPeriod(coord, period);
                                                                                  }
                                                                                  float opacity = min(ReadMaterialScalar(layerIndex, MaterialOpacityOffset), 1.0f);
                                                                                  [unroll] for (uint edge = 0; edge < 4; ++edge)
                                                                                  {
                                                                                      uint edgeOffset = 0xD0 + edge * 16;
                                                                                      float2 edgeStart = float2(ReadMaterialScalar(layerIndex, edgeOffset),
                                                                                          ReadMaterialScalar(layerIndex, edgeOffset + 4));
                                                                                      float2 edgeEnd = float2(ReadMaterialScalar(layerIndex, edgeOffset + 8),
                                                                                          ReadMaterialScalar(layerIndex, edgeOffset + 12));
                                                                                      float2 relative = uv - edgeStart;
                                                                                      float2 direction = edgeEnd - edgeStart;
                                                                                      if (mad(relative.x, direction.y, -LegacyMul(relative.y, direction.x)) < 0)
                                                                                          opacity = 0;
                                                                                  }
                                                                                  [branch] if (hasMask)
                                                                                  {
                                                                                      float maskOpacity = ReadMaterialScalar(maskLayer, MaterialOpacityOffset);
                                                                                      [branch] if (maskOpacity != 0.0f)
                                                                                      {
                                                                                          uint maskFlags = ReadMaterialWord(maskLayer, MaterialFlagsOffset);
                                                                                          float2 maskCoord = uv;
                                                                                          if ((maskFlags & BypassProjection) == 0)
                                                                                          {
                                                                                              float2 projectedMask = ProjectDecorationCoordinates(uv,
                                                                                                  ProjectionRow(maskLayer, ProjectionXOffset), ProjectionRow(maskLayer, ProjectionYOffset));
                                                                                              maskCoord = DivideDecorationCoordinates(uv, projectedMask,
                                                                                                  ProjectionRow(maskLayer, ProjectionDenominatorOffset));
                                                                                          }
                                                                                          float maskAlpha = Inputs[maskLayer + 1].Sample(Filters[maskLayer + 1], maskCoord).a;
                                                                                          if ((maskFlags & InvertMaskAlpha) != 0)
                                                                                              maskAlpha = 1.0f - maskAlpha;
                                                                                          opacity = LegacyMul(opacity, mad(-(1.0f - maskAlpha), maskOpacity, 1.0f));
                                                                                      }
                                                                                  }
                                                                                  float4 material;
                                                                                  [branch] if ((flags & 0x100000) != 0)
                                                                                  {
                                                                                      material = Color(ReadMaterialWord(layerIndex,4));
                                                                                  }
                                                                                  else if ((flags & 0x2000000) != 0)
                                                                                  {
                                                                                      float2 start = float2(ReadMaterialScalar(layerIndex, 0x90), ReadMaterialScalar(layerIndex, 0x94));
                                                                                      float2 direction = float2(ReadMaterialScalar(layerIndex, 0x98),
                                                                                          ReadMaterialScalar(layerIndex, 0x9C)) - start;
                                                                                      float lengthSquared = dot(direction, direction);
                                                                                      float progress = lengthSquared <= 0.0001f ? 0 : saturate(dot(coord - start, direction) / lengthSquared);
                                                                                      // Preserve the native distance/length expression for nondegenerate gradients.
                                                                                      float factor = lengthSquared > 0 ? length(progress * direction) * rsqrt(lengthSquared) : 0;
                                                                                      material = lerp(Color(ReadMaterialWord(layerIndex, 0x60)),
                                                                                          Color(ReadMaterialWord(layerIndex, 0x64)), factor);
                                                                                      if (ReadMaterialWord(layerIndex, 0) != 0)
                                                                                          material.a = LegacyMul(material.a, Inputs[layerIndex + 1].Sample(Filters[layerIndex + 1], coord).a);
                                                                                  }
                                                                                  else
                                                                                  {
                                                                                      float4 texel = Inputs[layerIndex+1].Sample(Filters[layerIndex+1],coord);
                                                                                      float4 paletteMaterial = 0.0f;
                                                                                      float4 primaryMiddle = UnpackColor(ReadMaterialWord(layerIndex, 0x64));
                                                                                      float4 redMiddle = UnpackColor(ReadMaterialWord(layerIndex, 0x74));
                                                                                      float4 blueMiddle = UnpackColor(ReadMaterialWord(layerIndex, 0x84));
                                                                                      if (primaryMiddle.a != 0.0f)
                                                                                      {
                                                                                          paletteMaterial = float4(LegacyMul3(Palette(layerIndex, 0x60, texel.g, primaryMiddle.rgb),
                                                                                              primaryMiddle.a * (1.0f / 255.0f)), texel.a);
                                                                                      }
                                                                                      if (redMiddle.a != 0.0f)
                                                                                          paletteMaterial = ApplySecondaryPalette(layerIndex, 0x70, texel, texel.r, redMiddle, paletteMaterial);

                                                                                      if (blueMiddle.a != 0.0f)
                                                                                          paletteMaterial = ApplySecondaryPalette(layerIndex, 0x80, texel, texel.b, blueMiddle, paletteMaterial);

                                                                                      material = max(primaryMiddle.a, max(redMiddle.a, blueMiddle.a)) != 0.0f ? paletteMaterial : texel;
                                                                                  }
                                                                                  float saturationMultiplier = ReadMaterialScalar(layerIndex, MaterialSaturationOffset);
                                                                                  if (saturationMultiplier != 1.0f)
                                                                                      material.rgb = AdjustDecorationSaturation(material.rgb, saturationMultiplier);
                                                                                  float alpha = LegacyMul(material.a,opacity);
                                                                                  if (layerIndex == 0 && !readsBase)
                                                                                  {
                                                                                      accum = float4(LegacyMul3(material.rgb,alpha), alpha);
                                                                                  }
                                                                                  else
                                                                                  {
                                                                                      float3 rgb = material.rgb;
                                                                                      if ((flags & 0x4000000) != 0) rgb *= accum.rgb;
                                                                                      else if ((flags & 0x8000000) != 0) rgb = 1-(1-rgb)*(1-accum.rgb);
                                                                                      else if ((flags & 0x10000000) != 0)
                                                                                      {
                                                                                          rgb = float3(accum.r < 0.5 ? 2*accum.r*rgb.r : 1-2*(1-accum.r)*(1-rgb.r),
                                                                                                       accum.g < 0.5 ? 2*accum.g*rgb.g : 1-2*(1-accum.g)*(1-rgb.g),
                                                                                                       accum.b < 0.5 ? 2*accum.b*rgb.b : 1-2*(1-accum.b)*(1-rgb.b));
                                                                                      }
                                                                                      float combinedAlpha = mad(1.0f - alpha, accum.a, alpha);
                                                                                      accum = combinedAlpha == 0 || isnan(combinedAlpha) ? 0 :
                                                                                          float4(mad(rgb, alpha, LegacyMul3(accum.rgb, 1.0f - alpha)), combinedAlpha);
                                                                                  }
                                                                              }
                                                                              if ((AtlasData.Header.w & 8) != 0) accum.rgb = LegacyMul3(accum.rgb,rcp(max(0.0001f,accum.a)));
                                                                              return float4(HalfRtz(accum.r),HalfRtz(accum.g),HalfRtz(accum.b),HalfRtz(accum.a));
                                                                          }
                                                                          """;

    public static bool TryPack(ReadOnlySpan<byte> constants, ReadOnlySpan<byte> materials, Span<byte> upload,
        out uint begin, out uint end, out uint baseIndex, out bool readsBase, out string reason)
    {
        begin = end = baseIndex = 0;
        readsBase = false;
        reason = "constant or material extent";

        if (constants.Length != ConstantBytes || materials.Length % MaterialBytes != 0 || upload.Length != UploadBytes)
        {
            return false;
        }

        var count = Word(constants, 0);
        begin = Word(constants, 0x78);
        end = Word(constants, 0x7C);
        baseIndex = Word(constants, 0x20);
        var extent = Word(constants, 0x10);

        if (count > materials.Length / MaterialBytes || begin > end || end > count || end - begin > MaximumLayers)
        {
            reason = "material range outside retained buffer or layer budget";

            return false;
        }

        readsBase = begin != 0 || end == 0;

        if (readsBase && extent == 0)
        {
            reason = "base atlas extent is zero";

            return false;
        }

        var retainedEnd = end;
        var maskSlots = 0U;

        for (var index = begin; index < end; index++)
        {
            var layer = materials.Slice(checked((int)index * MaterialBytes), MaterialBytes);
            var refusal = FindLayerRefusal(layer);

            if (refusal != null)
            {
                reason = $"material {index} {refusal}";

                return false;
            }

            // The native loop consumes an immediately following mask even outside its selected range.
            if (index + 1 >= count)
            {
                continue;
            }

            var maskIndex = index + 1;
            var maskLayer = materials.Slice(checked((int)maskIndex * MaterialBytes), MaterialBytes);
            var maskFlags = Word(maskLayer, FlagsOffset);

            if ((maskFlags & FollowingMask) == 0)
            {
                continue;
            }

            retainedEnd = Math.Max(retainedEnd, maskIndex + 1);

            if (retainedEnd - begin > MaximumLayers)
            {
                reason = $"material {index} needs mask {maskIndex} beyond the retained layer budget";

                return false;
            }

            var maskOpacity = Float(maskLayer, OpacityOffset);

            if (!float.IsFinite(maskOpacity) ||
                (maskOpacity != 0.0f && (maskFlags & NoProjection) == 0 && !HasFiniteProjection(maskLayer)))
            {
                reason = $"material {index} has invalid opacity or projection in mask {maskIndex}";

                return false;
            }

            maskSlots |= 1U << (int)(maskIndex - begin);
            index = maskIndex;
        }

        upload.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(upload, end - begin);
        BinaryPrimitives.WriteUInt32LittleEndian(upload[UploadOptionsOffset..],
            (readsBase ? ReadBaseBit : 0) | (maskSlots << MaskSlotsShift));
        BinaryPrimitives.WriteUInt32LittleEndian(upload[8..], extent);
        BinaryPrimitives.WriteUInt32LittleEndian(upload[12..], Word(constants, 0x80));
        materials.Slice(checked((int)begin * MaterialBytes), checked((int)(retainedEnd - begin) * MaterialBytes))
            .CopyTo(upload[16..]);
        reason = "";

        return true;
    }

    public static bool NeedsTexture(ReadOnlySpan<byte> layer)
    {
        var flags = Word(layer, FlagsOffset);

        return (flags & ConstantColor) == 0 && ((flags & Gradient) == 0 || Word(layer, 0) != 0);
    }

    public static int GetRetainedLayerCount(ReadOnlySpan<byte> upload)
    {
        var activeCount = (int)Word(upload, 0);
        var trailingMask = IsUploadedMask(upload, activeCount);

        return activeCount + (trailingMask ? 1 : 0);
    }

    public static bool NeedsUploadedTexture(ReadOnlySpan<byte> upload, int index, ReadOnlySpan<byte> layer)
    {
        return IsUploadedMask(upload, index) ? Float(layer, OpacityOffset) != 0.0f : NeedsTexture(layer);
    }

    public static bool IsUploadedMask(ReadOnlySpan<byte> upload, int index)
    {
        var maskSlots = Word(upload, UploadOptionsOffset) >> MaskSlotsShift;

        return (maskSlots & (1U << index)) != 0;
    }

    private static string? FindLayerRefusal(ReadOnlySpan<byte> layer)
    {
        var effects = Word(layer, FlagsOffset) & NativeLayerEffects;
        var unsupported = effects & ~ImplementedLayerEffects;

        if (unsupported != 0)
        {
            return $"uses unimplemented native effects 0x{unsupported:X8}";
        }

        var opacity = Float(layer, OpacityOffset);

        if (!float.IsFinite(opacity) || opacity < 0.0f || !Finite(layer, EdgeOffset, EdgeComponentCount))
        {
            return "has invalid opacity or edge coefficients";
        }

        if (!float.IsFinite(Float(layer, SaturationOffset)))
        {
            return "has a non-finite saturation multiplier";
        }

        if ((effects & NoProjection) == 0 && !HasFiniteProjection(layer))
        {
            return "has non-finite projection coefficients";
        }

        if ((effects & PeriodicProjection) != 0 &&
            (!float.IsFinite(Float(layer, ProjectionRowXOffset)) ||
             !float.IsFinite(Float(layer, ProjectionRowYOffset + sizeof(float)))))
        {
            return "has a non-finite projection period";
        }

        if ((effects & ConstantColor) == 0 && (effects & Gradient) != 0 && !Finite(layer, GradientOffset, 4))
        {
            return "has invalid gradient coordinates";
        }

        return null;
    }

    private static bool HasFiniteProjection(ReadOnlySpan<byte> layer)
    {
        return Finite(layer, ProjectionRowXOffset, 3) && Finite(layer, ProjectionRowYOffset, 3) &&
               Finite(layer, ProjectionDenominatorOffset, 3);
    }

    public static uint Word(ReadOnlySpan<byte> bytes, int offset)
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

    public static void VerifyContracts()
    {
        var constants = new byte[ConstantBytes];
        var materials = new byte[MaterialBytes * 2];
        var output = new byte[UploadBytes];

        void Put(byte[] bytes, int offset, uint value)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
        }

        Put(constants, 0, 2);
        Put(constants, 0x7C, 2);

        for (var i = 0; i < 2; i++)
        {
            var o = i * MaterialBytes;
            Put(materials, o + 0x50, ConstantColor | NoProjection);
            Put(materials, o + 0xAC, 0x3F800000);
            Put(materials, o + 0xBC, 0x3F800000);
        }

        if (!TryPack(constants, materials, output, out var begin, out var end, out _, out var readsBase, out _) ||
            begin != 0 || end != 2 || readsBase || Word(output, 0) != 2 || NeedsTexture(materials))
        {
            throw new InvalidOperationException("Decoration atlas replacement contract failed.");
        }

        Put(materials, MaterialBytes + FlagsOffset, FollowingMask | NoProjection | InvertMask);
        Put(constants, 0x7C, 1);

        if (!TryPack(constants, materials, output, out _, out end, out _, out _, out _) ||
            end != 1 || GetRetainedLayerCount(output) != 2 ||
            !NeedsUploadedTexture(output, 1, materials.AsSpan(MaterialBytes, MaterialBytes)))
        {
            throw new InvalidOperationException("Decoration atlas failed to retain a mask outside the draw interval.");
        }

        Put(materials, MaterialBytes + OpacityOffset, 0);

        if (!TryPack(constants, materials, output, out _, out _, out _, out _, out _) ||
            GetRetainedLayerCount(output) != 2 ||
            NeedsUploadedTexture(output, 1, materials.AsSpan(MaterialBytes, MaterialBytes)))
        {
            throw new InvalidOperationException(
                "Decoration atlas failed to consume a zero-opacity mask without binding it.");
        }

        Put(materials, MaterialBytes + OpacityOffset, 0x3F800000);
        Put(materials, MaterialBytes + FlagsOffset, ConstantColor | NoProjection);
        Put(constants, 0x7C, 2);
        Put(constants, 0x78, 1);
        Put(constants, 0x10, 256);

        if (!TryPack(constants, materials, output, out _, out _, out _, out readsBase, out _) || !readsBase)
        {
            throw new InvalidOperationException("Decoration atlas base dependency contract failed.");
        }

        Put(constants, 0x78, 0);
        var sampledLayer = materials.AsSpan(MaterialBytes, MaterialBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(sampledLayer[FlagsOffset..], PeriodicProjection | 0x18);
        BinaryPrimitives.WriteSingleLittleEndian(sampledLayer[ProjectionRowXOffset..], 0.5f);
        BinaryPrimitives.WriteSingleLittleEndian(sampledLayer[ProjectionDenominatorOffset..], 0.25f);
        BinaryPrimitives.WriteSingleLittleEndian(sampledLayer[SaturationOffset..], 0.5f);
        BinaryPrimitives.WriteUInt32LittleEndian(sampledLayer[0x84..], 0xFFFF00FF);

        if (!TryPack(constants, materials, output, out _, out _, out _, out _, out var reason) ||
            !NeedsTexture(sampledLayer) ||
            !sampledLayer.SequenceEqual(output.AsSpan(16 + MaterialBytes, MaterialBytes)))
        {
            throw new InvalidOperationException($"Decoration atlas material effects contract failed: {reason}.");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(sampledLayer[FlagsOffset..], Dither | 0x18);

        if (TryPack(constants, materials, output, out _, out _, out _, out _, out reason) ||
            !reason.Contains("native effects 0x20000000", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Decoration atlas accepted unimplemented dither.");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(sampledLayer[FlagsOffset..], PeriodicProjection | NoProjection);
        BinaryPrimitives.WriteSingleLittleEndian(sampledLayer[ProjectionRowXOffset..], float.NaN);

        if (TryPack(constants, materials, output, out _, out _, out _, out _, out reason) ||
            !reason.Contains("projection period", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Decoration atlas accepted a non-finite period with projection bypassed.");
        }
    }
}
