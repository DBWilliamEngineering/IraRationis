/*
 * @file PhaseLightingLookup.cs
 * @description Lowers the analytic four-channel phase lookup with successive scattering lobes.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Shaders.Raster;

internal static class PhaseLightingLookup
{
    internal const string PixelSource = LightingLookupSampling.ExportSource + """
                                                                              static const float InverseFourPi = asfloat(0x3da2f983u);
                                                                              static const float SecondLobeScale = asfloat(0x3d22f983u);
                                                                              static const float ThirdLobeScale = asfloat(0x3cd94cafu);
                                                                              static const float FourthLobeScale = asfloat(0x3ca2f983u);

                                                                              float Lobe(float cosine, float asymmetry)
                                                                              {
                                                                                  float denominator = mad(asymmetry, asymmetry, 1.0f);
                                                                                  denominator = mad(-2.0f * asymmetry, cosine, denominator);
                                                                                  return mad(-asymmetry, asymmetry, 1.0f) * rcp(exp2(1.5f * log2(denominator)));
                                                                              }

                                                                              float4 main(float4 position : SV_Position, float2 uv : TEXCOORD0) : SV_Target0
                                                                              {
                                                                                  float first = Lobe(uv.y, uv.x) * InverseFourPi;
                                                                                  float second = mad(SecondLobeScale, Lobe(uv.y, 0.5f * uv.x), first);
                                                                                  float third = mad(ThirdLobeScale, Lobe(uv.y, (1.0f / 3.0f) * uv.x), second);
                                                                                  float fourth = mad(FourthLobeScale, Lobe(uv.y, 0.25f * uv.x), third);
                                                                                  return float4(HalfTowardZero(first), HalfTowardZero(second), HalfTowardZero(third), HalfTowardZero(fourth));
                                                                              }
                                                                              """;
}
