/*
 * @file LightingLookupCompiler.cs
 * @description Selects translated procedural lighting shaders by verified program identity.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Shaders.Raster;

public static class LightingLookupCompiler
{
    public const string VertexHash = "5AE51DE8DB9AD13FA112A13ED8A48EADD4E2003CD7256620E9A3EA5295055246";
    public const string BeckmannHash = "D0E38935E108BDC5DC775B5D66CAD978CE9B7FC526F8F9E1DE38D1572D98EEAA";
    public const string WeightedGgxHash = "6F0B62978E722C2EE7841B8A812A013C165643FB3500F87D5DC2C7ADB2BD2FCF";
    public const string PhaseHash = "D50DA7F3F549A7D44F5CA1D7F9622A0574BADF7CF16C777E971ABD27D5279018";
    public const string GgxSheenHash = "BBBEEA8FA4132C0AC0914B8949CD5E1D8EDF0EC5AA0D4C02B8583E87B091F1D9";
    public const string RootHash = "52B3BC96266EBEF5AE3B21D8830C94CA91404D236A096FF7298A1B4A741CDD15";

    // The selected shaders only interpolate TEXCOORD0. TEXCOORD1 is exported from
    // a guest buffer and can be eliminated for these pairings.
    public const string VertexSource = """
                                       struct VertexOutput
                                       {
                                           float4 position : SV_Position;
                                           float4 uv : TEXCOORD0;
                                       };

                                       VertexOutput main(uint vertex : SV_VertexID)
                                       {
                                           VertexOutput result;
                                           float2 uv = float2(vertex & 2u, (vertex << 1u) & 2u);
                                           result.position = float4(uv.x * 2.0f - 1.0f, 1.0f - uv.y * 2.0f, 0.0f, 1.0f);
                                           result.uv = float4(uv, 0.0f, 1.0f);
                                           return result;
                                       }
                                       """;

    // The independent integrals share the native 1024-sample sequence.
    private const string GgxSheenPixelSource = LightingLookupSampling.Source + """
                                                                               float VisibilityExponent(float coordinate, float shape)
                                                                               {
                                                                                   float midpointLinear = mad(shape, asfloat(0x3f0a0470u), asfloat(0xc0afe46fu));
                                                                                   midpointLinear = mad(asfloat(0xbeb423b8u), shape, midpointLinear);
                                                                                   float reflectedIntercept = mad(shape, asfloat(0xbf0a0470u), asfloat(0x409b826bu));
                                                                                   float linearSlope = mad(shape, asfloat(0xbf3423b8u), asfloat(0xbfa31023u));
                                                                                   float exponent = mad(shape, asfloat(0x3cf78ff0u), asfloat(0x3e2c0ad0u));
                                                                                   float denominatorScale = mad(shape, asfloat(0x3f0169c0u), asfloat(0x4054c227u));
                                                                                   float responseScale = mad(shape, asfloat(0xc071bda0u), asfloat(0x41ca9893u));
                                                                                   float intercept = mad(shape, asfloat(0x3f0a0470u), asfloat(0xc09b826bu));
                                                                                   if (coordinate < 0.5f)
                                                                                   {
                                                                                       float reciprocal = rcp(mad(denominatorScale, exp2(log2(coordinate) * exponent), 1.0f));
                                                                                       return mad(responseScale, reciprocal, mad(linearSlope, coordinate, intercept));
                                                                                   }

                                                                                   float inverse = 1.0f - coordinate;
                                                                                   float midpoint = mad(responseScale, rcp(mad(denominatorScale, exp2(-exponent), 1.0f)), midpointLinear);
                                                                                   float upperResponse = rcp(mad(denominatorScale, exp2(log2(inverse) * exponent), 1.0f));
                                                                                   float reflected = mad(-linearSlope, inverse, reflectedIntercept);
                                                                                   return mad(-responseScale, upperResponse, mad(2.0f, midpoint, reflected));
                                                                               }

                                                                               float SheenDistribution(float halfCosine, float exponent)
                                                                               {
                                                                                   static const float InverseNaturalLogOfTwo = asfloat(0x3fb8aa3bu);
                                                                                   static const float NearOneThreshold = 0.03125f;
                                                                                   float sineSquared = mad(-halfCosine, halfCosine, 1.0f);
                                                                                   float distanceFromOne = 1.0f - sineSquared;
                                                                                   float logarithm;

                                                                                   // Preserve the small logarithm that is amplified by very low roughness.
                                                                                   if (distanceFromOne <= NearOneThreshold)
                                                                                   {
                                                                                       float series = mad(distanceFromOne, 1.0f / 5.0f, 1.0f / 4.0f);
                                                                                       series = mad(distanceFromOne, series, 1.0f / 3.0f);
                                                                                       series = mad(distanceFromOne, series, 0.5f);
                                                                                       series = mad(distanceFromOne, series, 1.0f);
                                                                                       logarithm = -distanceFromOne * series * InverseNaturalLogOfTwo;
                                                                                   }
                                                                                   else
                                                                                   {
                                                                                       logarithm = log2(sineSquared);
                                                                                   }

                                                                                   return exp2(exponent * logarithm);
                                                                               }

                                                                               float4 main(float4 position : SV_Position, float4 uv : TEXCOORD0) : SV_Target0
                                                                               {
                                                                                   float inverseW = rcp(uv.w);
                                                                                   float view = uv.x * inverseW;
                                                                                   float roughness = uv.y * inverseW;
                                                                                   float roughnessSquared = roughness * roughness;
                                                                                   float alpha = max(MinimumAlpha, roughnessSquared);
                                                                                   float alphaSquared = alpha * alpha;
                                                                                   float oneMinusAlphaSquared = mad(-alpha, alpha, 1.0f);
                                                                                   float tangent = sqrt(mad(-view, view, 1.0f));
                                                                                   float viewVisibility = sqrt(mad(view * view, oneMinusAlphaSquared, alphaSquared));
                                                                                   precise float specular = 0.0f;
                                                                                   precise float fresnel = 0.0f;
                                                                                   precise float diffuse = 0.0f;
                                                                                   precise float sheen = 0.0f;
                                                                                   float viewFifth = Fifth(1.0f - view);
                                                                                   float diffuseScale = mad(DiffuseRoughnessCorrection, roughnessSquared, 1.0f);
                                                                                   float inverseRoughnessSquared = 1.0f - roughnessSquared;
                                                                                   float shape = mad(-inverseRoughnessSquared, inverseRoughnessSquared, 1.0f);
                                                                                   float roughReciprocal = rcp(roughnessSquared);
                                                                                   float lambdaView = exp2(asfloat(0x3fb8aa3bu) * VisibilityExponent(view, shape));

                                                                                   [loop] for (uint index = 0u; index < SampleCount; index++)
                                                                                   {
                                                                                       float coordinate = SampleCoordinate(index);
                                                                                       float angle = Azimuth(index);
                                                                                       float sinAngle = sin(angle);
                                                                                       float cosAngle = cos(angle);
                                                                                       float inverse = rcp(mad((1.0f + alpha) * (alpha - 1.0f), coordinate, 1.0f));
                                                                                       float cosHalf = sqrt(saturate((1.0f - coordinate) * inverse));
                                                                                       float sinHalf = sqrt(saturate(mad(-(1.0f - coordinate), inverse, 1.0f)));
                                                                                       float viewHalf = mad(tangent, sinHalf * sinAngle, view * cosHalf);
                                                                                       float light = saturate(mad(2.0f * cosHalf, viewHalf, -view));
                                                                                       if (light > 0.0f)
                                                                                       {
                                                                                           float lightVisibility = sqrt(mad(light * light, oneMinusAlphaSquared, alphaSquared));
                                                                                           float visibility = 0.5f * rcp(mad(view, lightVisibility, light * viewVisibility));
                                                                                           float projectedHalf = saturate(viewHalf) * rcp(saturate(cosHalf));
                                                                                           float visibleLight = light * visibility;
                                                                                           specular = mad(visibleLight, projectedHalf, specular);
                                                                                           fresnel = mad(Fifth(saturate(1.0f - viewHalf)), visibleLight * projectedHalf, fresnel);
                                                                                       }

                                                                                       diffuse = AccumulateDiffuse(coordinate, sinAngle, cosAngle, view, tangent,
                                                                                           roughnessSquared, viewFifth, diffuseScale, diffuse);

                                                                                       // Uniform half-vector sheen integral (native third loop).
                                                                                       float sheenHalf = 1.0f - coordinate;
                                                                                       float sheenViewHalf = mad(tangent, sqrt(mad(-sheenHalf, sheenHalf, 1.0f)) * sinAngle, view * sheenHalf);
                                                                                       float sheenLight = saturate(mad(2.0f * sheenViewHalf, sheenHalf, -view));
                                                                                       if (sheenLight > 0.0f)
                                                                                       {
                                                                                           float distribution = SheenDistribution(sheenHalf, 0.5f * roughReciprocal);
                                                                                           float lambdaLight = exp2(asfloat(0x3fb8aa3bu) * VisibilityExponent(sheenLight, shape));
                                                                                           float denominator = max((4.0f * view * sheenLight) * (1.0f + lambdaView + lambdaLight), asfloat(0x38d1b717u));
                                                                                           float projectedLight = ((0.15915494f * saturate(sheenViewHalf)) * sheenLight) * (2.0f + roughReciprocal);
                                                                                           sheen = mad(projectedLight * distribution, rcp(denominator), sheen);
                                                                                       }
                                                                                   }

                                                                                   float4 result = float4(fresnel / 256.0f, specular / 256.0f, diffuse / SampleCount,
                                                                                       sheen * asfloat(0x3cc90fdbu));
                                                                                   return float4(HalfTowardZero(result.x), HalfTowardZero(result.y), HalfTowardZero(result.z), HalfTowardZero(result.w));
                                                                               }
                                                                               """;

    private static readonly LightingLookupProgram Beckmann = new(BeckmannHash, "Beckmann",
        BeckmannLightingLookup.PixelSource, 3);
    private static readonly LightingLookupProgram WeightedGgx = new(WeightedGgxHash, "Weighted GGX",
        WeightedGgxLightingLookup.PixelSource, 4);
    private static readonly LightingLookupProgram Phase = new(PhaseHash, "Scattering phase",
        PhaseLightingLookup.PixelSource, 4);
    private static readonly LightingLookupProgram GgxSheen = new(GgxSheenHash, "GGX and sheen", GgxSheenPixelSource, 4);
    private static readonly LightingLookupProgram[] Programs = [Beckmann, WeightedGgx, Phase, GgxSheen];

    public static ReadOnlySpan<LightingLookupProgram> PixelPrograms
    {
        get
        {
            return Programs;
        }
    }

    public static LightingLookupProgram? FindPixelProgram(string hash)
    {
        return hash switch
        {
            BeckmannHash => Beckmann,
            WeightedGgxHash => WeightedGgx,
            PhaseHash => Phase,
            GgxSheenHash => GgxSheen,
            _ => null
        };
    }
}
