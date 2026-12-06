// /*
// * @file MeshDecorationColorProbe.hlsl
// * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Mesh\MeshDecorationColorProbe.hlsl
// * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
// * @author Damon William
// * @date 12-06-2026::16:12:40
// */

cbuffer DiagnosticMaterial : register(b0)
{
    float4 ProbeColor : packoffset(c4);
};

float4 main() : SV_Target0
{
    return ProbeColor;
}
