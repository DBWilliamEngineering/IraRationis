/*
 * @file LightingLookupCompiler.cs
 * @description Candidate lowering of the captured four-channel procedural lighting lookup pair.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Shaders.Raster;

public static class LightingLookupCompiler
{
    public const string VertexHash = "5AE51DE8DB9AD13FA112A13ED8A48EADD4E2003CD7256620E9A3EA5295055246";
    public const string PixelHash = "BBBEEA8FA4132C0AC0914B8949CD5E1D8EDF0EC5AA0D4C02B8583E87B091F1D9";
    public const string RootHash = "52B3BC96266EBEF5AE3B21D8830C94CA91404D236A096FF7298A1B4A741CDD15";

    // TEXCOORD1 is exported by the guest VS but never interpolated by this exact PS.
    // Do not reuse this dead-output elimination for a different shader pairing.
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

    // Three loops, each with 1024 Hammersley samples, from the native PS.
    // Host transcendental and reciprocal rounding is not yet guest-differential verified.
    public const string PixelSource = """
        static const uint SampleCount = 1024u;
        static const float TwoPi = 6.283185307179586f;

        float Fifth(float x)
        {
            float square = x * x;
            return square * square * x;
        }

        float SampleCoordinate(uint index)
        {
            return clamp((float)index / SampleCount, asfloat(0x358637bdu), asfloat(0x3f7fffefu));
        }

        float Azimuth(uint index)
        {
            return TwoPi * frac((float)reversebits(index) * asfloat(0x2f800000u));
        }

        float HalfTowardZero(float value)
        {
            uint nearest = f32tof16(value);
            if (abs(f16tof32(nearest)) > abs(value))
            {
                nearest--;
            }
            return f16tof32(nearest);
        }

        float VisibilityExponent(float x, float shape)
        {
            float a = mad(shape, asfloat(0x3f0a0470u), asfloat(0xc0afe46fu));
            a = mad(asfloat(0xbeb423b8u), shape, a);
            float b = mad(shape, asfloat(0xbf0a0470u), asfloat(0x409b826bu));
            float c = mad(shape, asfloat(0xbf3423b8u), asfloat(0xbfa31023u));
            float d = mad(shape, asfloat(0x3cf78ff0u), asfloat(0x3e2c0ad0u));
            float e = mad(shape, asfloat(0x3f0169c0u), asfloat(0x4054c227u));
            float f = mad(shape, asfloat(0xc071bda0u), asfloat(0x41ca9893u));
            float intercept = mad(shape, asfloat(0x3f0a0470u), asfloat(0xc09b826bu));
            if (x < 0.5f)
            {
                return mad(c, x, intercept) + f / (1.0f + e * pow(x, d));
            }
            float inverse = 1.0f - x;
            float midpoint = a + f / (1.0f + e * exp2(-d));
            return mad(-c, inverse, b) + 2.0f * midpoint - f / (1.0f + e * pow(inverse, d));
        }

        float4 main(float4 position : SV_Position, float4 uv : TEXCOORD0) : SV_Target0
        {
            float view = uv.x / uv.w;
            float rough = uv.y / uv.w;
            float roughSquared = rough * rough;
            float alpha = max(asfloat(0x3a83126fu), roughSquared);
            float alphaSquared = alpha * alpha;
            float oneMinusAlphaSquared = 1.0f - alphaSquared;
            float tangent = sqrt(1.0f - view * view);
            float viewVisibility = sqrt(mad(view * view, oneMinusAlphaSquared, alphaSquared));
            float specular = 0.0f;
            float fresnel = 0.0f;
            float diffuse = 0.0f;
            float sheen = 0.0f;
            float viewFifth = Fifth(1.0f - view);
            float diffuseScale = mad(asfloat(0xbeaced5au), roughSquared, 1.0f);
            float shape = 1.0f - (1.0f - roughSquared) * (1.0f - roughSquared);
            float roughReciprocal = rcp(roughSquared);
            float lambdaView = exp(VisibilityExponent(view, shape));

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
                    float visibility = 0.5f / mad(view, lightVisibility, light * viewVisibility);
                    float weight = light * visibility * saturate(viewHalf) / saturate(cosHalf);
                    specular += weight;
                    fresnel += weight * Fifth(saturate(1.0f - viewHalf));
                }

                // Cosine hemisphere diffuse integral (native second loop).
                float cosLight = sqrt(1.0f - coordinate);
                float sinLight = sqrt(coordinate);
                float3 halfVector = normalize(float3(sinLight * cosAngle,
                    mad(sinLight, sinAngle, tangent), cosLight + view));
                float diffuseHalf = saturate(mad(view, halfVector.z, tangent * halfVector.y));
                float grazing = mad(mad(2.0f, diffuseHalf * diffuseHalf, 0.5f), roughSquared, -1.0f);
                diffuse += diffuseScale * mad(viewFifth, grazing, 1.0f) * mad(Fifth(1.0f - cosLight), grazing, 1.0f);

                // Uniform half-vector sheen integral (native third loop).
                float sheenHalf = 1.0f - coordinate;
                float sheenViewHalf = mad(tangent, sqrt(1.0f - sheenHalf * sheenHalf) * sinAngle, view * sheenHalf);
                float sheenLight = saturate(mad(2.0f * sheenViewHalf, sheenHalf, -view));
                if (sheenLight > 0.0f)
                {
                    float distribution = pow(1.0f - sheenHalf * sheenHalf, 0.5f * roughReciprocal);
                    float lambdaLight = exp(VisibilityExponent(sheenLight, shape));
                    float denominator = max(4.0f * view * sheenLight * (1.0f + lambdaView + lambdaLight), asfloat(0x38d1b717u));
                    sheen += distribution * (2.0f + roughReciprocal) * saturate(sheenViewHalf) * sheenLight * 0.15915494f / denominator;
                }
            }

            float4 result = float4(fresnel / 256.0f, specular / 256.0f, diffuse / SampleCount,
                sheen * asfloat(0x3cc90fdbu));
            return float4(HalfTowardZero(result.x), HalfTowardZero(result.y), HalfTowardZero(result.z), HalfTowardZero(result.w));
        }
        """;
}
