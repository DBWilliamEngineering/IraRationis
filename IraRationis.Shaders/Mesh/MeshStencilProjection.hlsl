// SPDX-License-Identifier: GPL-3.0-or-later
// IRX stencil-only mesh position contract. Authored from the captured native program.
// Diagnostic host shader: no pixel/material effects, no color targets.
// Host must validate meshlet extents/counts, material flags and projection first.
// t0: validated meshlet byte stream, padded to 4 bytes if necessary.
// t1: selected UV stream starting at its descriptor BaseOffset, padded to 4 bytes.
// b0: 64 bytes (one uint4 and three float4s). No unbounded root SRVs.
ByteAddressBuffer Meshlets : register(t0);
ByteAddressBuffer UvStream : register(t1);
#ifdef IRX_DECORATION_COLOR
ByteAddressBuffer MaterialUvStream : register(t2);
#endif

cbuffer Projection : register(b0)
{
    uint4 Layout; // format, stride, asuint(UvScale), validated group count
    float4 RowX;
    float4 RowY;
    float4 Bias;
#ifdef IRX_DECORATION_COLOR
    uint4 MaterialLayout; // format, stride, use the projected UV, reserved
#endif
};

struct Vertex
{
    float4 position : SV_Position;
#ifdef IRX_DECORATION_COLOR
    float3 materialUv : TEXCOORD1;
    float2 projectedUv : TEXCOORD2;
#endif
};

struct Primitive
{
    bool culled : SV_CullPrimitive;
};

float LegacyMultiply(float a, float b)
{
    return (a == 0.0f || b == 0.0f) ? 0.0f : a * b;
}

float2 ReadUv(ByteAddressBuffer stream, uint reference, uint format, uint stride)
{
    uint address = reference * stride;

    if (format == 2)
    {
        return asfloat(stream.Load2(address));
    }
    uint packed = stream.Load(address);

    int x = int(packed << 16) >> 16;
    int y = int(packed) >> 16;

    float2 uv = max(float2(-1.0f, -1.0f), float2(x, y) / 32767.0f);

    float scale = asfloat(Layout.z);

    return float2(LegacyMultiply(uv.x, scale), LegacyMultiply(uv.y, scale));
}

[outputtopology("triangle")]
[numthreads(128, 1, 1)]
void main(uint3 group : SV_GroupID, uint lane : SV_GroupIndex,
          out vertices Vertex vertices[128], out indices uint3 triangles[128],
          out primitives Primitive primitiveData[128])
{
    // The caller must dispatch exactly the validated count, and not use the
    // original native fallback to meshlet zero for out-of-range group IDs.
    bool validGroup = group.x < Layout.w && group.y == 0 && group.z == 0;

    uint2 record = uint2(0, 0);

    if (validGroup)
    {
        record = Meshlets.Load2(12 + group.x * 16);
    }

    uint verticesCount = validGroup ? (record.x & 127u) + 1 : 0;
    uint primitiveCount = validGroup ? ((record.x >> 7) & 127u) + 1 : 0;
    uint streamBase = 12 + Layout.w * 16;
    uint primitiveIndex = ((record.x << 1) & 65536u) | (record.y >> 16);
    uint referenceIndex = ((record.x << 2) & 65536u) | (record.y & 65535u);
    uint referenceBase = streamBase + Meshlets.Load(4) * 4;

    SetMeshOutputCounts(verticesCount, primitiveCount);

    if (lane < verticesCount)
    {
        uint referenceAddress = referenceBase + (referenceIndex + lane) * 2;
        uint referenceWord = Meshlets.Load(referenceAddress & ~3u);
        uint reference = (referenceWord >> ((referenceAddress & 2u) * 8u)) & 65535u;
        float2 uv = ReadUv(UvStream, reference, Layout.x, Layout.y) + Bias.xy;

        precise float x = mad(RowX.y, uv.y, mad(RowX.x, uv.x, RowX.z));
        precise float y = mad(RowY.y, uv.y, mad(RowY.x, uv.x, RowY.z));

        vertices[lane].position = float4((x - 0.5f) * 2.0f, (y - 0.5f) * -2.0f, 0.0f, 1.0f);
#ifdef IRX_DECORATION_COLOR
        vertices[lane].projectedUv = float2(x, y);
        float2 materialUv = float2(x, y);

        if (MaterialLayout.z == 0)
        {
            materialUv = ReadUv(MaterialUvStream, reference, MaterialLayout.x, MaterialLayout.y);
        }

        vertices[lane].materialUv = float3(materialUv, 1.0f);
#endif
    }

    if (lane < primitiveCount)
    {
        uint word = Meshlets.Load(streamBase + (primitiveIndex + lane) * 4);

        uint3 primitiveIndices = uint3(word & 127u, (word >> 7) & 127u, (word >> 14) & 127u);

        bool invalid = any(primitiveIndices >= verticesCount);

        triangles[lane] = invalid ? uint3(0, 0, 0) : primitiveIndices;
        primitiveData[lane].culled = invalid;
    }
}
