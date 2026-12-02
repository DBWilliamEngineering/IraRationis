// SPDX-License-Identifier: GPL-3.0-or-later
// IRX authored lowering from captured 09653D01 / 7701DF71 native programs.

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
    private const uint Gradient = 0x02000000;
    private const uint NoProjection = 0x40000000;
    private const uint Mirror = 0xC00;
    private const uint Blend = 0x1C000000;
    private const uint SupportedFlags = ConstantColor | Gradient | NoProjection | Mirror | Blend;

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

    public const string PixelSource = """
                                      Texture2D<float4> Inputs[16] : register(t0);
                                      SamplerState Filters[16] : register(s0);
                                      cbuffer AtlasData : register(b0) { uint4 Header; uint4 Records[285]; };
                                      uint W(uint i, uint byteOffset)
                                      {
                                          uint word = byteOffset >> 2;
                                          return Records[i * 19 + (word >> 2)][word & 3];
                                      }
                                      float F(uint i, uint offset) { return asfloat(W(i, offset)); }
                                      float4 Color(uint p) { return float4(p & 255, (p >> 8) & 255, (p >> 16) & 255, p >> 24) * (1.0f / 255.0f); }
                                      float LegacyMul(float a,float b) { return a == 0.0f || b == 0.0f ? 0.0f : a*b; }
                                      float3 LegacyMul3(float3 a,float b) { return float3(LegacyMul(a.x,b),LegacyMul(a.y,b),LegacyMul(a.z,b)); }
                                      float3 Palette(uint i, float g)
                                      {
                                          float4 mid = Color(W(i, 0x64));
                                          float3 rgb = g < 0.5f ? lerp(Color(W(i, 0x60)).rgb, mid.rgb, g * 2.0f) :
                                              lerp(mid.rgb, Color(W(i, 0x68)).rgb, (g - 0.5f) * 2.0f);
                                          return LegacyMul3(rgb,mid.a);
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
                                          [branch] if (Header.y != 0) accum = Inputs[0].Sample(Filters[0], position.xy / float(Header.z));
                                          [loop] for (uint i = 0; i < Header.x; ++i)
                                          {
                                              uint flags = W(i, 0x50);
                                              float2 coord = uv;
                                              if ((flags & 0x400) != 0) coord.x = 0.5f - abs(coord.x - 0.5f);
                                              if ((flags & 0x800) != 0) coord.y = 0.5f - abs(coord.y - 0.5f);
                                              if ((flags & 0x40000000) == 0)
                                              {
                                                  coord = float2(mad(F(i, 0xA4), coord.y, mad(F(i, 0xA0), coord.x, F(i, 0xA8))),
                                                                 mad(F(i, 0xB4), coord.y, mad(F(i, 0xB0), coord.x, F(i, 0xB8))));
                                              }
                                              float opacity = min(F(i, 0xAC), 1.0f);
                                              [unroll] for (uint edge = 0; edge < 4; ++edge)
                                              {
                                                  uint o = 0xD0 + edge * 16;
                                                  float x = F(i,o), y = F(i,o+4), ex = F(i,o+8), ey = F(i,o+12);
                                                  if (mad(x-uv.x, ey-y, -(y-uv.y)*(ex-x)) < 0) opacity = 0;
                                              }
                                              float4 material;
                                              [branch] if ((flags & 0x100000) != 0)
                                              {
                                                  material = Color(W(i,4));
                                              }
                                              else if ((flags & 0x2000000) != 0)
                                              {
                                                  float2 a = float2(F(i,0x90),F(i,0x94));
                                                  float2 d = float2(F(i,0x98),F(i,0x9C)) - a;
                                                  float l2 = dot(d,d);
                                                  float t = l2 <= 0.0001f ? 0 : saturate(dot(coord-a,d)/l2);
                                                  // Preserve the native distance/length expression for nondegenerate gradients.
                                                  float f = l2 > 0 ? length(t*d) * rsqrt(l2) : 0;
                                                  material = lerp(Color(W(i,0x60)), Color(W(i,0x64)), f);
                                                  if (W(i,0) != 0) material.a = LegacyMul(material.a,Inputs[i+1].Sample(Filters[i+1],coord).a);
                                              }
                                              else
                                              {
                                                  material = Inputs[i+1].Sample(Filters[i+1],coord);
                                                  if ((W(i,0x64) >> 24) != 0) material.rgb = Palette(i, material.g);
                                              }
                                              float alpha = LegacyMul(material.a,opacity);
                                              if (i == 0 && Header.y == 0)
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
                                                  float a = mad(1-alpha,accum.a,alpha);
                                                  accum = a == 0 || isnan(a) ? 0 : float4(mad(rgb,alpha,LegacyMul3(accum.rgb,1-alpha)),a);
                                              }
                                          }
                                          if ((Header.w & 8) != 0) accum.rgb = LegacyMul3(accum.rgb,rcp(max(0.0001f,accum.a)));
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

        for (var index = begin; index < end; index++)
        {
            var layer = materials.Slice(checked((int)index * MaterialBytes), MaterialBytes);
            var flags = Word(layer, 0x50);
            var modes = flags & Blend;
            var opacity = Float(layer, 0xAC);

            if ((flags & ~SupportedFlags) != 0 || (modes != 0 && (modes & (modes - 1)) != 0) ||
                !float.IsFinite(opacity) || opacity < 0 || opacity > 1 || Float(layer, 0xBC) != 1 ||
                !Finite(layer, 0xD0, 16) ||
                ((flags & NoProjection) == 0 && (!Finite(layer, 0xA0, 3) || !Finite(layer, 0xB0, 3) ||
                                                 Float(layer, 0xC0) != 0 || Float(layer, 0xC4) != 0
                                                 || Float(layer, 0xC8) != 1)) ||
                ((flags & ConstantColor) == 0 && (flags & Gradient) != 0 && !Finite(layer, 0x90, 4)) ||
                ((flags & (ConstantColor | Gradient)) == 0
                 && ((Word(layer, 0x74) | Word(layer, 0x84)) & 0xFF000000) != 0))
            {
                reason =
                    $"material {index} unsupported flags=0x{flags:X8}, palette, saturation, projection or edge data";

                return false;
            }

            // The native loop consumes an immediately following mask even outside its selected range.
            if (index + 1 < count && (Word(materials, checked((int)(index + 1) * MaterialBytes + 0x50)) & 4) != 0)
            {
                reason = $"material {index} has a dependent mask layer; not lowered";

                return false;
            }
        }

        upload.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(upload, end - begin);
        BinaryPrimitives.WriteUInt32LittleEndian(upload[4..], readsBase ? 1U : 0U);
        BinaryPrimitives.WriteUInt32LittleEndian(upload[8..], extent);
        BinaryPrimitives.WriteUInt32LittleEndian(upload[12..], Word(constants, 0x80));
        materials.Slice(checked((int)begin * MaterialBytes), checked((int)(end - begin) * MaterialBytes))
            .CopyTo(upload[16..]);
        reason = "";

        return true;
    }

    public static bool NeedsTexture(ReadOnlySpan<byte> layer)
    {
        var flags = Word(layer, 0x50);

        return (flags & ConstantColor) == 0 && ((flags & Gradient) == 0 || Word(layer, 0) != 0);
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
        for (var i = 0; i < count; i++)
        {
            if (!float.IsFinite(Float(bytes, offset + i * 4)))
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

        Put(materials, MaterialBytes + 0x50, 4);

        if (TryPack(constants, materials, output, out _, out _, out _, out _, out _))
        {
            throw new InvalidOperationException("Decoration atlas mask admission must refuse unsupported masks.");
        }

        Put(materials, MaterialBytes + 0x50, ConstantColor | NoProjection);
        Put(constants, 0x78, 1);
        Put(constants, 0x10, 256);

        if (!TryPack(constants, materials, output, out _, out _, out _, out readsBase, out _) || !readsBase)
        {
            throw new InvalidOperationException("Decoration atlas base dependency contract failed.");
        }
    }
}
