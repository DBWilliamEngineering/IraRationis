/*
 * @file LightingLookupSampling.cs
 * @description Supplies the sample sequence and packed export math shared by lighting lookup shaders.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Shaders.Raster;

internal static class LightingLookupSampling
{
    internal const string ExportSource = """
                                         float HalfTowardZero(float value)
                                         {
                                             uint nearest = f32tof16(value);
                                             if (abs(f16tof32(nearest)) > abs(value))
                                             {
                                                 nearest--;
                                             }
                                             return f16tof32(nearest);
                                         }

                                         """;

    internal const string Source = ExportSource + """
                                                  static const uint SampleCount = 1024u;
                                                  static const float TwoPi = 6.283185307179586f;
                                                  static const float InverseUIntRange = 2.3283064365386963e-10f;
                                                  static const float MinimumSample = 1.0e-6f;
                                                  static const float MaximumSample = 0.9999989867210388f;
                                                  static const float MinimumAlpha = 0.001f;
                                                  static const float DiffuseRoughnessCorrection = asfloat(0xbeaced5au);

                                                  float Fifth(float value)
                                                  {
                                                      float square = value * value;
                                                      return square * square * value;
                                                  }

                                                  float SampleCoordinate(uint index)
                                                  {
                                                      return clamp((float)index / SampleCount, MinimumSample, MaximumSample);
                                                  }

                                                  float Azimuth(uint index)
                                                  {
                                                      return TwoPi * frac((float)reversebits(index) * InverseUIntRange);
                                                  }

                                                  float AccumulateDiffuse(float sampleCoordinate, float sinAngle, float cosAngle, float view,
                                                      float tangent, float roughnessSquared, float viewFresnel, float diffuseScale, float accumulated)
                                                  {
                                                      float light = sqrt(1.0f - sampleCoordinate);
                                                      float lightTangent = sqrt(sampleCoordinate);
                                                      float3 halfDirection = float3(lightTangent * cosAngle,
                                                          mad(lightTangent, sinAngle, tangent), light + view);
                                                      float lengthSquared = mad(halfDirection.z, halfDirection.z,
                                                          mad(halfDirection.y, halfDirection.y, halfDirection.x * halfDirection.x));
                                                      float inverseLength = rsqrt(lengthSquared);
                                                      float viewHalf = saturate(mad(tangent, halfDirection.y * inverseLength,
                                                          view * (halfDirection.z * inverseLength)));
                                                      float grazing = mad(mad(2.0f, viewHalf * viewHalf, 0.5f), roughnessSquared, -1.0f);
                                                      float viewFactor = diffuseScale * mad(viewFresnel, grazing, 1.0f);
                                                      return mad(viewFactor, mad(Fifth(1.0f - light), grazing, 1.0f), accumulated);
                                                  }

                                                  """;
}
