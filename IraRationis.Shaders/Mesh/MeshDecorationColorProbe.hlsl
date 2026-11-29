// SPDX-License-Identifier: GPL-3.0-or-later
// IRX diagnostic palette only: deliberately does not reproduce native texture/material sampling.
// The first 64 bytes remain the mesh projection constants. Pixel color is at byte 64.
cbuffer DiagnosticMaterial : register(b0)
{
    float4 ProbeColor : packoffset(c4);
};

float4 main() : SV_Target0
{
    return ProbeColor;
}
