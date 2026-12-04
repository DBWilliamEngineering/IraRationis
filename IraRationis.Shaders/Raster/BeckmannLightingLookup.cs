/*
 * @file BeckmannLightingLookup.cs
 * @description Lowers the procedural Beckmann Fresnel, specular and diffuse lookup shader.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Shaders.Raster;

internal static class BeckmannLightingLookup
{
    internal const string PixelSource = LightingLookupSampling.Source + """
                                                                        static const float LambdaCutoff = 1.6f;
                                                                        static const float LambdaNumeratorQuadratic = asfloat(0x3e247cb7u);
                                                                        static const float LambdaNumeratorLinear = asfloat(0xbf00b4c0u);
                                                                        static const float LambdaNumeratorConstant = asfloat(0x3ed3a062u);
                                                                        static const float LambdaDenominatorCubic = asfloat(0x3f1921cdu);
                                                                        static const float LambdaDenominatorQuadratic = asfloat(0x3f50204fu);
                                                                        static const float LambdaDenominatorLinear = asfloat(0x3fbb8ca8u);
                                                                        static const float MinimumVisibilityDenominator = 0.0001f;
                                                                        static const float NaturalLogOfTwo = 0.6931471805599453f;

                                                                        float MaskingLambda(float slope)
                                                                        {
                                                                            float lambda = 0.0f;
                                                                            if (slope < LambdaCutoff)
                                                                            {
                                                                                float numerator = mad(mad(LambdaNumeratorQuadratic, slope, LambdaNumeratorLinear),
                                                                                    slope, LambdaNumeratorConstant);
                                                                                float denominator = slope * mad(mad(LambdaDenominatorCubic, slope, LambdaDenominatorQuadratic),
                                                                                    slope, LambdaDenominatorLinear);
                                                                                lambda = numerator * rcp(denominator);
                                                                            }

                                                                            return lambda;
                                                                        }

                                                                        float3 main(float4 position : SV_Position, float4 uv : TEXCOORD0) : SV_Target0
                                                                        {
                                                                            float inverseW = rcp(uv.w);
                                                                            float view = uv.x * inverseW;
                                                                            float roughness = uv.y * inverseW;
                                                                            float roughnessSquared = roughness * roughness;
                                                                            float alpha = max(MinimumAlpha, roughnessSquared);
                                                                            float inverseAlpha = rcp(alpha);
                                                                            float viewTangentSquared = mad(-view, view, 1.0f);
                                                                            float viewTangent = sqrt(viewTangentSquared);
                                                                            float viewSlope = view * (rsqrt(viewTangentSquared) * inverseAlpha);
                                                                            float viewMasking = 1.0f + MaskingLambda(viewSlope);
                                                                            float slopeScale = (alpha * alpha) * NaturalLogOfTwo;
                                                                            float viewFresnel = Fifth(1.0f - view);
                                                                            float diffuseScale = mad(DiffuseRoughnessCorrection, roughnessSquared, 1.0f);
                                                                            precise float fresnel = 0.0f;
                                                                            precise float specular = 0.0f;
                                                                            precise float diffuse = 0.0f;

                                                                            [loop] for (uint index = 0u; index < SampleCount; index++)
                                                                            {
                                                                                float coordinate = SampleCoordinate(index);
                                                                                float sinAngle;
                                                                                float cosAngle;
                                                                                sincos(Azimuth(index), sinAngle, cosAngle);
                                                                                float cosHalfSquared = rcp(mad(-slopeScale, log2(1.0f - coordinate), 1.0f));
                                                                                float cosHalf = sqrt(saturate(cosHalfSquared));
                                                                                float sinHalf = sqrt(saturate(1.0f - cosHalfSquared));
                                                                                float viewHalf = mad(viewTangent, sinHalf * sinAngle, view * cosHalf);
                                                                                float light = saturate(mad(2.0f * cosHalf, viewHalf, -view));

                                                                                if (light > 0.0f)
                                                                                {
                                                                                    float lightSlope = light * (rsqrt(mad(-light, light, 1.0f)) * inverseAlpha);
                                                                                    float visibility = rcp(max(viewMasking + MaskingLambda(lightSlope), MinimumVisibilityDenominator));
                                                                                    float projectedArea = rcp(saturate(cosHalf) * view);
                                                                                    float visibleHalf = visibility * saturate(viewHalf);
                                                                                    specular = mad(visibleHalf, projectedArea, specular);
                                                                                    fresnel = mad(Fifth(saturate(1.0f - viewHalf)), visibleHalf * projectedArea, fresnel);
                                                                                }

                                                                                diffuse = AccumulateDiffuse(coordinate, sinAngle, cosAngle, view, viewTangent,
                                                                                    roughnessSquared, viewFresnel, diffuseScale, diffuse);
                                                                            }

                                                                            return float3(HalfTowardZero(fresnel / SampleCount), HalfTowardZero(specular / SampleCount),
                                                                                HalfTowardZero(diffuse / SampleCount));
                                                                        }
                                                                        """;
}
