// /*
//  * @file CapturedBlockEncoderCompiler.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\CapturedBlockEncoderCompiler.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;

namespace IraRationis.Shaders.Compute;

public static class CapturedBlockEncoderCompiler
{
    public const string ContainerHash = "68CCEB4FD49817AF8D01193FA2253B248227D7CB2143FAC9167DA8B72A54C463";

    public const string RootHash = "6D7FD31D026631AB5C796B657D85159D02FA2ECB33A912BA8B2C1C88A1AD6159";

    public const string NativeHash = "EE0CB1C4D6F89194B461B9DC226294BB9F374A2BEE3510447EBAC1513C97F239";

    public const int ConstantBytes = 16;

    public const string HostSource = """
                                     // Generated from the user-supplied 68CC... program, entry 0x18, not an upstream shader.
                                     Texture2D<float4> InputTexture : register(t0);
                                     RWTexture2D<uint4> OutputBlocks : register(u0);
                                     SamplerState BlockSampler : register(s0);
                                     cbuffer BlockParameters : register(b0) { uint4 GuestConstants; };
                                     float LegacyMul(float a, float b)
                                     {
                                         return a == 0.0f || b == 0.0f ? 0.0f : a * b;
                                     }
                                     uint FloatToUint(float f)
                                     {
                                         if (isnan(f) || f <= 0.0f) { return 0u; }
                                         if (f >= 4294967296.0f) { return 0xffffffffu; }
                                         return (uint)f;
                                     }
                                     int FloatToInt(float f)
                                     {
                                         if (isnan(f)) { return 0; }
                                         if (f >= 2147483648.0f) { return 2147483647; }
                                         if (f <= -2147483648.0f) { return (-2147483647 - 1); }
                                         return (int)f;
                                     }
                                     uint ExtractBits(uint value, uint offset, uint width)
                                     {
                                         width &= 31u;
                                         offset &= 31u;
                                         return (value >> offset) & ((1u << width) - 1u);
                                     }
                                     [numthreads(8,8,1)]
                                     void main(uint3 group : SV_GroupID, uint3 local : SV_GroupThreadID)
                                     {
                                         // The guest dispatch is group-rounded. Do not sample or write for
                                         // lanes outside the selected UINT UAV mip (including 1x1 tails).
                                         // This lowering uses per-thread state, not cross-lane barriers.
                                         uint outputWidth, outputHeight;
                                         OutputBlocks.GetDimensions(outputWidth, outputHeight);
                                         uint2 blockCoordinate = group.xy * 8u + local.xy;
                                         if (blockCoordinate.x >= outputWidth || blockCoordinate.y >= outputHeight)
                                         {
                                             return;
                                         }
                                         uint v[146];
                                         uint s[22];
                                         bool m[22];
                                         [unroll] for (uint i=0; i<146; ++i) { v[i]=0; }
                                         [unroll] for (uint j=0; j<22; ++j) { s[j]=0; m[j]=false; }
                                         bool activeLane=true, vcc=false, scc=false;
                                         uint m0=0;
                                         v[0]=local.x; v[1]=local.y;
                                         s[5]=group.x; s[6]=group.y;
                                         uint4 gatherBits;
                                         uint carryA, carryB, carrySum;

                                         // s_inst_prefetch (synchronous host lowering) // 0018
                                         s[2] = s[5]; // 001C
                                         s[5] = 0u; // 0020
                                         if (activeLane) { v[0] = ((s[2] << (3u & 31u)) + v[0]); } // 0024
                                         // typed host resource binding replaces descriptor fetch // 002C
                                         // typed host resource binding replaces descriptor fetch // 0034
                                         if (activeLane) { v[1] = ((s[6] << (3u & 31u)) + v[1]); } // 003C
                                         if (activeLane) { v[6] = 0x202u; } // 0044
                                         if (activeLane) { v[2] = (v[0] << (2u & 31u)); } // 004C
                                         s[1] = 0xc00000u; // 0050
                                         s[2] = reversebits(40u); // 0058
                                         if (activeLane) { v[3] = (v[1] << (2u & 31u)); } // 005C
                                         s[3] = 0u; // 0060
                                         if (activeLane) { v[2] = asuint((float)v[2]); } // 0064
                                         if (activeLane) { v[9] = 2u; } // 0068
                                         if (activeLane) { v[18] = 0x200u; } // 006C
                                         if (activeLane) { v[3] = asuint((float)v[3]); } // 0074
                                         if (activeLane) { v[90] = 0u; } // 0078
                                         if (activeLane) { v[2] = asuint((0.5f + asfloat(v[2]))); } // 007C
                                         if (activeLane) { v[91] = v[90]; } // 0080
                                         // s_waitcnt (synchronous host lowering) // 0084
                                         s[0] = GuestConstants.x; // 0088
                                         // s_waitcnt (synchronous host lowering) // 0090
                                         if (activeLane) { v[7] = asuint(LegacyMul(asfloat(s[0]), asfloat(v[2]))); } // 0094
                                         if (activeLane) { v[2] = asuint((0.5f + asfloat(v[3]))); } // 0098
                                         if (activeLane) { v[8] = asuint(LegacyMul(asfloat(s[0]), asfloat(v[2]))); } // 009C
                                         s[0] = asuint(146); // 00A0
                                         gatherBits = asuint(InputTexture.GatherAlpha(BlockSampler, float2(asfloat(v[7]), asfloat(v[8])), int2(2, 2))); // 00A4
                                         v[2]=gatherBits[0]; v[3]=gatherBits[1]; v[4]=gatherBits[2]; v[5]=gatherBits[3]; // 00A4
                                         gatherBits = asuint(InputTexture.GatherRed(BlockSampler, float2(asfloat(v[7]), asfloat(v[8])), int2(0, 0))); // 00AC
                                         v[22]=gatherBits[0]; v[23]=gatherBits[1]; v[24]=gatherBits[2]; v[25]=gatherBits[3]; // 00AC
                                         gatherBits = asuint(InputTexture.GatherGreen(BlockSampler, float2(asfloat(v[7]), asfloat(v[8])), int2(0, 0))); // 00B4
                                         v[38]=gatherBits[0]; v[39]=gatherBits[1]; v[40]=gatherBits[2]; v[41]=gatherBits[3]; // 00B4
                                         gatherBits = asuint(InputTexture.GatherBlue(BlockSampler, float2(asfloat(v[7]), asfloat(v[8])), int2(0, 0))); // 00BC
                                         v[54]=gatherBits[0]; v[55]=gatherBits[1]; v[56]=gatherBits[2]; v[57]=gatherBits[3]; // 00BC
                                         gatherBits = asuint(InputTexture.GatherRed(BlockSampler, float2(asfloat(v[7]), asfloat(v[8])), int2(2, 0))); // 00C4
                                         v[26]=gatherBits[0]; v[27]=gatherBits[1]; v[28]=gatherBits[2]; v[29]=gatherBits[3]; // 00C4
                                         gatherBits = asuint(InputTexture.GatherGreen(BlockSampler, float2(asfloat(v[7]), asfloat(v[8])), int2(2, 0))); // 00D0
                                         v[42]=gatherBits[0]; v[43]=gatherBits[1]; v[44]=gatherBits[2]; v[45]=gatherBits[3]; // 00D0
                                         gatherBits = asuint(InputTexture.GatherBlue(BlockSampler, float2(asfloat(v[7]), asfloat(v[8])), int2(2, 0))); // 00DC
                                         v[58]=gatherBits[0]; v[59]=gatherBits[1]; v[60]=gatherBits[2]; v[61]=gatherBits[3]; // 00DC
                                         gatherBits = asuint(InputTexture.GatherRed(BlockSampler, float2(asfloat(v[7]), asfloat(v[8])), int2(0, 2))); // 00E8
                                         v[30]=gatherBits[0]; v[31]=gatherBits[1]; v[32]=gatherBits[2]; v[33]=gatherBits[3]; // 00E8
                                         gatherBits = asuint(InputTexture.GatherGreen(BlockSampler, float2(asfloat(v[7]), asfloat(v[8])), int2(0, 2))); // 00F4
                                         v[46]=gatherBits[0]; v[47]=gatherBits[1]; v[48]=gatherBits[2]; v[49]=gatherBits[3]; // 00F4
                                         gatherBits = asuint(InputTexture.GatherBlue(BlockSampler, float2(asfloat(v[7]), asfloat(v[8])), int2(0, 2))); // 0100
                                         v[62]=gatherBits[0]; v[63]=gatherBits[1]; v[64]=gatherBits[2]; v[65]=gatherBits[3]; // 0100
                                         gatherBits = asuint(InputTexture.GatherRed(BlockSampler, float2(asfloat(v[7]), asfloat(v[8])), int2(2, 2))); // 010C
                                         v[66]=gatherBits[0]; v[67]=gatherBits[1]; v[68]=gatherBits[2]; v[69]=gatherBits[3]; // 010C
                                         gatherBits = asuint(InputTexture.GatherGreen(BlockSampler, float2(asfloat(v[7]), asfloat(v[8])), int2(2, 2))); // 0114
                                         v[70]=gatherBits[0]; v[71]=gatherBits[1]; v[72]=gatherBits[2]; v[73]=gatherBits[3]; // 0114
                                         gatherBits = asuint(InputTexture.GatherBlue(BlockSampler, float2(asfloat(v[7]), asfloat(v[8])), int2(2, 2))); // 011C
                                         v[74]=gatherBits[0]; v[75]=gatherBits[1]; v[76]=gatherBits[2]; v[77]=gatherBits[3]; // 011C
                                         gatherBits = asuint(InputTexture.GatherAlpha(BlockSampler, float2(asfloat(v[7]), asfloat(v[8])), int2(0, 0))); // 0124
                                         v[10]=gatherBits[0]; v[11]=gatherBits[1]; v[12]=gatherBits[2]; v[13]=gatherBits[3]; // 0124
                                         gatherBits = asuint(InputTexture.GatherAlpha(BlockSampler, float2(asfloat(v[7]), asfloat(v[8])), int2(2, 0))); // 012C
                                         v[14]=gatherBits[0]; v[15]=gatherBits[1]; v[16]=gatherBits[2]; v[17]=gatherBits[3]; // 012C
                                         gatherBits = asuint(InputTexture.GatherAlpha(BlockSampler, float2(asfloat(v[7]), asfloat(v[8])), int2(0, 2))); // 0138
                                         v[6]=gatherBits[0]; v[7]=gatherBits[1]; v[8]=gatherBits[2]; v[9]=gatherBits[3]; // 0138
                                         // v_nop (synchronous host lowering) // 0144
                                         s[0] = GuestConstants.z; // 0148
                                         // s_waitcnt (synchronous host lowering) // 0150
                                         m[16] = activeLane && (!isnan(asfloat(s[0])) && !isnan(0.0f) && (asfloat(s[0]) != 0.0f)); // 0158
                                         s[0] = asuint(-22); // 0160
                                         // s_waitcnt (synchronous host lowering) // 0164
                                         if (activeLane) { v[18] = asuint(LegacyMul(asfloat(v[25]), asfloat(v[25]))); } // 0168
                                         // s_waitcnt (synchronous host lowering) // 016C
                                         if (activeLane) { v[19] = asuint(LegacyMul(asfloat(v[41]), asfloat(v[41]))); } // 0170
                                         // s_waitcnt (synchronous host lowering) // 0174
                                         if (activeLane) { v[21] = asuint(LegacyMul(asfloat(v[57]), asfloat(v[57]))); } // 0178
                                         if (activeLane) { v[34] = asuint(LegacyMul(asfloat(v[57]), asfloat(v[41]))); } // 017C
                                         if (activeLane) { v[35] = asuint(LegacyMul(asfloat(v[57]), asfloat(v[25]))); } // 0180
                                         if (activeLane) { v[36] = asuint((asfloat(v[24]) + asfloat(v[25]))); } // 0184
                                         if (activeLane) { v[37] = asuint((asfloat(v[40]) + asfloat(v[41]))); } // 0188
                                         if (activeLane) { v[20] = asuint(mad(asfloat(v[56]), asfloat(v[56]), asfloat(v[21]))); } // 018C
                                         if (activeLane) { v[21] = asuint(LegacyMul(asfloat(v[41]), asfloat(v[25]))); } // 0194
                                         if (activeLane) { v[50] = asuint((asfloat(v[56]) + asfloat(v[57]))); } // 0198
                                         if (activeLane) { v[18] = asuint(mad(asfloat(v[24]), asfloat(v[24]), asfloat(v[18]))); } // 019C
                                         if (activeLane) { v[19] = asuint(mad(asfloat(v[40]), asfloat(v[40]), asfloat(v[19]))); } // 01A0
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[56]), asfloat(v[40]), asfloat(v[34]))); } // 01A4
                                         if (activeLane) { v[21] = asuint(mad(asfloat(v[40]), asfloat(v[24]), asfloat(v[21]))); } // 01A8
                                         if (activeLane) { v[35] = asuint(mad(asfloat(v[56]), asfloat(v[24]), asfloat(v[35]))); } // 01AC
                                         // s_waitcnt (synchronous host lowering) // 01B0
                                         if (activeLane) { v[36] = asuint((asfloat(v[29]) + asfloat(v[36]))); } // 01B4
                                         // s_waitcnt (synchronous host lowering) // 01B8
                                         if (activeLane) { v[37] = asuint((asfloat(v[45]) + asfloat(v[37]))); } // 01BC
                                         // s_waitcnt (synchronous host lowering) // 01C0
                                         if (activeLane) { v[50] = asuint((asfloat(v[61]) + asfloat(v[50]))); } // 01C4
                                         if (activeLane) { v[18] = asuint(mad(asfloat(v[29]), asfloat(v[29]), asfloat(v[18]))); } // 01C8
                                         if (activeLane) { v[19] = asuint(mad(asfloat(v[45]), asfloat(v[45]), asfloat(v[19]))); } // 01CC
                                         if (activeLane) { v[21] = asuint(mad(asfloat(v[45]), asfloat(v[29]), asfloat(v[21]))); } // 01D0
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[61]), asfloat(v[45]), asfloat(v[34]))); } // 01D4
                                         if (activeLane) { v[35] = asuint(mad(asfloat(v[61]), asfloat(v[29]), asfloat(v[35]))); } // 01D8
                                         if (activeLane) { v[36] = asuint((asfloat(v[28]) + asfloat(v[36]))); } // 01DC
                                         if (activeLane) { v[37] = asuint((asfloat(v[44]) + asfloat(v[37]))); } // 01E0
                                         if (activeLane) { v[50] = asuint((asfloat(v[60]) + asfloat(v[50]))); } // 01E4
                                         if (activeLane) { v[20] = asuint(mad(asfloat(v[61]), asfloat(v[61]), asfloat(v[20]))); } // 01E8
                                         if (activeLane) { v[18] = asuint(mad(asfloat(v[28]), asfloat(v[28]), asfloat(v[18]))); } // 01EC
                                         if (activeLane) { v[19] = asuint(mad(asfloat(v[44]), asfloat(v[44]), asfloat(v[19]))); } // 01F0
                                         if (activeLane) { v[21] = asuint(mad(asfloat(v[44]), asfloat(v[28]), asfloat(v[21]))); } // 01F4
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[60]), asfloat(v[44]), asfloat(v[34]))); } // 01F8
                                         if (activeLane) { v[35] = asuint(mad(asfloat(v[60]), asfloat(v[28]), asfloat(v[35]))); } // 01FC
                                         if (activeLane) { v[36] = asuint((asfloat(v[22]) + asfloat(v[36]))); } // 0200
                                         if (activeLane) { v[37] = asuint((asfloat(v[38]) + asfloat(v[37]))); } // 0204
                                         if (activeLane) { v[50] = asuint((asfloat(v[54]) + asfloat(v[50]))); } // 0208
                                         if (activeLane) { v[20] = asuint(mad(asfloat(v[60]), asfloat(v[60]), asfloat(v[20]))); } // 020C
                                         if (activeLane) { v[18] = asuint(mad(asfloat(v[22]), asfloat(v[22]), asfloat(v[18]))); } // 0210
                                         if (activeLane) { v[19] = asuint(mad(asfloat(v[38]), asfloat(v[38]), asfloat(v[19]))); } // 0214
                                         if (activeLane) { v[21] = asuint(mad(asfloat(v[38]), asfloat(v[22]), asfloat(v[21]))); } // 0218
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[54]), asfloat(v[38]), asfloat(v[34]))); } // 021C
                                         if (activeLane) { v[35] = asuint(mad(asfloat(v[54]), asfloat(v[22]), asfloat(v[35]))); } // 0220
                                         if (activeLane) { v[36] = asuint((asfloat(v[23]) + asfloat(v[36]))); } // 0224
                                         if (activeLane) { v[37] = asuint((asfloat(v[39]) + asfloat(v[37]))); } // 0228
                                         if (activeLane) { v[50] = asuint((asfloat(v[55]) + asfloat(v[50]))); } // 022C
                                         if (activeLane) { v[20] = asuint(mad(asfloat(v[54]), asfloat(v[54]), asfloat(v[20]))); } // 0230
                                         if (activeLane) { v[18] = asuint(mad(asfloat(v[23]), asfloat(v[23]), asfloat(v[18]))); } // 0234
                                         if (activeLane) { v[19] = asuint(mad(asfloat(v[39]), asfloat(v[39]), asfloat(v[19]))); } // 0238
                                         if (activeLane) { v[21] = asuint(mad(asfloat(v[39]), asfloat(v[23]), asfloat(v[21]))); } // 023C
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[55]), asfloat(v[39]), asfloat(v[34]))); } // 0240
                                         if (activeLane) { v[35] = asuint(mad(asfloat(v[55]), asfloat(v[23]), asfloat(v[35]))); } // 0244
                                         if (activeLane) { v[36] = asuint((asfloat(v[26]) + asfloat(v[36]))); } // 0248
                                         if (activeLane) { v[37] = asuint((asfloat(v[42]) + asfloat(v[37]))); } // 024C
                                         if (activeLane) { v[50] = asuint((asfloat(v[58]) + asfloat(v[50]))); } // 0250
                                         if (activeLane) { v[20] = asuint(mad(asfloat(v[55]), asfloat(v[55]), asfloat(v[20]))); } // 0254
                                         if (activeLane) { v[18] = asuint(mad(asfloat(v[26]), asfloat(v[26]), asfloat(v[18]))); } // 0258
                                         if (activeLane) { v[19] = asuint(mad(asfloat(v[42]), asfloat(v[42]), asfloat(v[19]))); } // 025C
                                         if (activeLane) { v[21] = asuint(mad(asfloat(v[42]), asfloat(v[26]), asfloat(v[21]))); } // 0260
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[58]), asfloat(v[42]), asfloat(v[34]))); } // 0264
                                         if (activeLane) { v[35] = asuint(mad(asfloat(v[58]), asfloat(v[26]), asfloat(v[35]))); } // 0268
                                         if (activeLane) { v[36] = asuint((asfloat(v[27]) + asfloat(v[36]))); } // 026C
                                         if (activeLane) { v[37] = asuint((asfloat(v[43]) + asfloat(v[37]))); } // 0270
                                         if (activeLane) { v[50] = asuint((asfloat(v[59]) + asfloat(v[50]))); } // 0274
                                         if (activeLane) { v[20] = asuint(mad(asfloat(v[58]), asfloat(v[58]), asfloat(v[20]))); } // 0278
                                         if (activeLane) { v[18] = asuint(mad(asfloat(v[27]), asfloat(v[27]), asfloat(v[18]))); } // 027C
                                         if (activeLane) { v[19] = asuint(mad(asfloat(v[43]), asfloat(v[43]), asfloat(v[19]))); } // 0280
                                         if (activeLane) { v[21] = asuint(mad(asfloat(v[43]), asfloat(v[27]), asfloat(v[21]))); } // 0284
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[59]), asfloat(v[43]), asfloat(v[34]))); } // 0288
                                         if (activeLane) { v[35] = asuint(mad(asfloat(v[59]), asfloat(v[27]), asfloat(v[35]))); } // 028C
                                         // s_waitcnt (synchronous host lowering) // 0290
                                         if (activeLane) { v[36] = asuint((asfloat(v[33]) + asfloat(v[36]))); } // 0294
                                         // s_waitcnt (synchronous host lowering) // 0298
                                         if (activeLane) { v[37] = asuint((asfloat(v[49]) + asfloat(v[37]))); } // 029C
                                         // s_waitcnt (synchronous host lowering) // 02A0
                                         if (activeLane) { v[50] = asuint((asfloat(v[65]) + asfloat(v[50]))); } // 02A4
                                         if (activeLane) { v[20] = asuint(mad(asfloat(v[59]), asfloat(v[59]), asfloat(v[20]))); } // 02A8
                                         if (activeLane) { v[18] = asuint(mad(asfloat(v[33]), asfloat(v[33]), asfloat(v[18]))); } // 02AC
                                         if (activeLane) { v[19] = asuint(mad(asfloat(v[49]), asfloat(v[49]), asfloat(v[19]))); } // 02B0
                                         if (activeLane) { v[21] = asuint(mad(asfloat(v[49]), asfloat(v[33]), asfloat(v[21]))); } // 02B4
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[65]), asfloat(v[49]), asfloat(v[34]))); } // 02B8
                                         if (activeLane) { v[35] = asuint(mad(asfloat(v[65]), asfloat(v[33]), asfloat(v[35]))); } // 02BC
                                         if (activeLane) { v[36] = asuint((asfloat(v[32]) + asfloat(v[36]))); } // 02C0
                                         if (activeLane) { v[37] = asuint((asfloat(v[48]) + asfloat(v[37]))); } // 02C4
                                         if (activeLane) { v[50] = asuint((asfloat(v[64]) + asfloat(v[50]))); } // 02C8
                                         if (activeLane) { v[20] = asuint(mad(asfloat(v[65]), asfloat(v[65]), asfloat(v[20]))); } // 02CC
                                         if (activeLane) { v[18] = asuint(mad(asfloat(v[32]), asfloat(v[32]), asfloat(v[18]))); } // 02D0
                                         if (activeLane) { v[19] = asuint(mad(asfloat(v[48]), asfloat(v[48]), asfloat(v[19]))); } // 02D4
                                         if (activeLane) { v[21] = asuint(mad(asfloat(v[48]), asfloat(v[32]), asfloat(v[21]))); } // 02D8
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[64]), asfloat(v[48]), asfloat(v[34]))); } // 02DC
                                         if (activeLane) { v[35] = asuint(mad(asfloat(v[64]), asfloat(v[32]), asfloat(v[35]))); } // 02E0
                                         // s_waitcnt (synchronous host lowering) // 02E4
                                         if (activeLane) { v[36] = asuint((asfloat(v[69]) + asfloat(v[36]))); } // 02E8
                                         // s_waitcnt (synchronous host lowering) // 02EC
                                         if (activeLane) { v[37] = asuint((asfloat(v[73]) + asfloat(v[37]))); } // 02F0
                                         // s_waitcnt (synchronous host lowering) // 02F4
                                         if (activeLane) { v[50] = asuint((asfloat(v[77]) + asfloat(v[50]))); } // 02F8
                                         if (activeLane) { v[20] = asuint(mad(asfloat(v[64]), asfloat(v[64]), asfloat(v[20]))); } // 02FC
                                         if (activeLane) { v[18] = asuint(mad(asfloat(v[69]), asfloat(v[69]), asfloat(v[18]))); } // 0300
                                         if (activeLane) { v[19] = asuint(mad(asfloat(v[73]), asfloat(v[73]), asfloat(v[19]))); } // 0304
                                         if (activeLane) { v[21] = asuint(mad(asfloat(v[73]), asfloat(v[69]), asfloat(v[21]))); } // 0308
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[77]), asfloat(v[73]), asfloat(v[34]))); } // 030C
                                         if (activeLane) { v[35] = asuint(mad(asfloat(v[77]), asfloat(v[69]), asfloat(v[35]))); } // 0310
                                         if (activeLane) { v[36] = asuint((asfloat(v[68]) + asfloat(v[36]))); } // 0314
                                         if (activeLane) { v[37] = asuint((asfloat(v[72]) + asfloat(v[37]))); } // 0318
                                         if (activeLane) { v[50] = asuint((asfloat(v[76]) + asfloat(v[50]))); } // 031C
                                         if (activeLane) { v[20] = asuint(mad(asfloat(v[77]), asfloat(v[77]), asfloat(v[20]))); } // 0320
                                         if (activeLane) { v[18] = asuint(mad(asfloat(v[68]), asfloat(v[68]), asfloat(v[18]))); } // 0324
                                         if (activeLane) { v[19] = asuint(mad(asfloat(v[72]), asfloat(v[72]), asfloat(v[19]))); } // 0328
                                         if (activeLane) { v[21] = asuint(mad(asfloat(v[72]), asfloat(v[68]), asfloat(v[21]))); } // 032C
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[76]), asfloat(v[72]), asfloat(v[34]))); } // 0330
                                         if (activeLane) { v[35] = asuint(mad(asfloat(v[76]), asfloat(v[68]), asfloat(v[35]))); } // 0334
                                         if (activeLane) { v[36] = asuint((asfloat(v[30]) + asfloat(v[36]))); } // 0338
                                         if (activeLane) { v[37] = asuint((asfloat(v[46]) + asfloat(v[37]))); } // 033C
                                         if (activeLane) { v[50] = asuint((asfloat(v[62]) + asfloat(v[50]))); } // 0340
                                         if (activeLane) { v[20] = asuint(mad(asfloat(v[76]), asfloat(v[76]), asfloat(v[20]))); } // 0344
                                         if (activeLane) { v[18] = asuint(mad(asfloat(v[30]), asfloat(v[30]), asfloat(v[18]))); } // 0348
                                         if (activeLane) { v[19] = asuint(mad(asfloat(v[46]), asfloat(v[46]), asfloat(v[19]))); } // 034C
                                         if (activeLane) { v[21] = asuint(mad(asfloat(v[46]), asfloat(v[30]), asfloat(v[21]))); } // 0350
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[62]), asfloat(v[46]), asfloat(v[34]))); } // 0354
                                         if (activeLane) { v[35] = asuint(mad(asfloat(v[62]), asfloat(v[30]), asfloat(v[35]))); } // 0358
                                         if (activeLane) { v[36] = asuint((asfloat(v[31]) + asfloat(v[36]))); } // 035C
                                         if (activeLane) { v[37] = asuint((asfloat(v[47]) + asfloat(v[37]))); } // 0360
                                         if (activeLane) { v[50] = asuint((asfloat(v[63]) + asfloat(v[50]))); } // 0364
                                         if (activeLane) { v[20] = asuint(mad(asfloat(v[62]), asfloat(v[62]), asfloat(v[20]))); } // 0368
                                         if (activeLane) { v[18] = asuint(mad(asfloat(v[31]), asfloat(v[31]), asfloat(v[18]))); } // 036C
                                         if (activeLane) { v[19] = asuint(mad(asfloat(v[47]), asfloat(v[47]), asfloat(v[19]))); } // 0370
                                         if (activeLane) { v[21] = asuint(mad(asfloat(v[47]), asfloat(v[31]), asfloat(v[21]))); } // 0374
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[63]), asfloat(v[47]), asfloat(v[34]))); } // 0378
                                         if (activeLane) { v[35] = asuint(mad(asfloat(v[63]), asfloat(v[31]), asfloat(v[35]))); } // 037C
                                         if (activeLane) { v[36] = asuint((asfloat(v[66]) + asfloat(v[36]))); } // 0380
                                         if (activeLane) { v[37] = asuint((asfloat(v[70]) + asfloat(v[37]))); } // 0384
                                         if (activeLane) { v[50] = asuint((asfloat(v[74]) + asfloat(v[50]))); } // 0388
                                         if (activeLane) { v[20] = asuint(mad(asfloat(v[63]), asfloat(v[63]), asfloat(v[20]))); } // 038C
                                         if (activeLane) { v[18] = asuint(mad(asfloat(v[66]), asfloat(v[66]), asfloat(v[18]))); } // 0390
                                         if (activeLane) { v[19] = asuint(mad(asfloat(v[70]), asfloat(v[70]), asfloat(v[19]))); } // 0394
                                         if (activeLane) { v[21] = asuint(mad(asfloat(v[70]), asfloat(v[66]), asfloat(v[21]))); } // 0398
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[74]), asfloat(v[70]), asfloat(v[34]))); } // 039C
                                         if (activeLane) { v[35] = asuint(mad(asfloat(v[74]), asfloat(v[66]), asfloat(v[35]))); } // 03A0
                                         if (activeLane) { v[36] = asuint((asfloat(v[67]) + asfloat(v[36]))); } // 03A4
                                         if (activeLane) { v[37] = asuint((asfloat(v[71]) + asfloat(v[37]))); } // 03A8
                                         if (activeLane) { v[50] = asuint((asfloat(v[75]) + asfloat(v[50]))); } // 03AC
                                         if (activeLane) { v[20] = asuint(mad(asfloat(v[74]), asfloat(v[74]), asfloat(v[20]))); } // 03B0
                                         if (activeLane) { v[18] = asuint(mad(asfloat(v[67]), asfloat(v[67]), asfloat(v[18]))); } // 03B4
                                         if (activeLane) { v[51] = asuint(LegacyMul(asfloat(0x3d800000u), asfloat(v[36]))); } // 03B8
                                         if (activeLane) { v[35] = asuint(mad(asfloat(v[75]), asfloat(v[67]), asfloat(v[35]))); } // 03C0
                                         if (activeLane) { v[19] = asuint(mad(asfloat(v[71]), asfloat(v[71]), asfloat(v[19]))); } // 03C4
                                         if (activeLane) { v[52] = asuint(LegacyMul(asfloat(0x3d800000u), asfloat(v[37]))); } // 03C8
                                         if (activeLane) { v[21] = asuint(mad(asfloat(v[71]), asfloat(v[67]), asfloat(v[21]))); } // 03D0
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[75]), asfloat(v[71]), asfloat(v[34]))); } // 03D4
                                         if (activeLane) { v[53] = asuint(LegacyMul(asfloat(0x3d800000u), asfloat(v[50]))); } // 03D8
                                         if (activeLane) { v[20] = asuint(mad(asfloat(v[75]), asfloat(v[75]), asfloat(v[20]))); } // 03E0
                                         if (activeLane) { v[18] = asuint(mad(asfloat(v[36]), -asfloat(v[51]), asfloat(v[18]))); } // 03E4
                                         if (activeLane) { v[21] = asuint(mad(asfloat(v[36]), -asfloat(v[52]), asfloat(v[21]))); } // 03EC
                                         if (activeLane) { v[19] = asuint(mad(asfloat(v[37]), -asfloat(v[52]), asfloat(v[19]))); } // 03F4
                                         if (activeLane) { v[35] = asuint(mad(asfloat(v[51]), -asfloat(v[50]), asfloat(v[35]))); } // 03FC
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[37]), -asfloat(v[53]), asfloat(v[34]))); } // 0404
                                         if (activeLane) { v[20] = asuint(mad(asfloat(v[50]), -asfloat(v[53]), asfloat(v[20]))); } // 040C
                                         if (activeLane) { v[78] = asuint(mad(asfloat(0x3f666666u), asfloat(v[18]), asfloat(v[21]))); } // 0414
                                         if (activeLane) { v[79] = asuint(mad(asfloat(0x3f666666u), asfloat(v[21]), asfloat(v[19]))); } // 0420
                                         if (activeLane) { v[92] = v[25]; } // 042C
                                         if (activeLane) { v[80] = asuint(mad(asfloat(0x3f666666u), asfloat(v[35]), asfloat(v[34]))); } // 0430
                                         if (activeLane) { v[93] = v[24]; } // 043C
                                         if (activeLane) { v[78] = asuint(mad(asfloat(0x3f333333u), asfloat(v[35]), asfloat(v[78]))); } // 0440
                                         if (activeLane) { v[79] = asuint(mad(asfloat(0x3f333333u), asfloat(v[34]), asfloat(v[79]))); } // 0448
                                         if (activeLane) { v[94] = v[29]; } // 0450
                                         if (activeLane) { v[80] = asuint(mad(asfloat(0x3f333333u), asfloat(v[20]), asfloat(v[80]))); } // 0454
                                         if (activeLane) { v[95] = v[28]; } // 045C
                                         if (activeLane) { v[83] = (0x7fffffffu & v[78]); } // 0460
                                         if (activeLane) { v[82] = (0x7fffffffu & v[79]); } // 0468
                                         if (activeLane) { v[96] = v[22]; } // 0470
                                         if (activeLane) { v[81] = (0x7fffffffu & v[80]); } // 0474
                                         if (activeLane) { v[97] = v[23]; } // 047C
                                         if (activeLane) { v[98] = v[26]; } // 0480
                                         if (activeLane) { v[99] = v[27]; } // 0484
                                         if (activeLane) { v[100] = v[33]; } // 0488
                                         if (activeLane) { v[81] = asuint(max(max(asfloat(v[83]), asfloat(v[82])), asfloat(v[81]))); } // 048C
                                         if (activeLane) { v[101] = v[32]; } // 0494
                                         if (activeLane) { v[102] = v[69]; } // 0498
                                         if (activeLane) { v[103] = v[68]; } // 049C
                                         if (activeLane) { v[104] = v[30]; } // 04A0
                                         if (activeLane) { v[82] = asuint(rcp(asfloat(v[81]))); } // 04A4
                                         vcc = activeLane && (0.0f < asfloat(v[81])); // 04A8
                                         if (activeLane) { v[105] = v[31]; } // 04AC
                                         if (activeLane) { v[106] = v[66]; } // 04B0
                                         if (activeLane) { v[107] = v[67]; } // 04B4
                                         if (activeLane) { v[108] = v[41]; } // 04B8
                                         if (activeLane) { v[109] = v[40]; } // 04BC
                                         if (activeLane) { v[110] = v[45]; } // 04C0
                                         if (activeLane) { v[111] = v[44]; } // 04C4
                                         if (activeLane) { v[112] = v[38]; } // 04C8
                                         if (activeLane) { v[81] = asuint(LegacyMul(asfloat(v[78]), asfloat(v[82]))); } // 04CC
                                         if (activeLane) { v[83] = asuint(LegacyMul(asfloat(v[79]), asfloat(v[82]))); } // 04D0
                                         if (activeLane) { v[82] = asuint(LegacyMul(asfloat(v[80]), asfloat(v[82]))); } // 04D4
                                         if (activeLane) { v[113] = v[39]; } // 04D8
                                         if (activeLane) { v[114] = v[42]; } // 04DC
                                         if (activeLane) { v[78] = (vcc ? v[81] : v[78]); } // 04E0
                                         if (activeLane) { v[79] = (vcc ? v[83] : v[79]); } // 04E4
                                         if (activeLane) { v[80] = (vcc ? v[82] : v[80]); } // 04E8
                                         if (activeLane) { v[115] = v[43]; } // 04EC
                                         if (activeLane) { v[116] = v[49]; } // 04F0
                                         if (activeLane) { v[81] = asuint(LegacyMul(asfloat(v[78]), asfloat(v[18]))); } // 04F4
                                         if (activeLane) { v[82] = asuint(LegacyMul(asfloat(v[78]), asfloat(v[21]))); } // 04F8
                                         if (activeLane) { v[78] = asuint(LegacyMul(asfloat(v[78]), asfloat(v[35]))); } // 04FC
                                         if (activeLane) { v[117] = v[48]; } // 0500
                                         if (activeLane) { v[118] = v[73]; } // 0504
                                         if (activeLane) { v[81] = asuint(mad(asfloat(v[79]), asfloat(v[21]), asfloat(v[81]))); } // 0508
                                         if (activeLane) { v[82] = asuint(mad(asfloat(v[79]), asfloat(v[19]), asfloat(v[82]))); } // 050C
                                         if (activeLane) { v[78] = asuint(mad(asfloat(v[79]), asfloat(v[34]), asfloat(v[78]))); } // 0510
                                         if (activeLane) { v[119] = v[72]; } // 0514
                                         if (activeLane) { v[120] = v[46]; } // 0518
                                         if (activeLane) { v[81] = asuint(mad(asfloat(v[80]), asfloat(v[35]), asfloat(v[81]))); } // 051C
                                         if (activeLane) { v[82] = asuint(mad(asfloat(v[80]), asfloat(v[34]), asfloat(v[82]))); } // 0520
                                         if (activeLane) { v[78] = asuint(mad(asfloat(v[80]), asfloat(v[20]), asfloat(v[78]))); } // 0524
                                         if (activeLane) { v[121] = v[47]; } // 0528
                                         if (activeLane) { v[122] = v[70]; } // 052C
                                         if (activeLane) { v[83] = (0x7fffffffu & v[81]); } // 0530
                                         if (activeLane) { v[80] = (0x7fffffffu & v[82]); } // 0538
                                         if (activeLane) { v[79] = (0x7fffffffu & v[78]); } // 0540
                                         if (activeLane) { v[123] = v[71]; } // 0548
                                         if (activeLane) { v[124] = v[57]; } // 054C
                                         if (activeLane) { v[125] = v[56]; } // 0550
                                         if (activeLane) { v[126] = v[61]; } // 0554
                                         if (activeLane) { v[79] = asuint(max(max(asfloat(v[83]), asfloat(v[80])), asfloat(v[79]))); } // 0558
                                         if (activeLane) { v[127] = v[60]; } // 0560
                                         if (activeLane) { v[128] = v[54]; } // 0564
                                         if (activeLane) { v[129] = v[55]; } // 0568
                                         if (activeLane) { v[130] = v[58]; } // 056C
                                         if (activeLane) { v[80] = asuint(rcp(asfloat(v[79]))); } // 0570
                                         vcc = activeLane && (0.0f < asfloat(v[79])); // 0574
                                         if (activeLane) { v[131] = v[59]; } // 0578
                                         if (activeLane) { v[132] = v[65]; } // 057C
                                         if (activeLane) { v[133] = v[64]; } // 0580
                                         if (activeLane) { v[134] = v[77]; } // 0584
                                         if (activeLane) { v[135] = v[76]; } // 0588
                                         if (activeLane) { v[136] = v[62]; } // 058C
                                         if (activeLane) { v[137] = v[63]; } // 0590
                                         if (activeLane) { v[138] = v[74]; } // 0594
                                         if (activeLane) { v[79] = asuint(LegacyMul(asfloat(v[81]), asfloat(v[80]))); } // 0598
                                         if (activeLane) { v[83] = asuint(LegacyMul(asfloat(v[82]), asfloat(v[80]))); } // 059C
                                         if (activeLane) { v[80] = asuint(LegacyMul(asfloat(v[78]), asfloat(v[80]))); } // 05A0
                                         if (activeLane) { v[139] = v[75]; } // 05A4
                                         if (activeLane) { v[79] = (vcc ? v[79] : v[81]); } // 05A8
                                         if (activeLane) { v[81] = (vcc ? v[83] : v[82]); } // 05AC
                                         if (activeLane) { v[78] = (vcc ? v[80] : v[78]); } // 05B0
                                         if (activeLane) { v[80] = asuint(mad(asfloat(0xbd800000u), asfloat(v[50]), asfloat(v[60]))); } // 05B4
                                         if (activeLane) { v[18] = asuint(LegacyMul(asfloat(v[79]), asfloat(v[18]))); } // 05C0
                                         if (activeLane) { v[18] = asuint(mad(asfloat(v[81]), asfloat(v[21]), asfloat(v[18]))); } // 05C4
                                         if (activeLane) { v[21] = asuint(LegacyMul(asfloat(v[79]), asfloat(v[21]))); } // 05C8
                                         if (activeLane) { v[18] = asuint(mad(asfloat(v[78]), asfloat(v[35]), asfloat(v[18]))); } // 05CC
                                         if (activeLane) { v[19] = asuint(mad(asfloat(v[81]), asfloat(v[19]), asfloat(v[21]))); } // 05D0
                                         if (activeLane) { v[21] = asuint(LegacyMul(asfloat(v[79]), asfloat(v[35]))); } // 05D8
                                         if (activeLane) { v[79] = asuint(mad(asfloat(0xbd800000u), asfloat(v[50]), asfloat(v[61]))); } // 05DC
                                         if (activeLane) { v[35] = (0x7fffffffu & v[18]); } // 05E8
                                         if (activeLane) { v[19] = asuint(mad(asfloat(v[78]), asfloat(v[34]), asfloat(v[19]))); } // 05F0
                                         if (activeLane) { v[21] = asuint(mad(asfloat(v[81]), asfloat(v[34]), asfloat(v[21]))); } // 05F4
                                         if (activeLane) { v[34] = (0x7fffffffu & v[19]); } // 05F8
                                         if (activeLane) { v[20] = asuint(mad(asfloat(v[78]), asfloat(v[20]), asfloat(v[21]))); } // 0600
                                         if (activeLane) { v[78] = asuint(mad(asfloat(0xbd800000u), asfloat(v[50]), asfloat(v[56]))); } // 0608
                                         if (activeLane) { v[21] = (0x7fffffffu & v[20]); } // 0614
                                         if (activeLane) { v[21] = asuint(max(max(asfloat(v[35]), asfloat(v[34])), asfloat(v[21]))); } // 061C
                                         if (activeLane) { v[34] = asuint(rcp(asfloat(v[21]))); } // 0624
                                         vcc = activeLane && (0.0f < asfloat(v[21])); // 0628
                                         if (activeLane) { v[21] = asuint(LegacyMul(asfloat(v[18]), asfloat(v[34]))); } // 062C
                                         if (activeLane) { v[35] = asuint(LegacyMul(asfloat(v[19]), asfloat(v[34]))); } // 0630
                                         if (activeLane) { v[34] = asuint(LegacyMul(asfloat(v[20]), asfloat(v[34]))); } // 0634
                                         if (activeLane) { v[18] = (vcc ? v[21] : v[18]); } // 0638
                                         if (activeLane) { v[19] = (vcc ? v[35] : v[19]); } // 063C
                                         if (activeLane) { v[20] = (vcc ? v[34] : v[20]); } // 0640
                                         if (activeLane) { v[35] = asuint(mad(asfloat(0xbd800000u), asfloat(v[50]), asfloat(v[57]))); } // 0644
                                         if (activeLane) { v[21] = asuint(LegacyMul(asfloat(v[18]), asfloat(v[18]))); } // 0650
                                         if (activeLane) { v[21] = asuint(mad(asfloat(v[19]), asfloat(v[19]), asfloat(v[21]))); } // 0654
                                         if (activeLane) { v[21] = asuint(mad(asfloat(v[20]), asfloat(v[20]), asfloat(v[21]))); } // 0658
                                         if (activeLane) { v[34] = asuint(rsqrt(asfloat(v[21]))); } // 065C
                                         if (activeLane) { v[21] = asuint(sqrt(asfloat(v[21]))); } // 0660
                                         if (activeLane) { v[19] = asuint(LegacyMul(asfloat(v[19]), asfloat(v[34]))); } // 0664
                                         if (activeLane) { v[18] = asuint(LegacyMul(asfloat(v[18]), asfloat(v[34]))); } // 0668
                                         if (activeLane) { v[20] = asuint(LegacyMul(asfloat(v[20]), asfloat(v[34]))); } // 066C
                                         if (activeLane) { v[34] = asuint(mad(asfloat(0xbd800000u), asfloat(v[37]), asfloat(v[41]))); } // 0670
                                         vcc = activeLane && (0.0f < asfloat(v[21])); // 067C
                                         if (activeLane) { v[21] = asuint(mad(asfloat(0xbd800000u), asfloat(v[36]), asfloat(v[25]))); } // 0680
                                         if (activeLane) { v[19] = (vcc ? v[19] : v[52]); } // 068C
                                         if (activeLane) { v[18] = (vcc ? v[18] : v[51]); } // 0690
                                         if (activeLane) { v[20] = (vcc ? v[20] : v[53]); } // 0694
                                         if (activeLane) { v[34] = asuint(LegacyMul(asfloat(v[34]), asfloat(v[19]))); } // 0698
                                         if (activeLane) { v[21] = asuint(mad(asfloat(v[21]), asfloat(v[18]), asfloat(v[34]))); } // 069C
                                         if (activeLane) { v[34] = asuint(mad(asfloat(0xbd800000u), asfloat(v[36]), asfloat(v[24]))); } // 06A4
                                         if (activeLane) { v[21] = asuint(mad(asfloat(v[35]), asfloat(v[20]), asfloat(v[21]))); } // 06B0
                                         if (activeLane) { v[35] = asuint(mad(asfloat(0xbd800000u), asfloat(v[37]), asfloat(v[40]))); } // 06B4
                                         if (activeLane) { v[35] = asuint(LegacyMul(asfloat(v[35]), asfloat(v[19]))); } // 06C0
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[34]), asfloat(v[18]), asfloat(v[35]))); } // 06C4
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[78]), asfloat(v[20]), asfloat(v[34]))); } // 06CC
                                         if (activeLane) { v[78] = asuint(mad(asfloat(0xbd800000u), asfloat(v[37]), asfloat(v[45]))); } // 06D0
                                         if (activeLane) { v[35] = asuint(min(asfloat(v[21]), asfloat(v[34]))); } // 06DC
                                         if (activeLane) { v[21] = asuint(max(asfloat(v[21]), asfloat(v[34]))); } // 06E0
                                         if (activeLane) { v[34] = asuint(mad(asfloat(0xbd800000u), asfloat(v[36]), asfloat(v[29]))); } // 06E4
                                         if (activeLane) { v[78] = asuint(LegacyMul(asfloat(v[78]), asfloat(v[19]))); } // 06F0
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[34]), asfloat(v[18]), asfloat(v[78]))); } // 06F4
                                         if (activeLane) { v[78] = asuint(mad(asfloat(0xbd800000u), asfloat(v[36]), asfloat(v[28]))); } // 06FC
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[79]), asfloat(v[20]), asfloat(v[34]))); } // 0708
                                         if (activeLane) { v[79] = asuint(mad(asfloat(0xbd800000u), asfloat(v[37]), asfloat(v[44]))); } // 070C
                                         if (activeLane) { v[79] = asuint(LegacyMul(asfloat(v[79]), asfloat(v[19]))); } // 0718
                                         if (activeLane) { v[78] = asuint(mad(asfloat(v[78]), asfloat(v[18]), asfloat(v[79]))); } // 071C
                                         if (activeLane) { v[79] = asuint(mad(asfloat(0xbd800000u), asfloat(v[50]), asfloat(v[54]))); } // 0724
                                         if (activeLane) { v[78] = asuint(mad(asfloat(v[80]), asfloat(v[20]), asfloat(v[78]))); } // 0730
                                         if (activeLane) { v[80] = asuint(mad(asfloat(0xbd800000u), asfloat(v[50]), asfloat(v[55]))); } // 0734
                                         if (activeLane) { v[35] = asuint(min(min(asfloat(v[35]), asfloat(v[34])), asfloat(v[78]))); } // 0740
                                         if (activeLane) { v[21] = asuint(max(max(asfloat(v[21]), asfloat(v[34])), asfloat(v[78]))); } // 0748
                                         if (activeLane) { v[78] = asuint(mad(asfloat(0xbd800000u), asfloat(v[37]), asfloat(v[38]))); } // 0750
                                         if (activeLane) { v[34] = asuint(mad(asfloat(0xbd800000u), asfloat(v[36]), asfloat(v[22]))); } // 075C
                                         if (activeLane) { v[78] = asuint(LegacyMul(asfloat(v[78]), asfloat(v[19]))); } // 0768
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[34]), asfloat(v[18]), asfloat(v[78]))); } // 076C
                                         if (activeLane) { v[78] = asuint(mad(asfloat(0xbd800000u), asfloat(v[36]), asfloat(v[23]))); } // 0774
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[79]), asfloat(v[20]), asfloat(v[34]))); } // 0780
                                         if (activeLane) { v[79] = asuint(mad(asfloat(0xbd800000u), asfloat(v[37]), asfloat(v[39]))); } // 0784
                                         if (activeLane) { v[79] = asuint(LegacyMul(asfloat(v[79]), asfloat(v[19]))); } // 0790
                                         if (activeLane) { v[78] = asuint(mad(asfloat(v[78]), asfloat(v[18]), asfloat(v[79]))); } // 0794
                                         if (activeLane) { v[79] = asuint(mad(asfloat(0xbd800000u), asfloat(v[50]), asfloat(v[58]))); } // 079C
                                         if (activeLane) { v[78] = asuint(mad(asfloat(v[80]), asfloat(v[20]), asfloat(v[78]))); } // 07A8
                                         if (activeLane) { v[80] = asuint(mad(asfloat(0xbd800000u), asfloat(v[50]), asfloat(v[59]))); } // 07AC
                                         if (activeLane) { v[35] = asuint(min(min(asfloat(v[35]), asfloat(v[34])), asfloat(v[78]))); } // 07B8
                                         if (activeLane) { v[21] = asuint(max(max(asfloat(v[21]), asfloat(v[34])), asfloat(v[78]))); } // 07C0
                                         if (activeLane) { v[78] = asuint(mad(asfloat(0xbd800000u), asfloat(v[37]), asfloat(v[42]))); } // 07C8
                                         if (activeLane) { v[34] = asuint(mad(asfloat(0xbd800000u), asfloat(v[36]), asfloat(v[26]))); } // 07D4
                                         if (activeLane) { v[78] = asuint(LegacyMul(asfloat(v[78]), asfloat(v[19]))); } // 07E0
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[34]), asfloat(v[18]), asfloat(v[78]))); } // 07E4
                                         if (activeLane) { v[78] = asuint(mad(asfloat(0xbd800000u), asfloat(v[36]), asfloat(v[27]))); } // 07EC
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[79]), asfloat(v[20]), asfloat(v[34]))); } // 07F8
                                         if (activeLane) { v[79] = asuint(mad(asfloat(0xbd800000u), asfloat(v[37]), asfloat(v[43]))); } // 07FC
                                         if (activeLane) { v[79] = asuint(LegacyMul(asfloat(v[79]), asfloat(v[19]))); } // 0808
                                         if (activeLane) { v[78] = asuint(mad(asfloat(v[78]), asfloat(v[18]), asfloat(v[79]))); } // 080C
                                         if (activeLane) { v[79] = asuint(mad(asfloat(0xbd800000u), asfloat(v[50]), asfloat(v[65]))); } // 0814
                                         if (activeLane) { v[78] = asuint(mad(asfloat(v[80]), asfloat(v[20]), asfloat(v[78]))); } // 0820
                                         if (activeLane) { v[80] = asuint(mad(asfloat(0xbd800000u), asfloat(v[50]), asfloat(v[64]))); } // 0824
                                         if (activeLane) { v[35] = asuint(min(min(asfloat(v[35]), asfloat(v[34])), asfloat(v[78]))); } // 0830
                                         if (activeLane) { v[21] = asuint(max(max(asfloat(v[21]), asfloat(v[34])), asfloat(v[78]))); } // 0838
                                         if (activeLane) { v[78] = asuint(mad(asfloat(0xbd800000u), asfloat(v[37]), asfloat(v[49]))); } // 0840
                                         if (activeLane) { v[34] = asuint(mad(asfloat(0xbd800000u), asfloat(v[36]), asfloat(v[33]))); } // 084C
                                         if (activeLane) { v[78] = asuint(LegacyMul(asfloat(v[78]), asfloat(v[19]))); } // 0858
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[34]), asfloat(v[18]), asfloat(v[78]))); } // 085C
                                         if (activeLane) { v[78] = asuint(mad(asfloat(0xbd800000u), asfloat(v[36]), asfloat(v[32]))); } // 0864
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[79]), asfloat(v[20]), asfloat(v[34]))); } // 0870
                                         if (activeLane) { v[79] = asuint(mad(asfloat(0xbd800000u), asfloat(v[37]), asfloat(v[48]))); } // 0874
                                         if (activeLane) { v[79] = asuint(LegacyMul(asfloat(v[79]), asfloat(v[19]))); } // 0880
                                         if (activeLane) { v[78] = asuint(mad(asfloat(v[78]), asfloat(v[18]), asfloat(v[79]))); } // 0884
                                         if (activeLane) { v[79] = asuint(mad(asfloat(0xbd800000u), asfloat(v[50]), asfloat(v[77]))); } // 088C
                                         if (activeLane) { v[78] = asuint(mad(asfloat(v[80]), asfloat(v[20]), asfloat(v[78]))); } // 0898
                                         if (activeLane) { v[80] = asuint(mad(asfloat(0xbd800000u), asfloat(v[50]), asfloat(v[76]))); } // 089C
                                         if (activeLane) { v[35] = asuint(min(min(asfloat(v[35]), asfloat(v[34])), asfloat(v[78]))); } // 08A8
                                         if (activeLane) { v[21] = asuint(max(max(asfloat(v[21]), asfloat(v[34])), asfloat(v[78]))); } // 08B0
                                         if (activeLane) { v[78] = asuint(mad(asfloat(0xbd800000u), asfloat(v[37]), asfloat(v[73]))); } // 08B8
                                         if (activeLane) { v[34] = asuint(mad(asfloat(0xbd800000u), asfloat(v[36]), asfloat(v[69]))); } // 08C4
                                         if (activeLane) { v[78] = asuint(LegacyMul(asfloat(v[78]), asfloat(v[19]))); } // 08D0
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[34]), asfloat(v[18]), asfloat(v[78]))); } // 08D4
                                         if (activeLane) { v[78] = asuint(mad(asfloat(0xbd800000u), asfloat(v[36]), asfloat(v[68]))); } // 08DC
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[79]), asfloat(v[20]), asfloat(v[34]))); } // 08E8
                                         if (activeLane) { v[79] = asuint(mad(asfloat(0xbd800000u), asfloat(v[37]), asfloat(v[72]))); } // 08EC
                                         if (activeLane) { v[79] = asuint(LegacyMul(asfloat(v[79]), asfloat(v[19]))); } // 08F8
                                         if (activeLane) { v[78] = asuint(mad(asfloat(v[78]), asfloat(v[18]), asfloat(v[79]))); } // 08FC
                                         if (activeLane) { v[79] = asuint(mad(asfloat(0xbd800000u), asfloat(v[50]), asfloat(v[62]))); } // 0904
                                         if (activeLane) { v[78] = asuint(mad(asfloat(v[80]), asfloat(v[20]), asfloat(v[78]))); } // 0910
                                         if (activeLane) { v[80] = asuint(mad(asfloat(0xbd800000u), asfloat(v[50]), asfloat(v[63]))); } // 0914
                                         if (activeLane) { v[35] = asuint(min(min(asfloat(v[35]), asfloat(v[34])), asfloat(v[78]))); } // 0920
                                         if (activeLane) { v[21] = asuint(max(max(asfloat(v[21]), asfloat(v[34])), asfloat(v[78]))); } // 0928
                                         if (activeLane) { v[78] = asuint(mad(asfloat(0xbd800000u), asfloat(v[37]), asfloat(v[46]))); } // 0930
                                         if (activeLane) { v[34] = asuint(mad(asfloat(0xbd800000u), asfloat(v[36]), asfloat(v[30]))); } // 093C
                                         if (activeLane) { v[78] = asuint(LegacyMul(asfloat(v[78]), asfloat(v[19]))); } // 0948
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[34]), asfloat(v[18]), asfloat(v[78]))); } // 094C
                                         if (activeLane) { v[78] = asuint(mad(asfloat(0xbd800000u), asfloat(v[36]), asfloat(v[31]))); } // 0954
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[79]), asfloat(v[20]), asfloat(v[34]))); } // 0960
                                         if (activeLane) { v[79] = asuint(mad(asfloat(0xbd800000u), asfloat(v[37]), asfloat(v[47]))); } // 0964
                                         if (activeLane) { v[79] = asuint(LegacyMul(asfloat(v[79]), asfloat(v[19]))); } // 0970
                                         if (activeLane) { v[78] = asuint(mad(asfloat(v[78]), asfloat(v[18]), asfloat(v[79]))); } // 0974
                                         if (activeLane) { v[79] = asuint(mad(asfloat(0xbd800000u), asfloat(v[50]), asfloat(v[74]))); } // 097C
                                         if (activeLane) { v[50] = asuint(mad(asfloat(0xbd800000u), asfloat(v[50]), asfloat(v[75]))); } // 0988
                                         if (activeLane) { v[78] = asuint(mad(asfloat(v[80]), asfloat(v[20]), asfloat(v[78]))); } // 0994
                                         if (activeLane) { v[35] = asuint(min(min(asfloat(v[35]), asfloat(v[34])), asfloat(v[78]))); } // 0998
                                         if (activeLane) { v[21] = asuint(max(max(asfloat(v[21]), asfloat(v[34])), asfloat(v[78]))); } // 09A0
                                         if (activeLane) { v[78] = asuint(mad(asfloat(0xbd800000u), asfloat(v[37]), asfloat(v[70]))); } // 09A8
                                         if (activeLane) { v[37] = asuint(mad(asfloat(0xbd800000u), asfloat(v[37]), asfloat(v[71]))); } // 09B4
                                         if (activeLane) { v[34] = asuint(mad(asfloat(0xbd800000u), asfloat(v[36]), asfloat(v[66]))); } // 09C0
                                         if (activeLane) { v[36] = asuint(mad(asfloat(0xbd800000u), asfloat(v[36]), asfloat(v[67]))); } // 09CC
                                         if (activeLane) { v[78] = asuint(LegacyMul(asfloat(v[78]), asfloat(v[19]))); } // 09D8
                                         if (activeLane) { v[37] = asuint(LegacyMul(asfloat(v[37]), asfloat(v[19]))); } // 09DC
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[34]), asfloat(v[18]), asfloat(v[78]))); } // 09E0
                                         if (activeLane) { v[36] = asuint(mad(asfloat(v[36]), asfloat(v[18]), asfloat(v[37]))); } // 09E8
                                         if (activeLane) { v[34] = asuint(mad(asfloat(v[79]), asfloat(v[20]), asfloat(v[34]))); } // 09F0
                                         if (activeLane) { v[36] = asuint(mad(asfloat(v[50]), asfloat(v[20]), asfloat(v[36]))); } // 09F4
                                         if (activeLane) { v[21] = asuint(max(max(asfloat(v[21]), asfloat(v[34])), asfloat(v[36]))); } // 09F8
                                         if (activeLane) { v[35] = asuint(min(min(asfloat(v[35]), asfloat(v[34])), asfloat(v[36]))); } // 0A00
                                         if (activeLane) { v[81] = asuint(saturate(mad(asfloat(v[21]), asfloat(v[18]), asfloat(v[51])))); } // 0A08
                                         if (activeLane) { v[78] = asuint(saturate(mad(asfloat(v[35]), asfloat(v[18]), asfloat(v[51])))); } // 0A10
                                         if (activeLane) { v[82] = asuint(saturate(mad(asfloat(v[21]), asfloat(v[19]), asfloat(v[52])))); } // 0A18
                                         if (activeLane) { v[79] = asuint(saturate(mad(asfloat(v[35]), asfloat(v[19]), asfloat(v[52])))); } // 0A20
                                         if (activeLane) { v[83] = asuint(saturate(mad(asfloat(v[21]), asfloat(v[20]), asfloat(v[53])))); } // 0A28
                                         if (activeLane) { v[18] = asuint(saturate(max(asfloat(v[81]), asfloat(v[81])))); } // 0A30
                                         if (activeLane) { v[80] = asuint(saturate(mad(asfloat(v[35]), asfloat(v[20]), asfloat(v[53])))); } // 0A38
                                         if (activeLane) { v[19] = asuint(saturate(max(asfloat(v[82]), asfloat(v[82])))); } // 0A40
                                         if (activeLane) { v[20] = asuint(saturate(max(asfloat(v[83]), asfloat(v[83])))); } // 0A48
                                         if (activeLane) { v[18] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[18]))); } // 0A50
                                         if (activeLane) { v[19] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[19]))); } // 0A58
                                         if (activeLane) { v[20] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[20]))); } // 0A60
                                         if (activeLane) { v[18] = asuint(round(asfloat(v[18]))); } // 0A68
                                         if (activeLane) { v[19] = asuint(round(asfloat(v[19]))); } // 0A6C
                                         if (activeLane) { v[20] = asuint(round(asfloat(v[20]))); } // 0A70
                                         if (activeLane) { v[18] = asuint((4.0f + asfloat(v[18]))); } // 0A74
                                         if (activeLane) { v[19] = asuint((2.0f + asfloat(v[19]))); } // 0A78
                                         if (activeLane) { v[20] = asuint((4.0f + asfloat(v[20]))); } // 0A7C
                                         if (activeLane) { v[18] = FloatToUint(asfloat(v[18])); } // 0A80
                                         if (activeLane) { v[19] = FloatToUint(asfloat(v[19])); } // 0A84
                                         if (activeLane) { v[20] = FloatToUint(asfloat(v[20])); } // 0A88
                                         if (activeLane) { v[21] = (v[18] >> (5u & 31u)); } // 0A8C
                                         if (activeLane) { v[34] = (v[19] >> (6u & 31u)); } // 0A90
                                         if (activeLane) { v[35] = (v[20] >> (5u & 31u)); } // 0A94
                                         if (activeLane) { v[18] = (v[18] - v[21]); } // 0A98
                                         if (activeLane) { v[19] = (v[19] - v[34]); } // 0A9C
                                         if (activeLane) { v[20] = (v[20] - v[35]); } // 0AA0
                                         if (activeLane) { v[21] = (v[18] >> (5u & 31u)); } // 0AA4
                                         if (activeLane) { v[84] = ((v[18] & 0xf8u) | v[21]); } // 0AA8
                                         if (activeLane) { v[18] = (v[19] >> (6u & 31u)); } // 0AB4
                                         if (activeLane) { v[51] = (v[84] * s[0]); } // 0AB8
                                         if (activeLane) { v[85] = ((v[19] & 0xfcu) | v[18]); } // 0AC0
                                         if (activeLane) { v[18] = (v[20] >> (5u & 31u)); } // 0ACC
                                         if (activeLane) { v[19] = asuint(saturate(max(asfloat(v[79]), asfloat(v[79])))); } // 0AD0
                                         if (activeLane) { v[86] = ((v[20] & 0xf8u) | v[18]); } // 0AD8
                                         if (activeLane) { v[18] = asuint(saturate(max(asfloat(v[78]), asfloat(v[78])))); } // 0AE4
                                         if (activeLane) { v[19] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[19]))); } // 0AEC
                                         if (activeLane) { v[20] = asuint(saturate(max(asfloat(v[80]), asfloat(v[80])))); } // 0AF4
                                         if (activeLane) { v[18] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[18]))); } // 0AFC
                                         if (activeLane) { v[19] = asuint(round(asfloat(v[19]))); } // 0B04
                                         if (activeLane) { v[20] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[20]))); } // 0B08
                                         if (activeLane) { v[18] = asuint(round(asfloat(v[18]))); } // 0B10
                                         if (activeLane) { v[19] = asuint((2.0f + asfloat(v[19]))); } // 0B14
                                         if (activeLane) { v[20] = asuint(round(asfloat(v[20]))); } // 0B18
                                         if (activeLane) { v[18] = asuint((4.0f + asfloat(v[18]))); } // 0B1C
                                         if (activeLane) { v[19] = FloatToUint(asfloat(v[19])); } // 0B20
                                         if (activeLane) { v[20] = asuint((4.0f + asfloat(v[20]))); } // 0B24
                                         if (activeLane) { v[18] = FloatToUint(asfloat(v[18])); } // 0B28
                                         if (activeLane) { v[34] = (v[19] >> (6u & 31u)); } // 0B2C
                                         if (activeLane) { v[20] = FloatToUint(asfloat(v[20])); } // 0B30
                                         if (activeLane) { v[21] = (v[18] >> (5u & 31u)); } // 0B34
                                         if (activeLane) { v[19] = (v[19] - v[34]); } // 0B38
                                         if (activeLane) { v[35] = (v[20] >> (5u & 31u)); } // 0B3C
                                         if (activeLane) { v[18] = (v[18] - v[21]); } // 0B40
                                         if (activeLane) { v[20] = (v[20] - v[35]); } // 0B44
                                         if (activeLane) { v[21] = (v[18] >> (5u & 31u)); } // 0B48
                                         if (activeLane) { v[87] = ((v[18] & 0xf8u) | v[21]); } // 0B4C
                                         if (activeLane) { v[18] = (v[19] >> (6u & 31u)); } // 0B58
                                         if (activeLane) { v[21] = ((v[87] << (2u & 31u)) + v[87]); } // 0B5C
                                         if (activeLane) { v[88] = ((v[19] & 0xfcu) | v[18]); } // 0B64
                                         if (activeLane) { v[18] = (v[20] >> (5u & 31u)); } // 0B70
                                         if (activeLane) { v[19] = ((v[85] << (1u & 31u)) + v[85]); } // 0B74
                                         if (activeLane) { v[21] = ((v[87] << (4u & 31u)) + v[21]); } // 0B7C
                                         if (activeLane) { v[34] = ((v[88] << (2u & 31u)) + v[88]); } // 0B84
                                         if (activeLane) { v[89] = ((v[20] & 0xf8u) | v[18]); } // 0B8C
                                         if (activeLane) { v[18] = ((v[84] << (1u & 31u)) + v[84]); } // 0B98
                                         if (activeLane) { v[19] = ((v[85] << (3u & 31u)) + v[19]); } // 0BA0
                                         if (activeLane) { v[20] = ((v[86] << (1u & 31u)) + v[86]); } // 0BA8
                                         if (activeLane) { v[34] = ((v[88] << (4u & 31u)) + v[34]); } // 0BB0
                                         if (activeLane) { v[35] = ((v[89] << (2u & 31u)) + v[89]); } // 0BB8
                                         if (activeLane) { v[18] = ((v[84] << (3u & 31u)) + v[18]); } // 0BC0
                                         if (activeLane) { v[19] = ((v[85] << (5u & 31u)) + v[19]); } // 0BC8
                                         if (activeLane) { v[20] = ((v[86] << (3u & 31u)) + v[20]); } // 0BD0
                                         if (activeLane) { v[50] = ((v[89] << (1u & 31u)) + v[89]); } // 0BD8
                                         if (activeLane) { v[35] = ((v[89] << (4u & 31u)) + v[35]); } // 0BE0
                                         if (activeLane) { v[18] = ((v[84] << (5u & 31u)) + v[18]); } // 0BE8
                                         if (activeLane) { v[20] = ((v[86] << (5u & 31u)) + v[20]); } // 0BF0
                                         if (activeLane) { v[50] = ((v[89] << (3u & 31u)) + v[50]); } // 0BF8
                                         if (activeLane) { v[36] = (32u + v[18]); } // 0C00
                                         if (activeLane) { v[37] = (32u + v[20]); } // 0C04
                                         if (activeLane) { v[50] = ((v[89] << (5u & 31u)) + v[50]); } // 0C08
                                         if (activeLane) { v[18] = (v[36] + v[21]); } // 0C10
                                         if (activeLane) { v[21] = (32u + v[19]); } // 0C14
                                         if (activeLane) { v[35] = (v[37] + v[35]); } // 0C18
                                         if (activeLane) { v[19] = (v[18] >> (6u & 31u)); } // 0C1C
                                         if (activeLane) { v[34] = (v[21] + v[34]); } // 0C20
                                         if (activeLane) { v[18] = (v[35] >> (6u & 31u)); } // 0C24
                                         if (activeLane) { v[35] = ((v[88] << (1u & 31u)) + v[88]); } // 0C28
                                         if (activeLane) { v[20] = (v[34] >> (6u & 31u)); } // 0C30
                                         if (activeLane) { v[34] = ((v[87] << (1u & 31u)) + v[87]); } // 0C34
                                         if (activeLane) { v[35] = ((v[88] << (3u & 31u)) + v[35]); } // 0C3C
                                         if (activeLane) { v[34] = ((v[87] << (3u & 31u)) + v[34]); } // 0C44
                                         if (activeLane) { v[35] = ((v[88] << (5u & 31u)) + v[35]); } // 0C4C
                                         if (activeLane) { v[34] = ((v[87] << (5u & 31u)) + v[34]); } // 0C54
                                         if (activeLane) { v[34] = (v[36] + v[51] + v[34]); } // 0C5C
                                         if (activeLane) { v[36] = (v[85] * s[0]); } // 0C64
                                         if (activeLane) { v[34] = (v[34] >> (6u & 31u)); } // 0C6C
                                         if (activeLane) { v[21] = (v[21] + v[36] + v[35]); } // 0C70
                                         if (activeLane) { v[35] = (v[86] * s[0]); } // 0C78
                                         s[0] = 15u; // 0C80
                                         if (activeLane) { v[36] = (v[37] + v[35] + v[50]); } // 0C84
                                         if (activeLane) { v[35] = (v[21] >> (6u & 31u)); } // 0C8C
                                         if (activeLane) { v[50] = v[67]; } // 0C90
                                         if (activeLane) { v[37] = v[71]; } // 0C94
                                         if (activeLane) { v[21] = (v[36] >> (6u & 31u)); } // 0C98
                                         if (activeLane) { v[36] = v[75]; } // 0C9C
                                         [loop] do { // 0CA0
                                             if (activeLane) { v[50] = asuint(saturate(max(asfloat(v[50]), asfloat(v[50])))); } // 0CA0
                                             if (activeLane) { v[37] = asuint(saturate(max(asfloat(v[37]), asfloat(v[37])))); } // 0CA8
                                             if (activeLane) { v[36] = asuint(saturate(max(asfloat(v[36]), asfloat(v[36])))); } // 0CB0
                                             m0 = s[0] + asuint(-1); // 0CB8
                                             if (activeLane) { v[90] = (v[90] << (2u & 31u)); } // 0CBC
                                             if (activeLane) { v[50] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[50]))); } // 0CC0
                                             if (activeLane) { v[37] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[37]))); } // 0CC8
                                             if (activeLane) { v[36] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[36]))); } // 0CD0
                                             s[1] = s[0] + asuint(-3); // 0CD8
                                             if (activeLane) { v[50] = asuint(round(asfloat(v[50]))); } // 0CDC
                                             if (activeLane) { v[37] = asuint(round(asfloat(v[37]))); } // 0CE0
                                             if (activeLane) { v[36] = asuint(round(asfloat(v[36]))); } // 0CE4
                                             if (activeLane) { v[50] = asuint(FloatToInt(asfloat(v[50]))); } // 0CE8
                                             if (activeLane) { v[37] = asuint(FloatToInt(asfloat(v[37]))); } // 0CEC
                                             if (activeLane) { v[36] = asuint(FloatToInt(asfloat(v[36]))); } // 0CF0
                                             if (activeLane) { v[51] = (v[50] - v[84]); } // 0CF4
                                             if (activeLane) { v[52] = (v[37] - v[85]); } // 0CF8
                                             if (activeLane) { v[53] = (v[37] - v[88]); } // 0CFC
                                             if (activeLane) { v[140] = (v[36] - v[89]); } // 0D00
                                             if (activeLane) { v[141] = (v[36] - v[18]); } // 0D04
                                             if (activeLane) { v[51] = (v[51] * v[51]); } // 0D08
                                             if (activeLane) { v[52] = (v[52] * v[52]); } // 0D10
                                             if (activeLane) { v[53] = (v[53] * v[53]); } // 0D18
                                             if (activeLane) { v[140] = (v[140] * v[140]); } // 0D20
                                             if (activeLane) { v[141] = (v[141] * v[141]); } // 0D28
                                             if (activeLane) { v[51] = (v[52] + v[51]); } // 0D30
                                             if (activeLane) { v[52] = (v[36] - v[86]); } // 0D34
                                             if (activeLane) { v[36] = (v[36] - v[21]); } // 0D38
                                             if (activeLane) { v[52] = (v[52] * v[52]); } // 0D3C
                                             if (activeLane) { v[36] = (v[36] * v[36]); } // 0D44
                                             if (activeLane) { v[51] = ((v[52] + v[51]) << (2u & 31u)); } // 0D4C
                                             if (activeLane) { v[52] = (v[50] - v[87]); } // 0D54
                                             if (activeLane) { v[52] = (v[52] * v[52]); } // 0D58
                                             if (activeLane) { v[52] = (v[53] + v[52] + v[140]); } // 0D60
                                             if (activeLane) { v[53] = (v[50] - v[19]); } // 0D68
                                             if (activeLane) { v[140] = (v[37] - v[20]); } // 0D6C
                                             if (activeLane) { v[50] = (v[50] - v[34]); } // 0D70
                                             if (activeLane) { v[37] = (v[37] - v[35]); } // 0D74
                                             if (activeLane) { v[52] = ((v[52] << (2u & 31u)) | 1u); } // 0D78
                                             if (activeLane) { v[53] = (v[53] * v[53]); } // 0D80
                                             if (activeLane) { v[140] = (v[140] * v[140]); } // 0D88
                                             if (activeLane) { v[50] = (v[50] * v[50]); } // 0D90
                                             if (activeLane) { v[37] = (v[37] * v[37]); } // 0D98
                                             if (activeLane) { v[53] = (v[140] + v[53] + v[141]); } // 0DA0
                                             if (activeLane) { v[36] = (v[37] + v[50] + v[36]); } // 0DA8
                                             if (activeLane) { v[37] = v[92u + m0]; } // 0DB0
                                             if (activeLane) { v[53] = ((v[53] << (2u & 31u)) | 2u); } // 0DB4
                                             if (activeLane) { v[36] = ((v[36] << (2u & 31u)) | 3u); } // 0DBC
                                             if (activeLane) { v[37] = asuint(saturate(max(asfloat(v[37]), asfloat(v[37])))); } // 0DC4
                                             if (activeLane) { v[36] = min(v[53], v[36]); } // 0DCC
                                             if (activeLane) { v[37] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[37]))); } // 0DD0
                                             if (activeLane) { v[51] = min(min(v[51], v[52]), v[36]); } // 0DD8
                                             if (activeLane) { v[52] = v[108u + m0]; } // 0DE0
                                             if (activeLane) { v[37] = asuint(round(asfloat(v[37]))); } // 0DE4
                                             if (activeLane) { v[36] = (v[51] >> (2u & 31u)); } // 0DE8
                                             if (activeLane) { v[52] = asuint(saturate(max(asfloat(v[52]), asfloat(v[52])))); } // 0DEC
                                             if (activeLane) { v[37] = asuint(FloatToInt(asfloat(v[37]))); } // 0DF4
                                             if (activeLane) { v[51] = ((v[51] & 3u) | v[90]); } // 0DF8
                                             if (activeLane) { v[52] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[52]))); } // 0E00
                                             if (activeLane) { v[50] = (v[37] - v[84]); } // 0E08
                                             if (activeLane) { v[51] = (v[51] << (2u & 31u)); } // 0E0C
                                             if (activeLane) { v[52] = asuint(round(asfloat(v[52]))); } // 0E10
                                             if (activeLane) { v[50] = (v[50] * v[50]); } // 0E14
                                             if (activeLane) { v[52] = asuint(FloatToInt(asfloat(v[52]))); } // 0E1C
                                             if (activeLane) { v[53] = (v[52] - v[85]); } // 0E20
                                             if (activeLane) { v[141] = (v[52] - v[88]); } // 0E24
                                             if (activeLane) { v[53] = (v[53] * v[53]); } // 0E28
                                             if (activeLane) { v[141] = (v[141] * v[141]); } // 0E30
                                             if (activeLane) { v[50] = (v[53] + v[50]); } // 0E38
                                             if (activeLane) { v[53] = v[124u + m0]; } // 0E3C
                                             m0 = s[0] + asuint(-2); // 0E40
                                             if (activeLane) { v[53] = asuint(saturate(max(asfloat(v[53]), asfloat(v[53])))); } // 0E44
                                             if (activeLane) { v[53] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[53]))); } // 0E4C
                                             if (activeLane) { v[53] = asuint(round(asfloat(v[53]))); } // 0E54
                                             if (activeLane) { v[53] = asuint(FloatToInt(asfloat(v[53]))); } // 0E58
                                             if (activeLane) { v[140] = (v[53] - v[86]); } // 0E5C
                                             if (activeLane) { v[142] = (v[53] - v[89]); } // 0E60
                                             if (activeLane) { v[143] = (v[53] - v[18]); } // 0E64
                                             if (activeLane) { v[53] = (v[53] - v[21]); } // 0E68
                                             if (activeLane) { v[140] = (v[140] * v[140]); } // 0E6C
                                             if (activeLane) { v[142] = (v[142] * v[142]); } // 0E74
                                             if (activeLane) { v[143] = (v[143] * v[143]); } // 0E7C
                                             if (activeLane) { v[53] = (v[53] * v[53]); } // 0E84
                                             if (activeLane) { v[50] = ((v[140] + v[50]) << (2u & 31u)); } // 0E8C
                                             if (activeLane) { v[140] = (v[37] - v[87]); } // 0E94
                                             if (activeLane) { v[140] = (v[140] * v[140]); } // 0E98
                                             if (activeLane) { v[140] = (v[141] + v[140] + v[142]); } // 0EA0
                                             if (activeLane) { v[141] = (v[37] - v[19]); } // 0EA8
                                             if (activeLane) { v[142] = (v[52] - v[20]); } // 0EAC
                                             if (activeLane) { v[37] = (v[37] - v[34]); } // 0EB0
                                             if (activeLane) { v[52] = (v[52] - v[35]); } // 0EB4
                                             if (activeLane) { v[140] = ((v[140] << (2u & 31u)) | 1u); } // 0EB8
                                             if (activeLane) { v[141] = (v[141] * v[141]); } // 0EC0
                                             if (activeLane) { v[142] = (v[142] * v[142]); } // 0EC8
                                             if (activeLane) { v[37] = (v[37] * v[37]); } // 0ED0
                                             if (activeLane) { v[52] = (v[52] * v[52]); } // 0ED8
                                             if (activeLane) { v[141] = (v[142] + v[141] + v[143]); } // 0EE0
                                             if (activeLane) { v[37] = (v[52] + v[37] + v[53]); } // 0EE8
                                             if (activeLane) { v[53] = v[108u + m0]; } // 0EF0
                                             if (activeLane) { v[141] = ((v[141] << (2u & 31u)) | 2u); } // 0EF4
                                             if (activeLane) { v[37] = ((v[37] << (2u & 31u)) | 3u); } // 0EFC
                                             if (activeLane) { v[53] = asuint(saturate(max(asfloat(v[53]), asfloat(v[53])))); } // 0F04
                                             if (activeLane) { v[37] = min(v[141], v[37]); } // 0F0C
                                             if (activeLane) { v[53] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[53]))); } // 0F10
                                             if (activeLane) { v[52] = min(min(v[50], v[140]), v[37]); } // 0F18
                                             if (activeLane) { v[53] = asuint(round(asfloat(v[53]))); } // 0F20
                                             if (activeLane) { v[37] = (v[52] >> (2u & 31u)); } // 0F24
                                             if (activeLane) { v[53] = asuint(FloatToInt(asfloat(v[53]))); } // 0F28
                                             if (activeLane) { v[51] = ((v[52] & 3u) | v[51]); } // 0F2C
                                             if (activeLane) { v[36] = (v[36] + v[91] + v[37]); } // 0F34
                                             if (activeLane) { v[37] = v[92u + m0]; } // 0F3C
                                             if (activeLane) { v[91] = (v[53] - v[85]); } // 0F40
                                             if (activeLane) { v[141] = (v[53] - v[88]); } // 0F44
                                             if (activeLane) { v[51] = (v[51] << (2u & 31u)); } // 0F48
                                             if (activeLane) { v[37] = asuint(saturate(max(asfloat(v[37]), asfloat(v[37])))); } // 0F4C
                                             if (activeLane) { v[91] = (v[91] * v[91]); } // 0F54
                                             if (activeLane) { v[141] = (v[141] * v[141]); } // 0F5C
                                             if (activeLane) { v[37] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[37]))); } // 0F64
                                             if (activeLane) { v[37] = asuint(round(asfloat(v[37]))); } // 0F6C
                                             if (activeLane) { v[37] = asuint(FloatToInt(asfloat(v[37]))); } // 0F70
                                             if (activeLane) { v[50] = (v[37] - v[84]); } // 0F74
                                             if (activeLane) { v[50] = (v[50] * v[50]); } // 0F78
                                             if (activeLane) { v[50] = (v[91] + v[50]); } // 0F80
                                             if (activeLane) { v[91] = v[124u + m0]; } // 0F84
                                             m0 = s[0] + asuint(-3); // 0F88
                                             if (activeLane) { v[91] = asuint(saturate(max(asfloat(v[91]), asfloat(v[91])))); } // 0F8C
                                             if (activeLane) { v[91] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[91]))); } // 0F94
                                             if (activeLane) { v[91] = asuint(round(asfloat(v[91]))); } // 0F9C
                                             if (activeLane) { v[91] = asuint(FloatToInt(asfloat(v[91]))); } // 0FA0
                                             if (activeLane) { v[140] = (v[91] - v[86]); } // 0FA4
                                             if (activeLane) { v[142] = (v[91] - v[89]); } // 0FA8
                                             if (activeLane) { v[143] = (v[91] - v[18]); } // 0FAC
                                             if (activeLane) { v[91] = (v[91] - v[21]); } // 0FB0
                                             if (activeLane) { v[140] = (v[140] * v[140]); } // 0FB4
                                             if (activeLane) { v[142] = (v[142] * v[142]); } // 0FBC
                                             if (activeLane) { v[143] = (v[143] * v[143]); } // 0FC4
                                             if (activeLane) { v[91] = (v[91] * v[91]); } // 0FCC
                                             if (activeLane) { v[50] = ((v[140] + v[50]) << (2u & 31u)); } // 0FD4
                                             if (activeLane) { v[140] = (v[37] - v[87]); } // 0FDC
                                             if (activeLane) { v[140] = (v[140] * v[140]); } // 0FE0
                                             if (activeLane) { v[140] = (v[141] + v[140] + v[142]); } // 0FE8
                                             if (activeLane) { v[141] = (v[37] - v[19]); } // 0FF0
                                             if (activeLane) { v[142] = (v[53] - v[20]); } // 0FF4
                                             if (activeLane) { v[37] = (v[37] - v[34]); } // 0FF8
                                             if (activeLane) { v[53] = (v[53] - v[35]); } // 0FFC
                                             if (activeLane) { v[140] = ((v[140] << (2u & 31u)) | 1u); } // 1000
                                             if (activeLane) { v[141] = (v[141] * v[141]); } // 1008
                                             if (activeLane) { v[142] = (v[142] * v[142]); } // 1010
                                             if (activeLane) { v[37] = (v[37] * v[37]); } // 1018
                                             if (activeLane) { v[53] = (v[53] * v[53]); } // 1020
                                             if (activeLane) { v[141] = (v[142] + v[141] + v[143]); } // 1028
                                             if (activeLane) { v[37] = (v[53] + v[37] + v[91]); } // 1030
                                             if (activeLane) { v[141] = ((v[141] << (2u & 31u)) | 2u); } // 1038
                                             if (activeLane) { v[37] = ((v[37] << (2u & 31u)) | 3u); } // 1040
                                             if (activeLane) { v[37] = min(v[141], v[37]); } // 1048
                                             if (activeLane) { v[53] = min(min(v[50], v[140]), v[37]); } // 104C
                                             if (activeLane) { v[50] = v[92u + m0]; } // 1054
                                             if (activeLane) { v[140] = v[108u + m0]; } // 1058
                                             if (activeLane) { v[51] = ((v[53] & 3u) | v[51]); } // 105C
                                             if (activeLane) { v[50] = asuint(saturate(max(asfloat(v[50]), asfloat(v[50])))); } // 1064
                                             if (activeLane) { v[140] = asuint(saturate(max(asfloat(v[140]), asfloat(v[140])))); } // 106C
                                             if (activeLane) { v[37] = (v[53] >> (2u & 31u)); } // 1074
                                             if (activeLane) { v[51] = (v[51] << (2u & 31u)); } // 1078
                                             if (activeLane) { v[50] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[50]))); } // 107C
                                             if (activeLane) { v[140] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[140]))); } // 1084
                                             if (activeLane) { v[50] = asuint(round(asfloat(v[50]))); } // 108C
                                             if (activeLane) { v[140] = asuint(round(asfloat(v[140]))); } // 1090
                                             if (activeLane) { v[50] = asuint(FloatToInt(asfloat(v[50]))); } // 1094
                                             if (activeLane) { v[140] = asuint(FloatToInt(asfloat(v[140]))); } // 1098
                                             if (activeLane) { v[91] = (v[50] - v[84]); } // 109C
                                             if (activeLane) { v[141] = (v[140] - v[85]); } // 10A0
                                             if (activeLane) { v[143] = (v[140] - v[88]); } // 10A4
                                             if (activeLane) { v[91] = (v[91] * v[91]); } // 10A8
                                             if (activeLane) { v[141] = (v[141] * v[141]); } // 10B0
                                             if (activeLane) { v[143] = (v[143] * v[143]); } // 10B8
                                             if (activeLane) { v[91] = (v[141] + v[91]); } // 10C0
                                             if (activeLane) { v[141] = v[124u + m0]; } // 10C4
                                             m0 = s[0] + asuint(-4); // 10C8
                                             s[0] = s[0] + asuint(-4); // 10CC
                                             scc = s[1] == 0u; // 10D0
                                             if (activeLane) { v[141] = asuint(saturate(max(asfloat(v[141]), asfloat(v[141])))); } // 10D4
                                             if (activeLane) { v[141] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[141]))); } // 10DC
                                             if (activeLane) { v[141] = asuint(round(asfloat(v[141]))); } // 10E4
                                             if (activeLane) { v[141] = asuint(FloatToInt(asfloat(v[141]))); } // 10E8
                                             if (activeLane) { v[142] = (v[141] - v[86]); } // 10EC
                                             if (activeLane) { v[144] = (v[141] - v[89]); } // 10F0
                                             if (activeLane) { v[145] = (v[141] - v[18]); } // 10F4
                                             if (activeLane) { v[141] = (v[141] - v[21]); } // 10F8
                                             if (activeLane) { v[142] = (v[142] * v[142]); } // 10FC
                                             if (activeLane) { v[144] = (v[144] * v[144]); } // 1104
                                             if (activeLane) { v[145] = (v[145] * v[145]); } // 110C
                                             if (activeLane) { v[141] = (v[141] * v[141]); } // 1114
                                             if (activeLane) { v[91] = ((v[142] + v[91]) << (2u & 31u)); } // 111C
                                             if (activeLane) { v[142] = (v[50] - v[87]); } // 1124
                                             if (activeLane) { v[142] = (v[142] * v[142]); } // 1128
                                             if (activeLane) { v[142] = (v[143] + v[142] + v[144]); } // 1130
                                             if (activeLane) { v[143] = (v[50] - v[19]); } // 1138
                                             if (activeLane) { v[144] = (v[140] - v[20]); } // 113C
                                             if (activeLane) { v[50] = (v[50] - v[34]); } // 1140
                                             if (activeLane) { v[140] = (v[140] - v[35]); } // 1144
                                             if (activeLane) { v[142] = ((v[142] << (2u & 31u)) | 1u); } // 1148
                                             if (activeLane) { v[143] = (v[143] * v[143]); } // 1150
                                             if (activeLane) { v[144] = (v[144] * v[144]); } // 1158
                                             if (activeLane) { v[50] = (v[50] * v[50]); } // 1160
                                             if (activeLane) { v[140] = (v[140] * v[140]); } // 1168
                                             if (activeLane) { v[143] = (v[144] + v[143] + v[145]); } // 1170
                                             if (activeLane) { v[50] = (v[140] + v[50] + v[141]); } // 1178
                                             if (activeLane) { v[143] = ((v[143] << (2u & 31u)) | 2u); } // 1180
                                             if (activeLane) { v[50] = ((v[50] << (2u & 31u)) | 3u); } // 1188
                                             if (activeLane) { v[50] = min(v[143], v[50]); } // 1190
                                             if (activeLane) { v[140] = min(min(v[91], v[142]), v[50]); } // 1194
                                             if (activeLane) { v[50] = (v[140] >> (2u & 31u)); } // 119C
                                             if (activeLane) { v[90] = ((v[140] & 3u) | v[51]); } // 11A0
                                             if (activeLane) { v[91] = (v[37] + v[36] + v[50]); } // 11A8
                                             if (activeLane) { v[50] = v[92u + m0]; } // 11B0
                                             if (activeLane) { v[37] = v[108u + m0]; } // 11B4
                                             if (activeLane) { v[36] = v[124u + m0]; } // 11B8
                                         } while (!scc); // 11BC
                                         if (activeLane) { v[36] = (3u & v[90]); } // 11C0
                                         if (activeLane) { v[37] = ExtractBits(v[90], 2u, 2u); } // 11C4
                                         if (activeLane) { v[109] = ExtractBits(v[90], 4u, 2u); } // 11CC
                                         m[8] = activeLane && (1u == v[36]); // 11D4
                                         m[12] = activeLane && (0u == v[36]); // 11DC
                                         m[10] = activeLane && (2u == v[36]); // 11E4
                                         m[6] = activeLane && (3u == v[36]); // 11EC
                                         m[0] = activeLane && (1u == v[37]); // 11F4
                                         if (activeLane) { v[50] = (m[8] ? v[87] : v[84]); } // 11FC
                                         if (activeLane) { v[36] = (m[8] ? v[88] : v[85]); } // 1204
                                         if (activeLane) { v[51] = (m[8] ? v[89] : v[86]); } // 120C
                                         if (activeLane) { v[52] = (m[12] ? asuint(1.0f) : 0u); } // 1214
                                         if (activeLane) { v[53] = (m[8] ? asuint(1.0f) : 0u); } // 121C
                                         if (activeLane) { v[50] = (m[10] ? v[19] : v[50]); } // 1224
                                         if (activeLane) { v[36] = (m[10] ? v[20] : v[36]); } // 122C
                                         if (activeLane) { v[51] = (m[10] ? v[18] : v[51]); } // 1234
                                         m[2] = activeLane && (2u == v[37]); // 123C
                                         if (activeLane) { v[92] = (m[10] ? asuint(1.0f) : 0u); } // 1244
                                         if (activeLane) { v[50] = (m[6] ? v[34] : v[50]); } // 124C
                                         if (activeLane) { v[36] = (m[6] ? v[35] : v[36]); } // 1254
                                         if (activeLane) { v[51] = (m[6] ? v[21] : v[51]); } // 125C
                                         if (activeLane) { v[93] = (m[0] ? v[53] : v[52]); } // 1264
                                         if (activeLane) { v[104] = (m[0] ? v[87] : v[84]); } // 126C
                                         if (activeLane) { v[50] = asuint((float)v[50]); } // 1274
                                         if (activeLane) { v[36] = asuint((float)v[36]); } // 1278
                                         if (activeLane) { v[51] = asuint((float)v[51]); } // 127C
                                         if (activeLane) { v[105] = (m[0] ? v[88] : v[85]); } // 1280
                                         if (activeLane) { v[106] = (m[0] ? v[89] : v[86]); } // 1288
                                         if (activeLane) { v[50] = asuint(mad(asfloat(0xbb808081u), asfloat(v[50]), asfloat(v[25]))); } // 1290
                                         if (activeLane) { v[36] = asuint(mad(asfloat(0xbb808081u), asfloat(v[36]), asfloat(v[41]))); } // 129C
                                         if (activeLane) { v[51] = asuint(mad(asfloat(0xbb808081u), asfloat(v[51]), asfloat(v[57]))); } // 12A8
                                         vcc = activeLane && (3u == v[37]); // 12B4
                                         if (activeLane) { v[94] = (m[6] ? asuint(1.0f) : 0u); } // 12B8
                                         if (activeLane) { v[93] = (m[2] ? v[92] : v[93]); } // 12C0
                                         if (activeLane) { v[95] = (m[12] ? v[50] : 0u); } // 12C8
                                         if (activeLane) { v[96] = (m[8] ? v[50] : 0u); } // 12D0
                                         if (activeLane) { v[98] = (m[12] ? v[36] : 0u); } // 12D8
                                         if (activeLane) { v[99] = (m[8] ? v[36] : 0u); } // 12E0
                                         if (activeLane) { v[101] = (m[12] ? v[51] : 0u); } // 12E8
                                         if (activeLane) { v[102] = (m[8] ? v[51] : 0u); } // 12F0
                                         m[12] = activeLane && (0u == v[37]); // 12F8
                                         if (activeLane) { v[37] = (m[2] ? v[19] : v[104]); } // 1300
                                         if (activeLane) { v[104] = (m[2] ? v[20] : v[105]); } // 1308
                                         if (activeLane) { v[105] = (m[2] ? v[18] : v[106]); } // 1310
                                         if (activeLane) { v[93] = (vcc ? v[94] : v[93]); } // 1318
                                         if (activeLane) { v[97] = (m[10] ? v[50] : 0u); } // 131C
                                         if (activeLane) { v[37] = (vcc ? v[34] : v[37]); } // 1324
                                         if (activeLane) { v[104] = (vcc ? v[35] : v[104]); } // 1328
                                         if (activeLane) { v[105] = (vcc ? v[21] : v[105]); } // 132C
                                         if (activeLane) { v[106] = (m[0] ? v[96] : v[95]); } // 1330
                                         if (activeLane) { v[100] = (m[10] ? v[36] : 0u); } // 1338
                                         if (activeLane) { v[103] = (m[10] ? v[51] : 0u); } // 1340
                                         if (activeLane) { v[107] = (m[0] ? v[99] : v[98]); } // 1348
                                         if (activeLane) { v[108] = (m[0] ? v[102] : v[101]); } // 1350
                                         if (activeLane) { v[93] = asuint((1.0f + asfloat(v[93]))); } // 1358
                                         if (activeLane) { v[37] = asuint((float)v[37]); } // 135C
                                         if (activeLane) { v[104] = asuint((float)v[104]); } // 1360
                                         if (activeLane) { v[105] = asuint((float)v[105]); } // 1364
                                         if (activeLane) { v[50] = (m[6] ? v[50] : 0u); } // 1368
                                         if (activeLane) { v[106] = (m[2] ? v[97] : v[106]); } // 1370
                                         if (activeLane) { v[36] = (m[6] ? v[36] : 0u); } // 1378
                                         if (activeLane) { v[107] = (m[2] ? v[100] : v[107]); } // 1380
                                         if (activeLane) { v[51] = (m[6] ? v[51] : 0u); } // 1388
                                         if (activeLane) { v[108] = (m[2] ? v[103] : v[108]); } // 1390
                                         if (activeLane) { v[52] = (m[12] ? v[93] : v[52]); } // 1398
                                         if (activeLane) { v[53] = (m[0] ? v[93] : v[53]); } // 13A0
                                         if (activeLane) { v[37] = asuint(mad(asfloat(0xbb808081u), asfloat(v[37]), asfloat(v[24]))); } // 13A8
                                         if (activeLane) { v[106] = (vcc ? v[50] : v[106]); } // 13B4
                                         if (activeLane) { v[104] = asuint(mad(asfloat(0xbb808081u), asfloat(v[104]), asfloat(v[40]))); } // 13B8
                                         if (activeLane) { v[105] = asuint(mad(asfloat(0xbb808081u), asfloat(v[105]), asfloat(v[56]))); } // 13C4
                                         if (activeLane) { v[107] = (vcc ? v[36] : v[107]); } // 13D0
                                         if (activeLane) { v[108] = (vcc ? v[51] : v[108]); } // 13D4
                                         m[6] = activeLane && (1u == v[109]); // 13D8
                                         if (activeLane) { v[37] = asuint((asfloat(v[37]) + asfloat(v[106]))); } // 13E0
                                         if (activeLane) { v[92] = (m[2] ? v[93] : v[92]); } // 13E4
                                         if (activeLane) { v[93] = (vcc ? v[93] : v[94]); } // 13EC
                                         if (activeLane) { v[94] = asuint((asfloat(v[104]) + asfloat(v[107]))); } // 13F0
                                         if (activeLane) { v[104] = asuint((asfloat(v[105]) + asfloat(v[108]))); } // 13F4
                                         if (activeLane) { v[105] = (m[6] ? v[53] : v[52]); } // 13F8
                                         m[10] = activeLane && (2u == v[109]); // 1400
                                         if (activeLane) { v[95] = (m[12] ? v[37] : v[95]); } // 1408
                                         if (activeLane) { v[96] = (m[0] ? v[37] : v[96]); } // 1410
                                         if (activeLane) { v[97] = (m[2] ? v[37] : v[97]); } // 1418
                                         if (activeLane) { v[37] = (vcc ? v[37] : v[50]); } // 1420
                                         if (activeLane) { v[50] = (m[10] ? v[92] : v[105]); } // 1424
                                         if (activeLane) { v[98] = (m[12] ? v[94] : v[98]); } // 142C
                                         if (activeLane) { v[99] = (m[0] ? v[94] : v[99]); } // 1434
                                         if (activeLane) { v[100] = (m[2] ? v[94] : v[100]); } // 143C
                                         if (activeLane) { v[36] = (vcc ? v[94] : v[36]); } // 1444
                                         if (activeLane) { v[94] = (m[12] ? v[104] : v[101]); } // 1448
                                         if (activeLane) { v[101] = (m[0] ? v[104] : v[102]); } // 1450
                                         if (activeLane) { v[102] = (m[2] ? v[104] : v[103]); } // 1458
                                         if (activeLane) { v[103] = (m[6] ? v[87] : v[84]); } // 1460
                                         if (activeLane) { v[105] = (m[6] ? v[88] : v[85]); } // 1468
                                         if (activeLane) { v[106] = (m[6] ? v[89] : v[86]); } // 1470
                                         m[8] = activeLane && (3u == v[109]); // 1478
                                         if (activeLane) { v[51] = (vcc ? v[104] : v[51]); } // 1480
                                         if (activeLane) { v[103] = (m[10] ? v[19] : v[103]); } // 1484
                                         if (activeLane) { v[104] = (m[10] ? v[20] : v[105]); } // 148C
                                         if (activeLane) { v[105] = (m[10] ? v[18] : v[106]); } // 1494
                                         if (activeLane) { v[50] = (m[8] ? v[93] : v[50]); } // 149C
                                         if (activeLane) { v[106] = (m[6] ? v[96] : v[95]); } // 14A4
                                         if (activeLane) { v[103] = (m[8] ? v[34] : v[103]); } // 14AC
                                         if (activeLane) { v[104] = (m[8] ? v[35] : v[104]); } // 14B4
                                         if (activeLane) { v[105] = (m[8] ? v[21] : v[105]); } // 14BC
                                         if (activeLane) { v[107] = (m[6] ? v[99] : v[98]); } // 14C4
                                         if (activeLane) { v[108] = (m[6] ? v[101] : v[94]); } // 14CC
                                         if (activeLane) { v[50] = asuint((1.0f + asfloat(v[50]))); } // 14D4
                                         m[2] = activeLane && (0u == v[109]); // 14D8
                                         if (activeLane) { v[109] = ExtractBits(v[90], 6u, 2u); } // 14E0
                                         if (activeLane) { v[103] = asuint((float)v[103]); } // 14E8
                                         if (activeLane) { v[104] = asuint((float)v[104]); } // 14EC
                                         if (activeLane) { v[105] = asuint((float)v[105]); } // 14F0
                                         if (activeLane) { v[106] = (m[10] ? v[97] : v[106]); } // 14F4
                                         if (activeLane) { v[107] = (m[10] ? v[100] : v[107]); } // 14FC
                                         if (activeLane) { v[108] = (m[10] ? v[102] : v[108]); } // 1504
                                         if (activeLane) { v[52] = (m[2] ? v[50] : v[52]); } // 150C
                                         if (activeLane) { v[53] = (m[6] ? v[50] : v[53]); } // 1514
                                         if (activeLane) { v[103] = asuint(mad(asfloat(0xbb808081u), asfloat(v[103]), asfloat(v[29]))); } // 151C
                                         if (activeLane) { v[106] = (m[8] ? v[37] : v[106]); } // 1528
                                         if (activeLane) { v[104] = asuint(mad(asfloat(0xbb808081u), asfloat(v[104]), asfloat(v[45]))); } // 1530
                                         if (activeLane) { v[105] = asuint(mad(asfloat(0xbb808081u), asfloat(v[105]), asfloat(v[61]))); } // 153C
                                         if (activeLane) { v[107] = (m[8] ? v[36] : v[107]); } // 1548
                                         if (activeLane) { v[108] = (m[8] ? v[51] : v[108]); } // 1550
                                         m[0] = activeLane && (1u == v[109]); // 1558
                                         if (activeLane) { v[103] = asuint((asfloat(v[103]) + asfloat(v[106]))); } // 1560
                                         if (activeLane) { v[92] = (m[10] ? v[50] : v[92]); } // 1564
                                         if (activeLane) { v[50] = (m[8] ? v[50] : v[93]); } // 156C
                                         if (activeLane) { v[93] = asuint((asfloat(v[104]) + asfloat(v[107]))); } // 1574
                                         if (activeLane) { v[104] = asuint((asfloat(v[105]) + asfloat(v[108]))); } // 1578
                                         if (activeLane) { v[105] = (m[0] ? v[53] : v[52]); } // 157C
                                         m[14] = activeLane && (2u == v[109]); // 1584
                                         if (activeLane) { v[95] = (m[2] ? v[103] : v[95]); } // 158C
                                         if (activeLane) { v[96] = (m[6] ? v[103] : v[96]); } // 1594
                                         if (activeLane) { v[97] = (m[10] ? v[103] : v[97]); } // 159C
                                         if (activeLane) { v[37] = (m[8] ? v[103] : v[37]); } // 15A4
                                         if (activeLane) { v[103] = (m[14] ? v[92] : v[105]); } // 15AC
                                         m[12] = activeLane && (3u == v[109]); // 15B4
                                         if (activeLane) { v[105] = (m[0] ? v[88] : v[85]); } // 15BC
                                         if (activeLane) { v[106] = (m[0] ? v[89] : v[86]); } // 15C4
                                         if (activeLane) { v[98] = (m[2] ? v[93] : v[98]); } // 15CC
                                         if (activeLane) { v[99] = (m[6] ? v[93] : v[99]); } // 15D4
                                         if (activeLane) { v[100] = (m[10] ? v[93] : v[100]); } // 15DC
                                         if (activeLane) { v[36] = (m[8] ? v[93] : v[36]); } // 15E4
                                         if (activeLane) { v[93] = (m[2] ? v[104] : v[94]); } // 15EC
                                         if (activeLane) { v[94] = (m[6] ? v[104] : v[101]); } // 15F4
                                         if (activeLane) { v[101] = (m[12] ? v[50] : v[103]); } // 15FC
                                         if (activeLane) { v[103] = (m[0] ? v[87] : v[84]); } // 1604
                                         if (activeLane) { v[105] = (m[14] ? v[20] : v[105]); } // 160C
                                         if (activeLane) { v[106] = (m[14] ? v[18] : v[106]); } // 1614
                                         if (activeLane) { v[107] = (m[0] ? v[99] : v[98]); } // 161C
                                         if (activeLane) { v[102] = (m[10] ? v[104] : v[102]); } // 1624
                                         if (activeLane) { v[103] = (m[14] ? v[19] : v[103]); } // 162C
                                         if (activeLane) { v[108] = (m[0] ? v[94] : v[93]); } // 1634
                                         if (activeLane) { v[51] = (m[8] ? v[104] : v[51]); } // 163C
                                         if (activeLane) { v[104] = (m[12] ? v[35] : v[105]); } // 1644
                                         if (activeLane) { v[105] = (m[12] ? v[21] : v[106]); } // 164C
                                         if (activeLane) { v[103] = (m[12] ? v[34] : v[103]); } // 1654
                                         if (activeLane) { v[106] = (m[0] ? v[96] : v[95]); } // 165C
                                         if (activeLane) { v[101] = asuint((1.0f + asfloat(v[101]))); } // 1664
                                         m[10] = activeLane && (0u == v[109]); // 1668
                                         if (activeLane) { v[109] = ExtractBits(v[90], 8u, 2u); } // 1670
                                         if (activeLane) { v[103] = asuint((float)v[103]); } // 1678
                                         if (activeLane) { v[104] = asuint((float)v[104]); } // 167C
                                         if (activeLane) { v[105] = asuint((float)v[105]); } // 1680
                                         if (activeLane) { v[106] = (m[14] ? v[97] : v[106]); } // 1684
                                         if (activeLane) { v[107] = (m[14] ? v[100] : v[107]); } // 168C
                                         if (activeLane) { v[108] = (m[14] ? v[102] : v[108]); } // 1694
                                         if (activeLane) { v[52] = (m[10] ? v[101] : v[52]); } // 169C
                                         if (activeLane) { v[53] = (m[0] ? v[101] : v[53]); } // 16A4
                                         if (activeLane) { v[103] = asuint(mad(asfloat(0xbb808081u), asfloat(v[103]), asfloat(v[28]))); } // 16AC
                                         if (activeLane) { v[104] = asuint(mad(asfloat(0xbb808081u), asfloat(v[104]), asfloat(v[44]))); } // 16B8
                                         if (activeLane) { v[105] = asuint(mad(asfloat(0xbb808081u), asfloat(v[105]), asfloat(v[60]))); } // 16C4
                                         if (activeLane) { v[106] = (m[12] ? v[37] : v[106]); } // 16D0
                                         if (activeLane) { v[107] = (m[12] ? v[36] : v[107]); } // 16D8
                                         if (activeLane) { v[108] = (m[12] ? v[51] : v[108]); } // 16E0
                                         vcc = activeLane && (1u == v[109]); // 16E8
                                         if (activeLane) { v[92] = (m[14] ? v[101] : v[92]); } // 16EC
                                         if (activeLane) { v[50] = (m[12] ? v[101] : v[50]); } // 16F4
                                         if (activeLane) { v[101] = asuint((asfloat(v[103]) + asfloat(v[106]))); } // 16FC
                                         if (activeLane) { v[103] = asuint((asfloat(v[104]) + asfloat(v[107]))); } // 1700
                                         if (activeLane) { v[104] = asuint((asfloat(v[105]) + asfloat(v[108]))); } // 1704
                                         if (activeLane) { v[105] = (vcc ? v[53] : v[52]); } // 1708
                                         m[6] = activeLane && (2u == v[109]); // 170C
                                         if (activeLane) { v[95] = (m[10] ? v[101] : v[95]); } // 1714
                                         if (activeLane) { v[96] = (m[0] ? v[101] : v[96]); } // 171C
                                         if (activeLane) { v[97] = (m[14] ? v[101] : v[97]); } // 1724
                                         if (activeLane) { v[37] = (m[12] ? v[101] : v[37]); } // 172C
                                         if (activeLane) { v[101] = (m[6] ? v[92] : v[105]); } // 1734
                                         if (activeLane) { v[98] = (m[10] ? v[103] : v[98]); } // 173C
                                         if (activeLane) { v[99] = (m[0] ? v[103] : v[99]); } // 1744
                                         if (activeLane) { v[100] = (m[14] ? v[103] : v[100]); } // 174C
                                         if (activeLane) { v[36] = (m[12] ? v[103] : v[36]); } // 1754
                                         if (activeLane) { v[103] = (vcc ? v[87] : v[84]); } // 175C
                                         if (activeLane) { v[105] = (vcc ? v[88] : v[85]); } // 1760
                                         if (activeLane) { v[106] = (vcc ? v[89] : v[86]); } // 1764
                                         m[2] = activeLane && (3u == v[109]); // 1768
                                         if (activeLane) { v[102] = (m[14] ? v[104] : v[102]); } // 1770
                                         if (activeLane) { v[103] = (m[6] ? v[19] : v[103]); } // 1778
                                         if (activeLane) { v[93] = (m[10] ? v[104] : v[93]); } // 1780
                                         if (activeLane) { v[94] = (m[0] ? v[104] : v[94]); } // 1788
                                         if (activeLane) { v[51] = (m[12] ? v[104] : v[51]); } // 1790
                                         if (activeLane) { v[104] = (m[6] ? v[20] : v[105]); } // 1798
                                         if (activeLane) { v[105] = (m[6] ? v[18] : v[106]); } // 17A0
                                         if (activeLane) { v[101] = (m[2] ? v[50] : v[101]); } // 17A8
                                         if (activeLane) { v[103] = (m[2] ? v[34] : v[103]); } // 17B0
                                         if (activeLane) { v[106] = (vcc ? v[96] : v[95]); } // 17B8
                                         if (activeLane) { v[104] = (m[2] ? v[35] : v[104]); } // 17BC
                                         if (activeLane) { v[105] = (m[2] ? v[21] : v[105]); } // 17C4
                                         if (activeLane) { v[107] = (vcc ? v[99] : v[98]); } // 17CC
                                         if (activeLane) { v[108] = (vcc ? v[94] : v[93]); } // 17D0
                                         if (activeLane) { v[101] = asuint((1.0f + asfloat(v[101]))); } // 17D4
                                         m[14] = activeLane && (0u == v[109]); // 17D8
                                         if (activeLane) { v[109] = ExtractBits(v[90], 10u, 2u); } // 17E0
                                         if (activeLane) { v[103] = asuint((float)v[103]); } // 17E8
                                         if (activeLane) { v[104] = asuint((float)v[104]); } // 17EC
                                         if (activeLane) { v[105] = asuint((float)v[105]); } // 17F0
                                         if (activeLane) { v[106] = (m[6] ? v[97] : v[106]); } // 17F4
                                         if (activeLane) { v[107] = (m[6] ? v[100] : v[107]); } // 17FC
                                         if (activeLane) { v[108] = (m[6] ? v[102] : v[108]); } // 1804
                                         if (activeLane) { v[52] = (m[14] ? v[101] : v[52]); } // 180C
                                         if (activeLane) { v[53] = (vcc ? v[101] : v[53]); } // 1814
                                         if (activeLane) { v[103] = asuint(mad(asfloat(0xbb808081u), asfloat(v[103]), asfloat(v[22]))); } // 1818
                                         if (activeLane) { v[106] = (m[2] ? v[37] : v[106]); } // 1824
                                         if (activeLane) { v[104] = asuint(mad(asfloat(0xbb808081u), asfloat(v[104]), asfloat(v[38]))); } // 182C
                                         if (activeLane) { v[105] = asuint(mad(asfloat(0xbb808081u), asfloat(v[105]), asfloat(v[54]))); } // 1838
                                         if (activeLane) { v[107] = (m[2] ? v[36] : v[107]); } // 1844
                                         if (activeLane) { v[108] = (m[2] ? v[51] : v[108]); } // 184C
                                         m[0] = activeLane && (1u == v[109]); // 1854
                                         if (activeLane) { v[103] = asuint((asfloat(v[103]) + asfloat(v[106]))); } // 185C
                                         if (activeLane) { v[92] = (m[6] ? v[101] : v[92]); } // 1860
                                         if (activeLane) { v[50] = (m[2] ? v[101] : v[50]); } // 1868
                                         if (activeLane) { v[101] = asuint((asfloat(v[104]) + asfloat(v[107]))); } // 1870
                                         if (activeLane) { v[104] = asuint((asfloat(v[105]) + asfloat(v[108]))); } // 1874
                                         if (activeLane) { v[105] = (m[0] ? v[53] : v[52]); } // 1878
                                         m[10] = activeLane && (2u == v[109]); // 1880
                                         if (activeLane) { v[95] = (m[14] ? v[103] : v[95]); } // 1888
                                         if (activeLane) { v[96] = (vcc ? v[103] : v[96]); } // 1890
                                         if (activeLane) { v[97] = (m[6] ? v[103] : v[97]); } // 1894
                                         if (activeLane) { v[37] = (m[2] ? v[103] : v[37]); } // 189C
                                         if (activeLane) { v[103] = (m[10] ? v[92] : v[105]); } // 18A4
                                         m[8] = activeLane && (3u == v[109]); // 18AC
                                         if (activeLane) { v[105] = (m[0] ? v[88] : v[85]); } // 18B4
                                         if (activeLane) { v[106] = (m[0] ? v[89] : v[86]); } // 18BC
                                         if (activeLane) { v[98] = (m[14] ? v[101] : v[98]); } // 18C4
                                         if (activeLane) { v[99] = (vcc ? v[101] : v[99]); } // 18CC
                                         if (activeLane) { v[100] = (m[6] ? v[101] : v[100]); } // 18D0
                                         if (activeLane) { v[36] = (m[2] ? v[101] : v[36]); } // 18D8
                                         if (activeLane) { v[101] = (m[8] ? v[50] : v[103]); } // 18E0
                                         if (activeLane) { v[103] = (m[0] ? v[87] : v[84]); } // 18E8
                                         if (activeLane) { v[93] = (m[14] ? v[104] : v[93]); } // 18F0
                                         if (activeLane) { v[94] = (vcc ? v[104] : v[94]); } // 18F8
                                         if (activeLane) { v[105] = (m[10] ? v[20] : v[105]); } // 18FC
                                         if (activeLane) { v[106] = (m[10] ? v[18] : v[106]); } // 1904
                                         if (activeLane) { v[103] = (m[10] ? v[19] : v[103]); } // 190C
                                         if (activeLane) { v[107] = (m[0] ? v[99] : v[98]); } // 1914
                                         if (activeLane) { v[102] = (m[6] ? v[104] : v[102]); } // 191C
                                         if (activeLane) { v[108] = (m[0] ? v[94] : v[93]); } // 1924
                                         if (activeLane) { v[51] = (m[2] ? v[104] : v[51]); } // 192C
                                         if (activeLane) { v[104] = (m[8] ? v[35] : v[105]); } // 1934
                                         if (activeLane) { v[105] = (m[8] ? v[21] : v[106]); } // 193C
                                         if (activeLane) { v[103] = (m[8] ? v[34] : v[103]); } // 1944
                                         if (activeLane) { v[106] = (m[0] ? v[96] : v[95]); } // 194C
                                         if (activeLane) { v[101] = asuint((1.0f + asfloat(v[101]))); } // 1954
                                         m[12] = activeLane && (0u == v[109]); // 1958
                                         if (activeLane) { v[109] = ExtractBits(v[90], 12u, 2u); } // 1960
                                         if (activeLane) { v[103] = asuint((float)v[103]); } // 1968
                                         if (activeLane) { v[104] = asuint((float)v[104]); } // 196C
                                         if (activeLane) { v[105] = asuint((float)v[105]); } // 1970
                                         if (activeLane) { v[106] = (m[10] ? v[97] : v[106]); } // 1974
                                         if (activeLane) { v[107] = (m[10] ? v[100] : v[107]); } // 197C
                                         if (activeLane) { v[108] = (m[10] ? v[102] : v[108]); } // 1984
                                         if (activeLane) { v[52] = (m[12] ? v[101] : v[52]); } // 198C
                                         if (activeLane) { v[53] = (m[0] ? v[101] : v[53]); } // 1994
                                         if (activeLane) { v[103] = asuint(mad(asfloat(0xbb808081u), asfloat(v[103]), asfloat(v[23]))); } // 199C
                                         if (activeLane) { v[104] = asuint(mad(asfloat(0xbb808081u), asfloat(v[104]), asfloat(v[39]))); } // 19A8
                                         if (activeLane) { v[105] = asuint(mad(asfloat(0xbb808081u), asfloat(v[105]), asfloat(v[55]))); } // 19B4
                                         if (activeLane) { v[106] = (m[8] ? v[37] : v[106]); } // 19C0
                                         if (activeLane) { v[107] = (m[8] ? v[36] : v[107]); } // 19C8
                                         if (activeLane) { v[108] = (m[8] ? v[51] : v[108]); } // 19D0
                                         vcc = activeLane && (1u == v[109]); // 19D8
                                         if (activeLane) { v[92] = (m[10] ? v[101] : v[92]); } // 19DC
                                         if (activeLane) { v[50] = (m[8] ? v[101] : v[50]); } // 19E4
                                         if (activeLane) { v[101] = asuint((asfloat(v[103]) + asfloat(v[106]))); } // 19EC
                                         if (activeLane) { v[103] = asuint((asfloat(v[104]) + asfloat(v[107]))); } // 19F0
                                         if (activeLane) { v[104] = asuint((asfloat(v[105]) + asfloat(v[108]))); } // 19F4
                                         if (activeLane) { v[105] = (vcc ? v[53] : v[52]); } // 19F8
                                         m[6] = activeLane && (2u == v[109]); // 19FC
                                         if (activeLane) { v[95] = (m[12] ? v[101] : v[95]); } // 1A04
                                         if (activeLane) { v[96] = (m[0] ? v[101] : v[96]); } // 1A0C
                                         if (activeLane) { v[97] = (m[10] ? v[101] : v[97]); } // 1A14
                                         if (activeLane) { v[37] = (m[8] ? v[101] : v[37]); } // 1A1C
                                         if (activeLane) { v[101] = (m[6] ? v[92] : v[105]); } // 1A24
                                         if (activeLane) { v[98] = (m[12] ? v[103] : v[98]); } // 1A2C
                                         if (activeLane) { v[99] = (m[0] ? v[103] : v[99]); } // 1A34
                                         if (activeLane) { v[100] = (m[10] ? v[103] : v[100]); } // 1A3C
                                         if (activeLane) { v[36] = (m[8] ? v[103] : v[36]); } // 1A44
                                         if (activeLane) { v[103] = (vcc ? v[87] : v[84]); } // 1A4C
                                         if (activeLane) { v[105] = (vcc ? v[88] : v[85]); } // 1A50
                                         if (activeLane) { v[106] = (vcc ? v[89] : v[86]); } // 1A54
                                         m[2] = activeLane && (3u == v[109]); // 1A58
                                         if (activeLane) { v[93] = (m[12] ? v[104] : v[93]); } // 1A60
                                         if (activeLane) { v[103] = (m[6] ? v[19] : v[103]); } // 1A68
                                         if (activeLane) { v[94] = (m[0] ? v[104] : v[94]); } // 1A70
                                         if (activeLane) { v[102] = (m[10] ? v[104] : v[102]); } // 1A78
                                         if (activeLane) { v[51] = (m[8] ? v[104] : v[51]); } // 1A80
                                         if (activeLane) { v[104] = (m[6] ? v[20] : v[105]); } // 1A88
                                         if (activeLane) { v[105] = (m[6] ? v[18] : v[106]); } // 1A90
                                         if (activeLane) { v[101] = (m[2] ? v[50] : v[101]); } // 1A98
                                         if (activeLane) { v[103] = (m[2] ? v[34] : v[103]); } // 1AA0
                                         if (activeLane) { v[106] = (vcc ? v[96] : v[95]); } // 1AA8
                                         if (activeLane) { v[104] = (m[2] ? v[35] : v[104]); } // 1AAC
                                         if (activeLane) { v[105] = (m[2] ? v[21] : v[105]); } // 1AB4
                                         if (activeLane) { v[107] = (vcc ? v[99] : v[98]); } // 1ABC
                                         if (activeLane) { v[108] = (vcc ? v[94] : v[93]); } // 1AC0
                                         if (activeLane) { v[101] = asuint((1.0f + asfloat(v[101]))); } // 1AC4
                                         m[12] = activeLane && (0u == v[109]); // 1AC8
                                         if (activeLane) { v[109] = ExtractBits(v[90], 14u, 2u); } // 1AD0
                                         if (activeLane) { v[103] = asuint((float)v[103]); } // 1AD8
                                         if (activeLane) { v[104] = asuint((float)v[104]); } // 1ADC
                                         if (activeLane) { v[105] = asuint((float)v[105]); } // 1AE0
                                         if (activeLane) { v[106] = (m[6] ? v[97] : v[106]); } // 1AE4
                                         if (activeLane) { v[107] = (m[6] ? v[100] : v[107]); } // 1AEC
                                         if (activeLane) { v[108] = (m[6] ? v[102] : v[108]); } // 1AF4
                                         if (activeLane) { v[52] = (m[12] ? v[101] : v[52]); } // 1AFC
                                         if (activeLane) { v[53] = (vcc ? v[101] : v[53]); } // 1B04
                                         if (activeLane) { v[103] = asuint(mad(asfloat(0xbb808081u), asfloat(v[103]), asfloat(v[26]))); } // 1B08
                                         if (activeLane) { v[106] = (m[2] ? v[37] : v[106]); } // 1B14
                                         if (activeLane) { v[104] = asuint(mad(asfloat(0xbb808081u), asfloat(v[104]), asfloat(v[42]))); } // 1B1C
                                         if (activeLane) { v[105] = asuint(mad(asfloat(0xbb808081u), asfloat(v[105]), asfloat(v[58]))); } // 1B28
                                         if (activeLane) { v[107] = (m[2] ? v[36] : v[107]); } // 1B34
                                         if (activeLane) { v[108] = (m[2] ? v[51] : v[108]); } // 1B3C
                                         m[0] = activeLane && (1u == v[109]); // 1B44
                                         if (activeLane) { v[103] = asuint((asfloat(v[103]) + asfloat(v[106]))); } // 1B4C
                                         if (activeLane) { v[92] = (m[6] ? v[101] : v[92]); } // 1B50
                                         if (activeLane) { v[50] = (m[2] ? v[101] : v[50]); } // 1B58
                                         if (activeLane) { v[101] = asuint((asfloat(v[104]) + asfloat(v[107]))); } // 1B60
                                         if (activeLane) { v[104] = asuint((asfloat(v[105]) + asfloat(v[108]))); } // 1B64
                                         if (activeLane) { v[105] = (m[0] ? v[53] : v[52]); } // 1B68
                                         m[10] = activeLane && (2u == v[109]); // 1B70
                                         if (activeLane) { v[95] = (m[12] ? v[103] : v[95]); } // 1B78
                                         if (activeLane) { v[96] = (vcc ? v[103] : v[96]); } // 1B80
                                         if (activeLane) { v[97] = (m[6] ? v[103] : v[97]); } // 1B84
                                         if (activeLane) { v[37] = (m[2] ? v[103] : v[37]); } // 1B8C
                                         if (activeLane) { v[103] = (m[10] ? v[92] : v[105]); } // 1B94
                                         m[8] = activeLane && (3u == v[109]); // 1B9C
                                         if (activeLane) { v[105] = (m[0] ? v[88] : v[85]); } // 1BA4
                                         if (activeLane) { v[106] = (m[0] ? v[89] : v[86]); } // 1BAC
                                         if (activeLane) { v[98] = (m[12] ? v[101] : v[98]); } // 1BB4
                                         if (activeLane) { v[99] = (vcc ? v[101] : v[99]); } // 1BBC
                                         if (activeLane) { v[100] = (m[6] ? v[101] : v[100]); } // 1BC0
                                         if (activeLane) { v[36] = (m[2] ? v[101] : v[36]); } // 1BC8
                                         if (activeLane) { v[101] = (m[8] ? v[50] : v[103]); } // 1BD0
                                         if (activeLane) { v[103] = (m[0] ? v[87] : v[84]); } // 1BD8
                                         if (activeLane) { v[93] = (m[12] ? v[104] : v[93]); } // 1BE0
                                         if (activeLane) { v[94] = (vcc ? v[104] : v[94]); } // 1BE8
                                         if (activeLane) { v[105] = (m[10] ? v[20] : v[105]); } // 1BEC
                                         if (activeLane) { v[106] = (m[10] ? v[18] : v[106]); } // 1BF4
                                         if (activeLane) { v[103] = (m[10] ? v[19] : v[103]); } // 1BFC
                                         if (activeLane) { v[107] = (m[0] ? v[99] : v[98]); } // 1C04
                                         if (activeLane) { v[102] = (m[6] ? v[104] : v[102]); } // 1C0C
                                         if (activeLane) { v[108] = (m[0] ? v[94] : v[93]); } // 1C14
                                         if (activeLane) { v[51] = (m[2] ? v[104] : v[51]); } // 1C1C
                                         if (activeLane) { v[104] = (m[8] ? v[35] : v[105]); } // 1C24
                                         if (activeLane) { v[105] = (m[8] ? v[21] : v[106]); } // 1C2C
                                         if (activeLane) { v[103] = (m[8] ? v[34] : v[103]); } // 1C34
                                         if (activeLane) { v[106] = (m[0] ? v[96] : v[95]); } // 1C3C
                                         if (activeLane) { v[101] = asuint((1.0f + asfloat(v[101]))); } // 1C44
                                         m[12] = activeLane && (0u == v[109]); // 1C48
                                         if (activeLane) { v[109] = ExtractBits(v[90], 16u, 2u); } // 1C50
                                         if (activeLane) { v[103] = asuint((float)v[103]); } // 1C58
                                         if (activeLane) { v[104] = asuint((float)v[104]); } // 1C5C
                                         if (activeLane) { v[105] = asuint((float)v[105]); } // 1C60
                                         if (activeLane) { v[106] = (m[10] ? v[97] : v[106]); } // 1C64
                                         if (activeLane) { v[107] = (m[10] ? v[100] : v[107]); } // 1C6C
                                         if (activeLane) { v[108] = (m[10] ? v[102] : v[108]); } // 1C74
                                         if (activeLane) { v[52] = (m[12] ? v[101] : v[52]); } // 1C7C
                                         if (activeLane) { v[53] = (m[0] ? v[101] : v[53]); } // 1C84
                                         if (activeLane) { v[103] = asuint(mad(asfloat(0xbb808081u), asfloat(v[103]), asfloat(v[27]))); } // 1C8C
                                         if (activeLane) { v[104] = asuint(mad(asfloat(0xbb808081u), asfloat(v[104]), asfloat(v[43]))); } // 1C98
                                         if (activeLane) { v[105] = asuint(mad(asfloat(0xbb808081u), asfloat(v[105]), asfloat(v[59]))); } // 1CA4
                                         if (activeLane) { v[106] = (m[8] ? v[37] : v[106]); } // 1CB0
                                         if (activeLane) { v[107] = (m[8] ? v[36] : v[107]); } // 1CB8
                                         if (activeLane) { v[108] = (m[8] ? v[51] : v[108]); } // 1CC0
                                         vcc = activeLane && (1u == v[109]); // 1CC8
                                         if (activeLane) { v[92] = (m[10] ? v[101] : v[92]); } // 1CCC
                                         if (activeLane) { v[50] = (m[8] ? v[101] : v[50]); } // 1CD4
                                         if (activeLane) { v[101] = asuint((asfloat(v[103]) + asfloat(v[106]))); } // 1CDC
                                         if (activeLane) { v[103] = asuint((asfloat(v[104]) + asfloat(v[107]))); } // 1CE0
                                         if (activeLane) { v[104] = asuint((asfloat(v[105]) + asfloat(v[108]))); } // 1CE4
                                         if (activeLane) { v[105] = (vcc ? v[53] : v[52]); } // 1CE8
                                         m[6] = activeLane && (2u == v[109]); // 1CEC
                                         if (activeLane) { v[95] = (m[12] ? v[101] : v[95]); } // 1CF4
                                         if (activeLane) { v[96] = (m[0] ? v[101] : v[96]); } // 1CFC
                                         if (activeLane) { v[97] = (m[10] ? v[101] : v[97]); } // 1D04
                                         if (activeLane) { v[37] = (m[8] ? v[101] : v[37]); } // 1D0C
                                         if (activeLane) { v[101] = (m[6] ? v[92] : v[105]); } // 1D14
                                         if (activeLane) { v[98] = (m[12] ? v[103] : v[98]); } // 1D1C
                                         if (activeLane) { v[99] = (m[0] ? v[103] : v[99]); } // 1D24
                                         if (activeLane) { v[100] = (m[10] ? v[103] : v[100]); } // 1D2C
                                         if (activeLane) { v[36] = (m[8] ? v[103] : v[36]); } // 1D34
                                         if (activeLane) { v[103] = (vcc ? v[87] : v[84]); } // 1D3C
                                         if (activeLane) { v[105] = (vcc ? v[88] : v[85]); } // 1D40
                                         if (activeLane) { v[106] = (vcc ? v[89] : v[86]); } // 1D44
                                         m[2] = activeLane && (3u == v[109]); // 1D48
                                         if (activeLane) { v[93] = (m[12] ? v[104] : v[93]); } // 1D50
                                         if (activeLane) { v[103] = (m[6] ? v[19] : v[103]); } // 1D58
                                         if (activeLane) { v[94] = (m[0] ? v[104] : v[94]); } // 1D60
                                         if (activeLane) { v[102] = (m[10] ? v[104] : v[102]); } // 1D68
                                         if (activeLane) { v[51] = (m[8] ? v[104] : v[51]); } // 1D70
                                         if (activeLane) { v[104] = (m[6] ? v[20] : v[105]); } // 1D78
                                         if (activeLane) { v[105] = (m[6] ? v[18] : v[106]); } // 1D80
                                         if (activeLane) { v[101] = (m[2] ? v[50] : v[101]); } // 1D88
                                         if (activeLane) { v[103] = (m[2] ? v[34] : v[103]); } // 1D90
                                         if (activeLane) { v[106] = (vcc ? v[96] : v[95]); } // 1D98
                                         if (activeLane) { v[104] = (m[2] ? v[35] : v[104]); } // 1D9C
                                         if (activeLane) { v[105] = (m[2] ? v[21] : v[105]); } // 1DA4
                                         if (activeLane) { v[107] = (vcc ? v[99] : v[98]); } // 1DAC
                                         if (activeLane) { v[108] = (vcc ? v[94] : v[93]); } // 1DB0
                                         if (activeLane) { v[101] = asuint((1.0f + asfloat(v[101]))); } // 1DB4
                                         m[12] = activeLane && (0u == v[109]); // 1DB8
                                         if (activeLane) { v[109] = ExtractBits(v[90], 18u, 2u); } // 1DC0
                                         if (activeLane) { v[103] = asuint((float)v[103]); } // 1DC8
                                         if (activeLane) { v[104] = asuint((float)v[104]); } // 1DCC
                                         if (activeLane) { v[105] = asuint((float)v[105]); } // 1DD0
                                         if (activeLane) { v[106] = (m[6] ? v[97] : v[106]); } // 1DD4
                                         if (activeLane) { v[107] = (m[6] ? v[100] : v[107]); } // 1DDC
                                         if (activeLane) { v[108] = (m[6] ? v[102] : v[108]); } // 1DE4
                                         if (activeLane) { v[52] = (m[12] ? v[101] : v[52]); } // 1DEC
                                         if (activeLane) { v[53] = (vcc ? v[101] : v[53]); } // 1DF4
                                         if (activeLane) { v[103] = asuint(mad(asfloat(0xbb808081u), asfloat(v[103]), asfloat(v[33]))); } // 1DF8
                                         if (activeLane) { v[106] = (m[2] ? v[37] : v[106]); } // 1E04
                                         if (activeLane) { v[104] = asuint(mad(asfloat(0xbb808081u), asfloat(v[104]), asfloat(v[49]))); } // 1E0C
                                         if (activeLane) { v[105] = asuint(mad(asfloat(0xbb808081u), asfloat(v[105]), asfloat(v[65]))); } // 1E18
                                         if (activeLane) { v[107] = (m[2] ? v[36] : v[107]); } // 1E24
                                         if (activeLane) { v[108] = (m[2] ? v[51] : v[108]); } // 1E2C
                                         m[0] = activeLane && (1u == v[109]); // 1E34
                                         if (activeLane) { v[103] = asuint((asfloat(v[103]) + asfloat(v[106]))); } // 1E3C
                                         if (activeLane) { v[92] = (m[6] ? v[101] : v[92]); } // 1E40
                                         if (activeLane) { v[50] = (m[2] ? v[101] : v[50]); } // 1E48
                                         if (activeLane) { v[101] = asuint((asfloat(v[104]) + asfloat(v[107]))); } // 1E50
                                         if (activeLane) { v[104] = asuint((asfloat(v[105]) + asfloat(v[108]))); } // 1E54
                                         if (activeLane) { v[105] = (m[0] ? v[53] : v[52]); } // 1E58
                                         m[10] = activeLane && (2u == v[109]); // 1E60
                                         if (activeLane) { v[95] = (m[12] ? v[103] : v[95]); } // 1E68
                                         if (activeLane) { v[96] = (vcc ? v[103] : v[96]); } // 1E70
                                         if (activeLane) { v[97] = (m[6] ? v[103] : v[97]); } // 1E74
                                         if (activeLane) { v[37] = (m[2] ? v[103] : v[37]); } // 1E7C
                                         if (activeLane) { v[103] = (m[10] ? v[92] : v[105]); } // 1E84
                                         m[8] = activeLane && (3u == v[109]); // 1E8C
                                         if (activeLane) { v[105] = (m[0] ? v[88] : v[85]); } // 1E94
                                         if (activeLane) { v[106] = (m[0] ? v[89] : v[86]); } // 1E9C
                                         if (activeLane) { v[98] = (m[12] ? v[101] : v[98]); } // 1EA4
                                         if (activeLane) { v[99] = (vcc ? v[101] : v[99]); } // 1EAC
                                         if (activeLane) { v[100] = (m[6] ? v[101] : v[100]); } // 1EB0
                                         if (activeLane) { v[36] = (m[2] ? v[101] : v[36]); } // 1EB8
                                         if (activeLane) { v[101] = (m[8] ? v[50] : v[103]); } // 1EC0
                                         if (activeLane) { v[103] = (m[0] ? v[87] : v[84]); } // 1EC8
                                         if (activeLane) { v[93] = (m[12] ? v[104] : v[93]); } // 1ED0
                                         if (activeLane) { v[94] = (vcc ? v[104] : v[94]); } // 1ED8
                                         if (activeLane) { v[105] = (m[10] ? v[20] : v[105]); } // 1EDC
                                         if (activeLane) { v[106] = (m[10] ? v[18] : v[106]); } // 1EE4
                                         if (activeLane) { v[103] = (m[10] ? v[19] : v[103]); } // 1EEC
                                         if (activeLane) { v[107] = (m[0] ? v[99] : v[98]); } // 1EF4
                                         if (activeLane) { v[102] = (m[6] ? v[104] : v[102]); } // 1EFC
                                         if (activeLane) { v[108] = (m[0] ? v[94] : v[93]); } // 1F04
                                         if (activeLane) { v[51] = (m[2] ? v[104] : v[51]); } // 1F0C
                                         if (activeLane) { v[104] = (m[8] ? v[35] : v[105]); } // 1F14
                                         if (activeLane) { v[105] = (m[8] ? v[21] : v[106]); } // 1F1C
                                         if (activeLane) { v[103] = (m[8] ? v[34] : v[103]); } // 1F24
                                         if (activeLane) { v[106] = (m[0] ? v[96] : v[95]); } // 1F2C
                                         if (activeLane) { v[101] = asuint((1.0f + asfloat(v[101]))); } // 1F34
                                         m[12] = activeLane && (0u == v[109]); // 1F38
                                         if (activeLane) { v[109] = ExtractBits(v[90], 20u, 2u); } // 1F40
                                         if (activeLane) { v[103] = asuint((float)v[103]); } // 1F48
                                         if (activeLane) { v[104] = asuint((float)v[104]); } // 1F4C
                                         if (activeLane) { v[105] = asuint((float)v[105]); } // 1F50
                                         if (activeLane) { v[106] = (m[10] ? v[97] : v[106]); } // 1F54
                                         if (activeLane) { v[107] = (m[10] ? v[100] : v[107]); } // 1F5C
                                         if (activeLane) { v[108] = (m[10] ? v[102] : v[108]); } // 1F64
                                         if (activeLane) { v[52] = (m[12] ? v[101] : v[52]); } // 1F6C
                                         if (activeLane) { v[53] = (m[0] ? v[101] : v[53]); } // 1F74
                                         if (activeLane) { v[103] = asuint(mad(asfloat(0xbb808081u), asfloat(v[103]), asfloat(v[32]))); } // 1F7C
                                         if (activeLane) { v[104] = asuint(mad(asfloat(0xbb808081u), asfloat(v[104]), asfloat(v[48]))); } // 1F88
                                         if (activeLane) { v[105] = asuint(mad(asfloat(0xbb808081u), asfloat(v[105]), asfloat(v[64]))); } // 1F94
                                         if (activeLane) { v[106] = (m[8] ? v[37] : v[106]); } // 1FA0
                                         if (activeLane) { v[107] = (m[8] ? v[36] : v[107]); } // 1FA8
                                         if (activeLane) { v[108] = (m[8] ? v[51] : v[108]); } // 1FB0
                                         vcc = activeLane && (1u == v[109]); // 1FB8
                                         if (activeLane) { v[92] = (m[10] ? v[101] : v[92]); } // 1FBC
                                         if (activeLane) { v[50] = (m[8] ? v[101] : v[50]); } // 1FC4
                                         if (activeLane) { v[101] = asuint((asfloat(v[103]) + asfloat(v[106]))); } // 1FCC
                                         if (activeLane) { v[103] = asuint((asfloat(v[104]) + asfloat(v[107]))); } // 1FD0
                                         if (activeLane) { v[104] = asuint((asfloat(v[105]) + asfloat(v[108]))); } // 1FD4
                                         if (activeLane) { v[105] = (vcc ? v[53] : v[52]); } // 1FD8
                                         m[6] = activeLane && (2u == v[109]); // 1FDC
                                         if (activeLane) { v[95] = (m[12] ? v[101] : v[95]); } // 1FE4
                                         if (activeLane) { v[96] = (m[0] ? v[101] : v[96]); } // 1FEC
                                         if (activeLane) { v[97] = (m[10] ? v[101] : v[97]); } // 1FF4
                                         if (activeLane) { v[37] = (m[8] ? v[101] : v[37]); } // 1FFC
                                         if (activeLane) { v[101] = (m[6] ? v[92] : v[105]); } // 2004
                                         if (activeLane) { v[98] = (m[12] ? v[103] : v[98]); } // 200C
                                         if (activeLane) { v[99] = (m[0] ? v[103] : v[99]); } // 2014
                                         if (activeLane) { v[100] = (m[10] ? v[103] : v[100]); } // 201C
                                         if (activeLane) { v[36] = (m[8] ? v[103] : v[36]); } // 2024
                                         if (activeLane) { v[103] = (vcc ? v[87] : v[84]); } // 202C
                                         if (activeLane) { v[105] = (vcc ? v[88] : v[85]); } // 2030
                                         if (activeLane) { v[106] = (vcc ? v[89] : v[86]); } // 2034
                                         m[2] = activeLane && (3u == v[109]); // 2038
                                         if (activeLane) { v[93] = (m[12] ? v[104] : v[93]); } // 2040
                                         if (activeLane) { v[103] = (m[6] ? v[19] : v[103]); } // 2048
                                         if (activeLane) { v[94] = (m[0] ? v[104] : v[94]); } // 2050
                                         if (activeLane) { v[102] = (m[10] ? v[104] : v[102]); } // 2058
                                         if (activeLane) { v[51] = (m[8] ? v[104] : v[51]); } // 2060
                                         if (activeLane) { v[104] = (m[6] ? v[20] : v[105]); } // 2068
                                         if (activeLane) { v[105] = (m[6] ? v[18] : v[106]); } // 2070
                                         if (activeLane) { v[101] = (m[2] ? v[50] : v[101]); } // 2078
                                         if (activeLane) { v[103] = (m[2] ? v[34] : v[103]); } // 2080
                                         if (activeLane) { v[106] = (vcc ? v[96] : v[95]); } // 2088
                                         if (activeLane) { v[104] = (m[2] ? v[35] : v[104]); } // 208C
                                         if (activeLane) { v[105] = (m[2] ? v[21] : v[105]); } // 2094
                                         if (activeLane) { v[107] = (vcc ? v[99] : v[98]); } // 209C
                                         if (activeLane) { v[108] = (vcc ? v[94] : v[93]); } // 20A0
                                         if (activeLane) { v[101] = asuint((1.0f + asfloat(v[101]))); } // 20A4
                                         m[12] = activeLane && (0u == v[109]); // 20A8
                                         if (activeLane) { v[109] = ExtractBits(v[90], 22u, 2u); } // 20B0
                                         if (activeLane) { v[103] = asuint((float)v[103]); } // 20B8
                                         if (activeLane) { v[104] = asuint((float)v[104]); } // 20BC
                                         if (activeLane) { v[105] = asuint((float)v[105]); } // 20C0
                                         if (activeLane) { v[106] = (m[6] ? v[97] : v[106]); } // 20C4
                                         if (activeLane) { v[107] = (m[6] ? v[100] : v[107]); } // 20CC
                                         if (activeLane) { v[108] = (m[6] ? v[102] : v[108]); } // 20D4
                                         if (activeLane) { v[52] = (m[12] ? v[101] : v[52]); } // 20DC
                                         if (activeLane) { v[53] = (vcc ? v[101] : v[53]); } // 20E4
                                         if (activeLane) { v[103] = asuint(mad(asfloat(0xbb808081u), asfloat(v[103]), asfloat(v[69]))); } // 20E8
                                         if (activeLane) { v[106] = (m[2] ? v[37] : v[106]); } // 20F4
                                         if (activeLane) { v[104] = asuint(mad(asfloat(0xbb808081u), asfloat(v[104]), asfloat(v[73]))); } // 20FC
                                         if (activeLane) { v[105] = asuint(mad(asfloat(0xbb808081u), asfloat(v[105]), asfloat(v[77]))); } // 2108
                                         if (activeLane) { v[107] = (m[2] ? v[36] : v[107]); } // 2114
                                         if (activeLane) { v[108] = (m[2] ? v[51] : v[108]); } // 211C
                                         m[0] = activeLane && (1u == v[109]); // 2124
                                         if (activeLane) { v[103] = asuint((asfloat(v[103]) + asfloat(v[106]))); } // 212C
                                         if (activeLane) { v[92] = (m[6] ? v[101] : v[92]); } // 2130
                                         if (activeLane) { v[50] = (m[2] ? v[101] : v[50]); } // 2138
                                         if (activeLane) { v[101] = asuint((asfloat(v[104]) + asfloat(v[107]))); } // 2140
                                         if (activeLane) { v[104] = asuint((asfloat(v[105]) + asfloat(v[108]))); } // 2144
                                         if (activeLane) { v[105] = (m[0] ? v[53] : v[52]); } // 2148
                                         m[10] = activeLane && (2u == v[109]); // 2150
                                         if (activeLane) { v[95] = (m[12] ? v[103] : v[95]); } // 2158
                                         if (activeLane) { v[96] = (vcc ? v[103] : v[96]); } // 2160
                                         if (activeLane) { v[97] = (m[6] ? v[103] : v[97]); } // 2164
                                         if (activeLane) { v[37] = (m[2] ? v[103] : v[37]); } // 216C
                                         if (activeLane) { v[103] = (m[10] ? v[92] : v[105]); } // 2174
                                         m[8] = activeLane && (3u == v[109]); // 217C
                                         if (activeLane) { v[105] = (m[0] ? v[88] : v[85]); } // 2184
                                         if (activeLane) { v[106] = (m[0] ? v[89] : v[86]); } // 218C
                                         if (activeLane) { v[98] = (m[12] ? v[101] : v[98]); } // 2194
                                         if (activeLane) { v[99] = (vcc ? v[101] : v[99]); } // 219C
                                         if (activeLane) { v[100] = (m[6] ? v[101] : v[100]); } // 21A0
                                         if (activeLane) { v[36] = (m[2] ? v[101] : v[36]); } // 21A8
                                         if (activeLane) { v[101] = (m[8] ? v[50] : v[103]); } // 21B0
                                         if (activeLane) { v[103] = (m[0] ? v[87] : v[84]); } // 21B8
                                         if (activeLane) { v[93] = (m[12] ? v[104] : v[93]); } // 21C0
                                         if (activeLane) { v[94] = (vcc ? v[104] : v[94]); } // 21C8
                                         if (activeLane) { v[105] = (m[10] ? v[20] : v[105]); } // 21CC
                                         if (activeLane) { v[106] = (m[10] ? v[18] : v[106]); } // 21D4
                                         if (activeLane) { v[103] = (m[10] ? v[19] : v[103]); } // 21DC
                                         if (activeLane) { v[107] = (m[0] ? v[99] : v[98]); } // 21E4
                                         if (activeLane) { v[102] = (m[6] ? v[104] : v[102]); } // 21EC
                                         if (activeLane) { v[108] = (m[0] ? v[94] : v[93]); } // 21F4
                                         if (activeLane) { v[51] = (m[2] ? v[104] : v[51]); } // 21FC
                                         if (activeLane) { v[104] = (m[8] ? v[35] : v[105]); } // 2204
                                         if (activeLane) { v[105] = (m[8] ? v[21] : v[106]); } // 220C
                                         if (activeLane) { v[103] = (m[8] ? v[34] : v[103]); } // 2214
                                         if (activeLane) { v[106] = (m[0] ? v[96] : v[95]); } // 221C
                                         if (activeLane) { v[101] = asuint((1.0f + asfloat(v[101]))); } // 2224
                                         m[12] = activeLane && (0u == v[109]); // 2228
                                         if (activeLane) { v[109] = ExtractBits(v[90], 24u, 2u); } // 2230
                                         if (activeLane) { v[103] = asuint((float)v[103]); } // 2238
                                         if (activeLane) { v[104] = asuint((float)v[104]); } // 223C
                                         if (activeLane) { v[105] = asuint((float)v[105]); } // 2240
                                         if (activeLane) { v[106] = (m[10] ? v[97] : v[106]); } // 2244
                                         if (activeLane) { v[107] = (m[10] ? v[100] : v[107]); } // 224C
                                         if (activeLane) { v[108] = (m[10] ? v[102] : v[108]); } // 2254
                                         if (activeLane) { v[52] = (m[12] ? v[101] : v[52]); } // 225C
                                         if (activeLane) { v[53] = (m[0] ? v[101] : v[53]); } // 2264
                                         if (activeLane) { v[103] = asuint(mad(asfloat(0xbb808081u), asfloat(v[103]), asfloat(v[68]))); } // 226C
                                         if (activeLane) { v[104] = asuint(mad(asfloat(0xbb808081u), asfloat(v[104]), asfloat(v[72]))); } // 2278
                                         if (activeLane) { v[105] = asuint(mad(asfloat(0xbb808081u), asfloat(v[105]), asfloat(v[76]))); } // 2284
                                         if (activeLane) { v[106] = (m[8] ? v[37] : v[106]); } // 2290
                                         if (activeLane) { v[107] = (m[8] ? v[36] : v[107]); } // 2298
                                         if (activeLane) { v[108] = (m[8] ? v[51] : v[108]); } // 22A0
                                         vcc = activeLane && (1u == v[109]); // 22A8
                                         if (activeLane) { v[92] = (m[10] ? v[101] : v[92]); } // 22AC
                                         if (activeLane) { v[50] = (m[8] ? v[101] : v[50]); } // 22B4
                                         if (activeLane) { v[101] = asuint((asfloat(v[103]) + asfloat(v[106]))); } // 22BC
                                         if (activeLane) { v[103] = asuint((asfloat(v[104]) + asfloat(v[107]))); } // 22C0
                                         if (activeLane) { v[104] = asuint((asfloat(v[105]) + asfloat(v[108]))); } // 22C4
                                         if (activeLane) { v[105] = (vcc ? v[53] : v[52]); } // 22C8
                                         m[6] = activeLane && (2u == v[109]); // 22CC
                                         if (activeLane) { v[95] = (m[12] ? v[101] : v[95]); } // 22D4
                                         if (activeLane) { v[96] = (m[0] ? v[101] : v[96]); } // 22DC
                                         if (activeLane) { v[97] = (m[10] ? v[101] : v[97]); } // 22E4
                                         if (activeLane) { v[37] = (m[8] ? v[101] : v[37]); } // 22EC
                                         if (activeLane) { v[101] = (m[6] ? v[92] : v[105]); } // 22F4
                                         if (activeLane) { v[98] = (m[12] ? v[103] : v[98]); } // 22FC
                                         if (activeLane) { v[99] = (m[0] ? v[103] : v[99]); } // 2304
                                         if (activeLane) { v[100] = (m[10] ? v[103] : v[100]); } // 230C
                                         if (activeLane) { v[36] = (m[8] ? v[103] : v[36]); } // 2314
                                         if (activeLane) { v[103] = (vcc ? v[87] : v[84]); } // 231C
                                         if (activeLane) { v[105] = (vcc ? v[88] : v[85]); } // 2320
                                         if (activeLane) { v[106] = (vcc ? v[89] : v[86]); } // 2324
                                         m[2] = activeLane && (3u == v[109]); // 2328
                                         if (activeLane) { v[93] = (m[12] ? v[104] : v[93]); } // 2330
                                         if (activeLane) { v[103] = (m[6] ? v[19] : v[103]); } // 2338
                                         if (activeLane) { v[94] = (m[0] ? v[104] : v[94]); } // 2340
                                         if (activeLane) { v[102] = (m[10] ? v[104] : v[102]); } // 2348
                                         if (activeLane) { v[51] = (m[8] ? v[104] : v[51]); } // 2350
                                         if (activeLane) { v[104] = (m[6] ? v[20] : v[105]); } // 2358
                                         if (activeLane) { v[105] = (m[6] ? v[18] : v[106]); } // 2360
                                         if (activeLane) { v[101] = (m[2] ? v[50] : v[101]); } // 2368
                                         if (activeLane) { v[103] = (m[2] ? v[34] : v[103]); } // 2370
                                         if (activeLane) { v[106] = (vcc ? v[96] : v[95]); } // 2378
                                         if (activeLane) { v[104] = (m[2] ? v[35] : v[104]); } // 237C
                                         if (activeLane) { v[105] = (m[2] ? v[21] : v[105]); } // 2384
                                         if (activeLane) { v[107] = (vcc ? v[99] : v[98]); } // 238C
                                         if (activeLane) { v[108] = (vcc ? v[94] : v[93]); } // 2390
                                         if (activeLane) { v[101] = asuint((1.0f + asfloat(v[101]))); } // 2394
                                         m[12] = activeLane && (0u == v[109]); // 2398
                                         if (activeLane) { v[109] = ExtractBits(v[90], 26u, 2u); } // 23A0
                                         if (activeLane) { v[103] = asuint((float)v[103]); } // 23A8
                                         if (activeLane) { v[104] = asuint((float)v[104]); } // 23AC
                                         if (activeLane) { v[105] = asuint((float)v[105]); } // 23B0
                                         if (activeLane) { v[106] = (m[6] ? v[97] : v[106]); } // 23B4
                                         if (activeLane) { v[107] = (m[6] ? v[100] : v[107]); } // 23BC
                                         if (activeLane) { v[108] = (m[6] ? v[102] : v[108]); } // 23C4
                                         if (activeLane) { v[52] = (m[12] ? v[101] : v[52]); } // 23CC
                                         if (activeLane) { v[53] = (vcc ? v[101] : v[53]); } // 23D4
                                         if (activeLane) { v[103] = asuint(mad(asfloat(0xbb808081u), asfloat(v[103]), asfloat(v[30]))); } // 23D8
                                         if (activeLane) { v[106] = (m[2] ? v[37] : v[106]); } // 23E4
                                         if (activeLane) { v[104] = asuint(mad(asfloat(0xbb808081u), asfloat(v[104]), asfloat(v[46]))); } // 23EC
                                         if (activeLane) { v[105] = asuint(mad(asfloat(0xbb808081u), asfloat(v[105]), asfloat(v[62]))); } // 23F8
                                         if (activeLane) { v[107] = (m[2] ? v[36] : v[107]); } // 2404
                                         if (activeLane) { v[108] = (m[2] ? v[51] : v[108]); } // 240C
                                         m[0] = activeLane && (1u == v[109]); // 2414
                                         if (activeLane) { v[103] = asuint((asfloat(v[103]) + asfloat(v[106]))); } // 241C
                                         if (activeLane) { v[92] = (m[6] ? v[101] : v[92]); } // 2420
                                         if (activeLane) { v[50] = (m[2] ? v[101] : v[50]); } // 2428
                                         if (activeLane) { v[101] = asuint((asfloat(v[104]) + asfloat(v[107]))); } // 2430
                                         if (activeLane) { v[104] = asuint((asfloat(v[105]) + asfloat(v[108]))); } // 2434
                                         if (activeLane) { v[105] = (m[0] ? v[53] : v[52]); } // 2438
                                         m[10] = activeLane && (2u == v[109]); // 2440
                                         if (activeLane) { v[95] = (m[12] ? v[103] : v[95]); } // 2448
                                         if (activeLane) { v[96] = (vcc ? v[103] : v[96]); } // 2450
                                         if (activeLane) { v[97] = (m[6] ? v[103] : v[97]); } // 2454
                                         if (activeLane) { v[37] = (m[2] ? v[103] : v[37]); } // 245C
                                         if (activeLane) { v[103] = (m[10] ? v[92] : v[105]); } // 2464
                                         m[8] = activeLane && (3u == v[109]); // 246C
                                         if (activeLane) { v[105] = (m[0] ? v[88] : v[85]); } // 2474
                                         if (activeLane) { v[106] = (m[0] ? v[89] : v[86]); } // 247C
                                         if (activeLane) { v[98] = (m[12] ? v[101] : v[98]); } // 2484
                                         if (activeLane) { v[99] = (vcc ? v[101] : v[99]); } // 248C
                                         if (activeLane) { v[100] = (m[6] ? v[101] : v[100]); } // 2490
                                         if (activeLane) { v[36] = (m[2] ? v[101] : v[36]); } // 2498
                                         if (activeLane) { v[101] = (m[8] ? v[50] : v[103]); } // 24A0
                                         if (activeLane) { v[103] = (m[0] ? v[87] : v[84]); } // 24A8
                                         if (activeLane) { v[93] = (m[12] ? v[104] : v[93]); } // 24B0
                                         if (activeLane) { v[94] = (vcc ? v[104] : v[94]); } // 24B8
                                         if (activeLane) { v[105] = (m[10] ? v[20] : v[105]); } // 24BC
                                         if (activeLane) { v[106] = (m[10] ? v[18] : v[106]); } // 24C4
                                         if (activeLane) { v[103] = (m[10] ? v[19] : v[103]); } // 24CC
                                         if (activeLane) { v[107] = (m[0] ? v[99] : v[98]); } // 24D4
                                         if (activeLane) { v[102] = (m[6] ? v[104] : v[102]); } // 24DC
                                         if (activeLane) { v[108] = (m[0] ? v[94] : v[93]); } // 24E4
                                         if (activeLane) { v[51] = (m[2] ? v[104] : v[51]); } // 24EC
                                         if (activeLane) { v[104] = (m[8] ? v[35] : v[105]); } // 24F4
                                         if (activeLane) { v[105] = (m[8] ? v[21] : v[106]); } // 24FC
                                         if (activeLane) { v[103] = (m[8] ? v[34] : v[103]); } // 2504
                                         if (activeLane) { v[106] = (m[0] ? v[96] : v[95]); } // 250C
                                         if (activeLane) { v[101] = asuint((1.0f + asfloat(v[101]))); } // 2514
                                         m[12] = activeLane && (0u == v[109]); // 2518
                                         if (activeLane) { v[109] = ExtractBits(v[90], 28u, 2u); } // 2520
                                         if (activeLane) { v[103] = asuint((float)v[103]); } // 2528
                                         if (activeLane) { v[104] = asuint((float)v[104]); } // 252C
                                         if (activeLane) { v[105] = asuint((float)v[105]); } // 2530
                                         if (activeLane) { v[106] = (m[10] ? v[97] : v[106]); } // 2534
                                         if (activeLane) { v[107] = (m[10] ? v[100] : v[107]); } // 253C
                                         if (activeLane) { v[108] = (m[10] ? v[102] : v[108]); } // 2544
                                         if (activeLane) { v[52] = (m[12] ? v[101] : v[52]); } // 254C
                                         if (activeLane) { v[53] = (m[0] ? v[101] : v[53]); } // 2554
                                         if (activeLane) { v[103] = asuint(mad(asfloat(0xbb808081u), asfloat(v[103]), asfloat(v[31]))); } // 255C
                                         if (activeLane) { v[104] = asuint(mad(asfloat(0xbb808081u), asfloat(v[104]), asfloat(v[47]))); } // 2568
                                         if (activeLane) { v[105] = asuint(mad(asfloat(0xbb808081u), asfloat(v[105]), asfloat(v[63]))); } // 2574
                                         if (activeLane) { v[106] = (m[8] ? v[37] : v[106]); } // 2580
                                         if (activeLane) { v[107] = (m[8] ? v[36] : v[107]); } // 2588
                                         if (activeLane) { v[108] = (m[8] ? v[51] : v[108]); } // 2590
                                         vcc = activeLane && (1u == v[109]); // 2598
                                         if (activeLane) { v[92] = (m[10] ? v[101] : v[92]); } // 259C
                                         if (activeLane) { v[50] = (m[8] ? v[101] : v[50]); } // 25A4
                                         if (activeLane) { v[101] = asuint((asfloat(v[103]) + asfloat(v[106]))); } // 25AC
                                         if (activeLane) { v[103] = asuint((asfloat(v[104]) + asfloat(v[107]))); } // 25B0
                                         if (activeLane) { v[104] = asuint((asfloat(v[105]) + asfloat(v[108]))); } // 25B4
                                         if (activeLane) { v[105] = (vcc ? v[53] : v[52]); } // 25B8
                                         m[6] = activeLane && (2u == v[109]); // 25BC
                                         if (activeLane) { v[95] = (m[12] ? v[101] : v[95]); } // 25C4
                                         if (activeLane) { v[96] = (m[0] ? v[101] : v[96]); } // 25CC
                                         if (activeLane) { v[97] = (m[10] ? v[101] : v[97]); } // 25D4
                                         if (activeLane) { v[101] = (m[8] ? v[101] : v[37]); } // 25DC
                                         if (activeLane) { v[37] = (m[6] ? v[92] : v[105]); } // 25E4
                                         m[2] = activeLane && (3u == v[109]); // 25EC
                                         if (activeLane) { v[98] = (m[12] ? v[103] : v[98]); } // 25F4
                                         if (activeLane) { v[99] = (m[0] ? v[103] : v[99]); } // 25FC
                                         if (activeLane) { v[100] = (m[10] ? v[103] : v[100]); } // 2604
                                         if (activeLane) { v[103] = (m[8] ? v[103] : v[36]); } // 260C
                                         if (activeLane) { v[36] = (m[2] ? v[50] : v[37]); } // 2614
                                         if (activeLane) { v[37] = (vcc ? v[87] : v[84]); } // 261C
                                         if (activeLane) { v[106] = (vcc ? v[89] : v[86]); } // 2620
                                         if (activeLane) { v[102] = (m[10] ? v[104] : v[102]); } // 2624
                                         if (activeLane) { v[93] = (m[12] ? v[104] : v[93]); } // 262C
                                         if (activeLane) { v[105] = asuint((1.0f + asfloat(v[36]))); } // 2634
                                         if (activeLane) { v[36] = (vcc ? v[88] : v[85]); } // 2638
                                         if (activeLane) { v[94] = (m[0] ? v[104] : v[94]); } // 263C
                                         if (activeLane) { v[37] = (m[6] ? v[19] : v[37]); } // 2644
                                         if (activeLane) { v[104] = (m[8] ? v[104] : v[51]); } // 264C
                                         if (activeLane) { v[51] = (m[6] ? v[18] : v[106]); } // 2654
                                         if (activeLane) { v[36] = (m[6] ? v[20] : v[36]); } // 265C
                                         if (activeLane) { v[106] = (vcc ? v[96] : v[95]); } // 2664
                                         if (activeLane) { v[37] = (m[2] ? v[34] : v[37]); } // 2668
                                         if (activeLane) { v[107] = (vcc ? v[99] : v[98]); } // 2670
                                         if (activeLane) { v[51] = (m[2] ? v[21] : v[51]); } // 2674
                                         if (activeLane) { v[36] = (m[2] ? v[35] : v[36]); } // 267C
                                         if (activeLane) { v[108] = (vcc ? v[94] : v[93]); } // 2684
                                         m[10] = activeLane && (0u == v[109]); // 2688
                                         if (activeLane) { v[37] = asuint((float)v[37]); } // 2690
                                         if (activeLane) { v[51] = asuint((float)v[51]); } // 2694
                                         if (activeLane) { v[36] = asuint((float)v[36]); } // 2698
                                         if (activeLane) { v[106] = (m[6] ? v[97] : v[106]); } // 269C
                                         if (activeLane) { v[107] = (m[6] ? v[100] : v[107]); } // 26A4
                                         if (activeLane) { v[108] = (m[6] ? v[102] : v[108]); } // 26AC
                                         if (activeLane) { v[52] = (m[10] ? v[105] : v[52]); } // 26B4
                                         if (activeLane) { v[109] = asuint(mad(asfloat(0xbb808081u), asfloat(v[36]), asfloat(v[70]))); } // 26BC
                                         if (activeLane) { v[36] = (v[90] >> (30u & 31u)); } // 26C8
                                         if (activeLane) { v[53] = (vcc ? v[105] : v[53]); } // 26CC
                                         if (activeLane) { v[107] = (m[2] ? v[103] : v[107]); } // 26D0
                                         if (activeLane) { v[92] = (m[6] ? v[105] : v[92]); } // 26D8
                                         if (activeLane) { v[37] = asuint(mad(asfloat(0xbb808081u), asfloat(v[37]), asfloat(v[66]))); } // 26E0
                                         m[12] = activeLane && (1u == v[36]); // 26EC
                                         if (activeLane) { v[106] = (m[2] ? v[101] : v[106]); } // 26F4
                                         if (activeLane) { v[105] = (m[2] ? v[105] : v[50]); } // 26FC
                                         if (activeLane) { v[51] = asuint(mad(asfloat(0xbb808081u), asfloat(v[51]), asfloat(v[74]))); } // 2704
                                         if (activeLane) { v[108] = (m[2] ? v[104] : v[108]); } // 2710
                                         if (activeLane) { v[50] = (m[12] ? v[53] : v[52]); } // 2718
                                         m[0] = activeLane && (2u == v[36]); // 2720
                                         if (activeLane) { v[106] = asuint((asfloat(v[37]) + asfloat(v[106]))); } // 2728
                                         if (activeLane) { v[107] = asuint((asfloat(v[109]) + asfloat(v[107]))); } // 272C
                                         if (activeLane) { v[108] = asuint((asfloat(v[51]) + asfloat(v[108]))); } // 2730
                                         m[8] = activeLane && (3u == v[36]); // 2734
                                         if (activeLane) { v[51] = (m[0] ? v[92] : v[50]); } // 273C
                                         if (activeLane) { v[37] = (vcc ? v[106] : v[96]); } // 2744
                                         if (activeLane) { v[96] = (m[6] ? v[106] : v[97]); } // 2748
                                         if (activeLane) { v[97] = (m[2] ? v[106] : v[101]); } // 2750
                                         if (activeLane) { v[95] = (m[10] ? v[106] : v[95]); } // 2758
                                         if (activeLane) { v[50] = (vcc ? v[107] : v[99]); } // 2760
                                         if (activeLane) { v[99] = (m[8] ? v[105] : v[51]); } // 2764
                                         if (activeLane) { v[51] = (vcc ? v[108] : v[94]); } // 276C
                                         if (activeLane) { v[94] = (m[12] ? v[87] : v[84]); } // 2770
                                         if (activeLane) { v[106] = (m[12] ? v[89] : v[86]); } // 2778
                                         if (activeLane) { v[101] = (m[2] ? v[107] : v[103]); } // 2780
                                         if (activeLane) { v[103] = (m[12] ? v[88] : v[85]); } // 2788
                                         if (activeLane) { v[99] = asuint((1.0f + asfloat(v[99]))); } // 2790
                                         if (activeLane) { v[19] = (m[0] ? v[19] : v[94]); } // 2794
                                         if (activeLane) { v[18] = (m[0] ? v[18] : v[106]); } // 279C
                                         vcc = activeLane && (0u == v[36]); // 27A4
                                         if (activeLane) { v[93] = (m[10] ? v[108] : v[93]); } // 27A8
                                         if (activeLane) { v[20] = (m[0] ? v[20] : v[103]); } // 27B0
                                         if (activeLane) { v[19] = (m[8] ? v[34] : v[19]); } // 27B8
                                         if (activeLane) { v[18] = (m[8] ? v[21] : v[18]); } // 27C0
                                         if (activeLane) { v[21] = (m[12] ? v[37] : v[95]); } // 27C8
                                         if (activeLane) { v[98] = (m[10] ? v[107] : v[98]); } // 27D0
                                         if (activeLane) { v[94] = (vcc ? v[99] : v[52]); } // 27D8
                                         if (activeLane) { v[19] = asuint((float)v[19]); } // 27DC
                                         if (activeLane) { v[102] = (m[6] ? v[108] : v[102]); } // 27E0
                                         if (activeLane) { v[52] = (m[12] ? v[51] : v[93]); } // 27E8
                                         if (activeLane) { v[21] = (m[0] ? v[96] : v[21]); } // 27F0
                                         if (activeLane) { v[20] = (m[8] ? v[35] : v[20]); } // 27F8
                                         if (activeLane) { v[103] = (m[2] ? v[108] : v[104]); } // 2800
                                         if (activeLane) { v[100] = (m[6] ? v[107] : v[100]); } // 2808
                                         if (activeLane) { v[34] = (m[12] ? v[50] : v[98]); } // 2810
                                         if (activeLane) { v[52] = (m[0] ? v[102] : v[52]); } // 2818
                                         if (activeLane) { v[18] = asuint((float)v[18]); } // 2820
                                         if (activeLane) { v[19] = asuint(mad(asfloat(0xbb808081u), asfloat(v[19]), asfloat(v[67]))); } // 2824
                                         if (activeLane) { v[21] = (m[8] ? v[97] : v[21]); } // 2830
                                         if (activeLane) { v[20] = asuint((float)v[20]); } // 2838
                                         if (activeLane) { v[34] = (m[0] ? v[100] : v[34]); } // 283C
                                         if (activeLane) { v[35] = (m[12] ? v[99] : v[53]); } // 2844
                                         if (activeLane) { v[53] = asuint(mad(asfloat(0xbb808081u), asfloat(v[18]), asfloat(v[75]))); } // 284C
                                         if (activeLane) { v[18] = asuint((asfloat(v[19]) + asfloat(v[21]))); } // 2858
                                         if (activeLane) { v[52] = (m[8] ? v[103] : v[52]); } // 285C
                                         if (activeLane) { v[20] = asuint(mad(asfloat(0xbb808081u), asfloat(v[20]), asfloat(v[71]))); } // 2864
                                         if (activeLane) { v[34] = (m[8] ? v[101] : v[34]); } // 2870
                                         if (activeLane) { v[104] = (m[0] ? v[99] : v[92]); } // 2878
                                         if (activeLane) { v[105] = (m[8] ? v[99] : v[105]); } // 2880
                                         if (activeLane) { v[99] = asuint((asfloat(v[53]) + asfloat(v[52]))); } // 2888
                                         if (activeLane) { v[52] = (vcc ? v[18] : v[95]); } // 288C
                                         if (activeLane) { v[95] = asuint(LegacyMul(asfloat(0x45800000u), asfloat(v[94]))); } // 2890
                                         if (activeLane) { v[19] = asuint(LegacyMul(asfloat(0x45800000u), asfloat(v[35]))); } // 2898
                                         if (activeLane) { v[21] = asuint((asfloat(v[20]) + asfloat(v[34]))); } // 28A0
                                         if (activeLane) { v[34] = (m[0] ? v[18] : v[96]); } // 28A4
                                         if (activeLane) { v[20] = (m[8] ? v[18] : v[97]); } // 28AC
                                         if (activeLane) { v[97] = asuint(mad(asfloat(0x44e72000u), asfloat(v[104]), asfloat(v[95]))); } // 28B4
                                         if (activeLane) { v[96] = asuint(mad(asfloat(0x44e72000u), asfloat(v[105]), asfloat(v[19]))); } // 28C0
                                         if (activeLane) { v[19] = 0u; } // 28CC
                                         if (activeLane) { v[53] = (vcc ? v[21] : v[98]); } // 28D0
                                         if (activeLane) { v[92] = (m[0] ? v[21] : v[100]); } // 28D4
                                         if (activeLane) { v[94] = (vcc ? v[99] : v[93]); } // 28DC
                                         if (activeLane) { v[95] = (m[0] ? v[99] : v[102]); } // 28E0
                                         if (activeLane) { v[100] = asuint(mad(asfloat(0x43dc8000u), asfloat(v[104]), asfloat(v[96]))); } // 28E8
                                         if (activeLane) { v[96] = asuint(mad(asfloat(0x43dc8000u), asfloat(v[105]), asfloat(v[97]))); } // 28F4
                                         if (activeLane) { v[35] = (m[8] ? v[21] : v[101]); } // 2900
                                         if (activeLane) { v[93] = (m[8] ? v[99] : v[103]); } // 2908
                                         if (activeLane) { v[97] = v[19]; } // 2910
                                         if (activeLane) { v[98] = v[19]; } // 2914
                                         m[0] = activeLane; // 2918
                                         activeLane = activeLane && (0.0f < asfloat(v[100])); // 291C
                                         // inactive lanes remain guarded until EXEC restoration // 2920
                                         vcc = activeLane && (1u == v[36]); // 2924
                                         if (activeLane) { v[36] = asuint(rcp(asfloat(v[100]))); } // 2928
                                         if (activeLane) { v[19] = (vcc ? v[21] : v[50]); } // 292C
                                         if (activeLane) { v[18] = (vcc ? v[18] : v[37]); } // 2930
                                         if (activeLane) { v[21] = (vcc ? v[99] : v[51]); } // 2934
                                         if (activeLane) { v[19] = asuint(LegacyMul(asfloat(0x42800000u), asfloat(v[19]))); } // 2938
                                         if (activeLane) { v[18] = asuint(LegacyMul(asfloat(0x42800000u), asfloat(v[18]))); } // 2940
                                         if (activeLane) { v[21] = asuint(LegacyMul(asfloat(0x42800000u), asfloat(v[21]))); } // 2948
                                         if (activeLane) { v[19] = asuint(mad(asfloat(0x422c0000u), asfloat(v[35]), asfloat(v[19]))); } // 2950
                                         if (activeLane) { v[18] = asuint(mad(asfloat(0x422c0000u), asfloat(v[20]), asfloat(v[18]))); } // 2958
                                         if (activeLane) { v[21] = asuint(mad(asfloat(0x422c0000u), asfloat(v[93]), asfloat(v[21]))); } // 2960
                                         if (activeLane) { v[19] = asuint(mad(asfloat(0x41a80000u), asfloat(v[92]), asfloat(v[19]))); } // 2968
                                         if (activeLane) { v[18] = asuint(mad(asfloat(0x41a80000u), asfloat(v[34]), asfloat(v[18]))); } // 2970
                                         if (activeLane) { v[21] = asuint(mad(asfloat(0x41a80000u), asfloat(v[95]), asfloat(v[21]))); } // 2978
                                         if (activeLane) { v[19] = asuint(LegacyMul(asfloat(0x42800000u), asfloat(v[19]))); } // 2980
                                         if (activeLane) { v[18] = asuint(LegacyMul(asfloat(0x42800000u), asfloat(v[18]))); } // 2988
                                         if (activeLane) { v[21] = asuint(LegacyMul(asfloat(0x42800000u), asfloat(v[21]))); } // 2990
                                         if (activeLane) { v[97] = asuint(LegacyMul(asfloat(v[19]), asfloat(v[36]))); } // 2998
                                         if (activeLane) { v[98] = asuint(LegacyMul(asfloat(v[18]), asfloat(v[36]))); } // 299C
                                         if (activeLane) { v[19] = asuint(LegacyMul(asfloat(v[21]), asfloat(v[36]))); } // 29A0
                                         activeLane = m[0]; // 29A4
                                         if (activeLane) { v[21] = 0u; } // 29A8
                                         m[0] = activeLane; // 29AC
                                         if (activeLane) { v[36] = v[21]; } // 29B0
                                         if (activeLane) { v[18] = v[21]; } // 29B4
                                         activeLane = activeLane && (0.0f < asfloat(v[96])); // 29B8
                                         // inactive lanes remain guarded until EXEC restoration // 29BC
                                         if (activeLane) { v[18] = asuint(LegacyMul(asfloat(0x42800000u), asfloat(v[52]))); } // 29C0
                                         if (activeLane) { v[21] = asuint(LegacyMul(asfloat(0x42800000u), asfloat(v[53]))); } // 29C8
                                         if (activeLane) { v[36] = asuint(LegacyMul(asfloat(0x42800000u), asfloat(v[94]))); } // 29D0
                                         if (activeLane) { v[37] = asuint(rcp(asfloat(v[96]))); } // 29D8
                                         if (activeLane) { v[18] = asuint(mad(asfloat(0x422c0000u), asfloat(v[34]), asfloat(v[18]))); } // 29DC
                                         if (activeLane) { v[21] = asuint(mad(asfloat(0x422c0000u), asfloat(v[92]), asfloat(v[21]))); } // 29E4
                                         if (activeLane) { v[34] = asuint(mad(asfloat(0x422c0000u), asfloat(v[95]), asfloat(v[36]))); } // 29EC
                                         if (activeLane) { v[18] = asuint(mad(asfloat(0x41a80000u), asfloat(v[20]), asfloat(v[18]))); } // 29F8
                                         if (activeLane) { v[20] = asuint(mad(asfloat(0x41a80000u), asfloat(v[35]), asfloat(v[21]))); } // 2A00
                                         if (activeLane) { v[21] = asuint(mad(asfloat(0x41a80000u), asfloat(v[93]), asfloat(v[34]))); } // 2A0C
                                         if (activeLane) { v[18] = asuint(LegacyMul(asfloat(0x42800000u), asfloat(v[18]))); } // 2A18
                                         if (activeLane) { v[20] = asuint(LegacyMul(asfloat(0x42800000u), asfloat(v[20]))); } // 2A20
                                         if (activeLane) { v[21] = asuint(LegacyMul(asfloat(0x42800000u), asfloat(v[21]))); } // 2A28
                                         if (activeLane) { v[18] = asuint(LegacyMul(asfloat(v[18]), asfloat(v[37]))); } // 2A30
                                         if (activeLane) { v[36] = asuint(LegacyMul(asfloat(v[20]), asfloat(v[37]))); } // 2A34
                                         if (activeLane) { v[21] = asuint(LegacyMul(asfloat(v[21]), asfloat(v[37]))); } // 2A38
                                         activeLane = m[0]; // 2A3C
                                         if (activeLane) { v[93] = asuint(saturate((asfloat(v[97]) + asfloat(v[79])))); } // 2A40
                                         if (activeLane) { v[94] = asuint(saturate((asfloat(v[36]) + asfloat(v[82])))); } // 2A48
                                         if (activeLane) { v[96] = asuint(saturate((asfloat(v[19]) + asfloat(v[80])))); } // 2A50
                                         s[0] = asuint(-22); // 2A58
                                         if (activeLane) { v[92] = asuint(saturate((asfloat(v[98]) + asfloat(v[78])))); } // 2A5C
                                         if (activeLane) { v[20] = asuint(saturate(max(asfloat(v[93]), asfloat(v[93])))); } // 2A64
                                         if (activeLane) { v[98] = asuint(saturate((asfloat(v[21]) + asfloat(v[83])))); } // 2A6C
                                         if (activeLane) { v[19] = asuint(saturate(max(asfloat(v[96]), asfloat(v[96])))); } // 2A74
                                         if (activeLane) { v[102] = asuint(saturate((asfloat(v[18]) + asfloat(v[81])))); } // 2A7C
                                         if (activeLane) { v[110] = 0u; } // 2A84
                                         if (activeLane) { v[20] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[20]))); } // 2A88
                                         if (activeLane) { v[50] = v[57]; } // 2A90
                                         if (activeLane) { v[19] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[19]))); } // 2A94
                                         if (activeLane) { v[18] = asuint(saturate(max(asfloat(v[102]), asfloat(v[102])))); } // 2A9C
                                         if (activeLane) { v[57] = v[59]; } // 2AA4
                                         if (activeLane) { v[20] = asuint(round(asfloat(v[20]))); } // 2AA8
                                         if (activeLane) { v[51] = v[56]; } // 2AAC
                                         if (activeLane) { v[19] = asuint(round(asfloat(v[19]))); } // 2AB0
                                         if (activeLane) { v[18] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[18]))); } // 2AB4
                                         if (activeLane) { v[56] = v[58]; } // 2ABC
                                         if (activeLane) { v[20] = asuint((2.0f + asfloat(v[20]))); } // 2AC0
                                         if (activeLane) { v[58] = v[65]; } // 2AC4
                                         if (activeLane) { v[19] = asuint((4.0f + asfloat(v[19]))); } // 2AC8
                                         if (activeLane) { v[18] = asuint(round(asfloat(v[18]))); } // 2ACC
                                         if (activeLane) { v[59] = v[64]; } // 2AD0
                                         if (activeLane) { v[20] = FloatToUint(asfloat(v[20])); } // 2AD4
                                         if (activeLane) { v[36] = v[45]; } // 2AD8
                                         if (activeLane) { v[19] = FloatToUint(asfloat(v[19])); } // 2ADC
                                         if (activeLane) { v[18] = asuint((4.0f + asfloat(v[18]))); } // 2AE0
                                         if (activeLane) { v[37] = v[44]; } // 2AE4
                                         if (activeLane) { v[34] = (v[20] >> (6u & 31u)); } // 2AE8
                                         if (activeLane) { v[52] = v[61]; } // 2AEC
                                         if (activeLane) { v[53] = v[60]; } // 2AF0
                                         if (activeLane) { v[18] = FloatToUint(asfloat(v[18])); } // 2AF4
                                         if (activeLane) { v[111] = v[110]; } // 2AF8
                                         if (activeLane) { v[20] = (v[20] - v[34]); } // 2AFC
                                         if (activeLane) { v[65] = v[75]; } // 2B00
                                         if (activeLane) { v[64] = v[74]; } // 2B04
                                         if (activeLane) { v[44] = v[73]; } // 2B08
                                         if (activeLane) { v[45] = v[72]; } // 2B0C
                                         if (activeLane) { v[34] = (v[20] >> (6u & 31u)); } // 2B10
                                         if (activeLane) { v[60] = v[77]; } // 2B14
                                         if (activeLane) { v[61] = v[76]; } // 2B18
                                         s[1] = 15u; // 2B1C
                                         if (activeLane) { v[95] = ((v[20] & 0xfcu) | v[34]); } // 2B20
                                         if (activeLane) { v[34] = asuint(saturate(max(asfloat(v[94]), asfloat(v[94])))); } // 2B2C
                                         if (activeLane) { v[20] = ((v[95] << (2u & 31u)) + v[95]); } // 2B34
                                         if (activeLane) { v[34] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[34]))); } // 2B3C
                                         if (activeLane) { v[20] = ((v[95] << (4u & 31u)) + v[20]); } // 2B44
                                         if (activeLane) { v[34] = asuint(round(asfloat(v[34]))); } // 2B4C
                                         if (activeLane) { v[34] = asuint((2.0f + asfloat(v[34]))); } // 2B50
                                         if (activeLane) { v[34] = FloatToUint(asfloat(v[34])); } // 2B54
                                         if (activeLane) { v[35] = (v[34] >> (6u & 31u)); } // 2B58
                                         if (activeLane) { v[34] = (v[34] - v[35]); } // 2B5C
                                         if (activeLane) { v[35] = (v[34] >> (6u & 31u)); } // 2B60
                                         if (activeLane) { v[97] = ((v[34] & 0xfcu) | v[35]); } // 2B64
                                         if (activeLane) { v[34] = ((v[97] << (1u & 31u)) + v[97]); } // 2B70
                                         if (activeLane) { v[35] = (v[97] * s[0]); } // 2B78
                                         if (activeLane) { v[34] = ((v[97] << (3u & 31u)) + v[34]); } // 2B80
                                         if (activeLane) { v[34] = ((v[97] << (5u & 31u)) + v[34]); } // 2B88
                                         if (activeLane) { v[34] = (32u + v[34]); } // 2B90
                                         if (activeLane) { v[20] = (v[34] + v[20]); } // 2B94
                                         if (activeLane) { v[99] = (v[20] >> (6u & 31u)); } // 2B98
                                         if (activeLane) { v[20] = ((v[95] << (1u & 31u)) + v[95]); } // 2B9C
                                         if (activeLane) { v[20] = ((v[95] << (3u & 31u)) + v[20]); } // 2BA4
                                         if (activeLane) { v[20] = ((v[95] << (5u & 31u)) + v[20]); } // 2BAC
                                         if (activeLane) { v[20] = (v[34] + v[35] + v[20]); } // 2BB4
                                         if (activeLane) { v[34] = v[41]; } // 2BBC
                                         if (activeLane) { v[41] = v[43]; } // 2BC0
                                         if (activeLane) { v[35] = v[40]; } // 2BC4
                                         if (activeLane) { v[40] = v[42]; } // 2BC8
                                         if (activeLane) { v[100] = (v[20] >> (6u & 31u)); } // 2BCC
                                         if (activeLane) { v[20] = (v[19] >> (5u & 31u)); } // 2BD0
                                         if (activeLane) { v[42] = v[49]; } // 2BD4
                                         if (activeLane) { v[43] = v[48]; } // 2BD8
                                         if (activeLane) { v[49] = v[71]; } // 2BDC
                                         if (activeLane) { v[48] = v[70]; } // 2BE0
                                         if (activeLane) { v[19] = (v[19] - v[20]); } // 2BE4
                                         if (activeLane) { v[20] = (v[19] >> (5u & 31u)); } // 2BE8
                                         if (activeLane) { v[101] = ((v[19] & 0xf8u) | v[20]); } // 2BEC
                                         if (activeLane) { v[20] = asuint(saturate(max(asfloat(v[98]), asfloat(v[98])))); } // 2BF8
                                         if (activeLane) { v[19] = ((v[101] << (2u & 31u)) + v[101]); } // 2C00
                                         if (activeLane) { v[20] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[20]))); } // 2C08
                                         if (activeLane) { v[19] = ((v[101] << (4u & 31u)) + v[19]); } // 2C10
                                         if (activeLane) { v[20] = asuint(round(asfloat(v[20]))); } // 2C18
                                         if (activeLane) { v[20] = asuint((4.0f + asfloat(v[20]))); } // 2C1C
                                         if (activeLane) { v[20] = FloatToUint(asfloat(v[20])); } // 2C20
                                         if (activeLane) { v[21] = (v[20] >> (5u & 31u)); } // 2C24
                                         if (activeLane) { v[20] = (v[20] - v[21]); } // 2C28
                                         if (activeLane) { v[21] = (v[20] >> (5u & 31u)); } // 2C2C
                                         if (activeLane) { v[103] = ((v[20] & 0xf8u) | v[21]); } // 2C30
                                         if (activeLane) { v[21] = ((v[101] << (1u & 31u)) + v[101]); } // 2C3C
                                         if (activeLane) { v[20] = ((v[103] << (1u & 31u)) + v[103]); } // 2C44
                                         if (activeLane) { v[21] = ((v[101] << (3u & 31u)) + v[21]); } // 2C4C
                                         if (activeLane) { v[20] = ((v[103] << (3u & 31u)) + v[20]); } // 2C54
                                         if (activeLane) { v[21] = ((v[101] << (5u & 31u)) + v[21]); } // 2C5C
                                         if (activeLane) { v[20] = ((v[103] << (5u & 31u)) + v[20]); } // 2C64
                                         if (activeLane) { v[20] = (32u + v[20]); } // 2C6C
                                         if (activeLane) { v[19] = (v[20] + v[19]); } // 2C70
                                         if (activeLane) { v[104] = (v[19] >> (6u & 31u)); } // 2C74
                                         if (activeLane) { v[19] = (v[103] * s[0]); } // 2C78
                                         if (activeLane) { v[19] = (v[20] + v[19] + v[21]); } // 2C80
                                         if (activeLane) { v[105] = (v[19] >> (6u & 31u)); } // 2C88
                                         if (activeLane) { v[19] = (v[18] >> (5u & 31u)); } // 2C8C
                                         if (activeLane) { v[18] = (v[18] - v[19]); } // 2C90
                                         if (activeLane) { v[19] = (v[18] >> (5u & 31u)); } // 2C94
                                         if (activeLane) { v[106] = ((v[18] & 0xf8u) | v[19]); } // 2C98
                                         if (activeLane) { v[19] = ((v[106] << (1u & 31u)) + v[106]); } // 2CA4
                                         if (activeLane) { v[19] = ((v[106] << (3u & 31u)) + v[19]); } // 2CAC
                                         if (activeLane) { v[18] = ((v[106] << (5u & 31u)) + v[19]); } // 2CB4
                                         if (activeLane) { v[19] = asuint(saturate(max(asfloat(v[92]), asfloat(v[92])))); } // 2CBC
                                         if (activeLane) { v[18] = (32u + v[18]); } // 2CC4
                                         if (activeLane) { v[19] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[19]))); } // 2CC8
                                         if (activeLane) { v[19] = asuint(round(asfloat(v[19]))); } // 2CD0
                                         if (activeLane) { v[19] = asuint((4.0f + asfloat(v[19]))); } // 2CD4
                                         if (activeLane) { v[19] = FloatToUint(asfloat(v[19])); } // 2CD8
                                         if (activeLane) { v[20] = (v[19] >> (5u & 31u)); } // 2CDC
                                         if (activeLane) { v[19] = (v[19] - v[20]); } // 2CE0
                                         if (activeLane) { v[20] = (v[19] >> (5u & 31u)); } // 2CE4
                                         if (activeLane) { v[107] = ((v[19] & 0xf8u) | v[20]); } // 2CE8
                                         if (activeLane) { v[20] = (v[106] * s[0]); } // 2CF4
                                         if (activeLane) { v[21] = ((v[107] << (2u & 31u)) + v[107]); } // 2CFC
                                         if (activeLane) { v[19] = ((v[107] << (4u & 31u)) + v[21]); } // 2D04
                                         if (activeLane) { v[21] = ((v[107] << (1u & 31u)) + v[107]); } // 2D0C
                                         if (activeLane) { v[19] = (v[18] + v[19]); } // 2D14
                                         if (activeLane) { v[21] = ((v[107] << (3u & 31u)) + v[21]); } // 2D18
                                         if (activeLane) { v[108] = (v[19] >> (6u & 31u)); } // 2D20
                                         if (activeLane) { v[19] = ((v[107] << (5u & 31u)) + v[21]); } // 2D24
                                         if (activeLane) { v[21] = v[28]; } // 2D2C
                                         if (activeLane) { v[28] = v[69]; } // 2D30
                                         if (activeLane) { v[18] = (v[18] + v[20] + v[19]); } // 2D34
                                         if (activeLane) { v[19] = v[24]; } // 2D3C
                                         if (activeLane) { v[24] = v[26]; } // 2D40
                                         if (activeLane) { v[26] = v[33]; } // 2D44
                                         if (activeLane) { v[20] = v[29]; } // 2D48
                                         if (activeLane) { v[109] = (v[18] >> (6u & 31u)); } // 2D4C
                                         if (activeLane) { v[18] = v[25]; } // 2D50
                                         if (activeLane) { v[25] = v[27]; } // 2D54
                                         if (activeLane) { v[27] = v[32]; } // 2D58
                                         if (activeLane) { v[33] = v[67]; } // 2D5C
                                         if (activeLane) { v[32] = v[66]; } // 2D60
                                         if (activeLane) { v[29] = v[68]; } // 2D64
                                         // entry skips loop decrement at 2D70 // 2D68
                                         // s_nop (synchronous host lowering) // 2D6C
                                         // s_nop (synchronous host lowering) // 2D74
                                         [loop] do { // 2D78
                                             if (activeLane) { v[66] = asuint(saturate(max(asfloat(v[67]), asfloat(v[67])))); } // 2D78
                                             if (activeLane) { v[67] = asuint(saturate(max(asfloat(v[71]), asfloat(v[71])))); } // 2D80
                                             if (activeLane) { v[68] = asuint(saturate(max(asfloat(v[75]), asfloat(v[75])))); } // 2D88
                                             m0 = s[1] + asuint(-1); // 2D90
                                             s[0] = s[1] + asuint(-3); // 2D94
                                             if (activeLane) { v[66] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[66]))); } // 2D98
                                             if (activeLane) { v[67] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[67]))); } // 2DA0
                                             if (activeLane) { v[68] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[68]))); } // 2DA8
                                             if (activeLane) { v[66] = asuint(round(asfloat(v[66]))); } // 2DB0
                                             if (activeLane) { v[67] = asuint(round(asfloat(v[67]))); } // 2DB4
                                             if (activeLane) { v[68] = asuint(round(asfloat(v[68]))); } // 2DB8
                                             if (activeLane) { v[66] = asuint(FloatToInt(asfloat(v[66]))); } // 2DBC
                                             if (activeLane) { v[67] = asuint(FloatToInt(asfloat(v[67]))); } // 2DC0
                                             if (activeLane) { v[68] = asuint(FloatToInt(asfloat(v[68]))); } // 2DC4
                                             if (activeLane) { v[69] = (v[66] - v[106]); } // 2DC8
                                             if (activeLane) { v[70] = (v[67] - v[97]); } // 2DCC
                                             if (activeLane) { v[72] = (v[66] - v[107]); } // 2DD0
                                             if (activeLane) { v[75] = (v[66] - v[108]); } // 2DD4
                                             if (activeLane) { v[73] = (v[67] - v[95]); } // 2DD8
                                             if (activeLane) { v[76] = (v[67] - v[99]); } // 2DDC
                                             if (activeLane) { v[74] = (v[68] - v[101]); } // 2DE0
                                             if (activeLane) { v[77] = (v[68] - v[104]); } // 2DE4
                                             if (activeLane) { v[66] = (v[66] - v[109]); } // 2DE8
                                             if (activeLane) { v[67] = (v[67] - v[100]); } // 2DEC
                                             if (activeLane) { v[71] = (v[68] - v[103]); } // 2DF0
                                             if (activeLane) { v[68] = (v[68] - v[105]); } // 2DF4
                                             if (activeLane) { v[69] = (v[69] * v[69]); } // 2DF8
                                             if (activeLane) { v[66] = (v[66] * v[66]); } // 2E00
                                             if (activeLane) { v[67] = (v[67] * v[67]); } // 2E08
                                             if (activeLane) { v[70] = (v[70] * v[70]); } // 2E10
                                             if (activeLane) { v[68] = (v[68] * v[68]); } // 2E18
                                             if (activeLane) { v[72] = (v[72] * v[72]); } // 2E20
                                             if (activeLane) { v[73] = (v[73] * v[73]); } // 2E28
                                             if (activeLane) { v[74] = (v[74] * v[74]); } // 2E30
                                             if (activeLane) { v[75] = (v[75] * v[75]); } // 2E38
                                             if (activeLane) { v[76] = (v[76] * v[76]); } // 2E40
                                             if (activeLane) { v[77] = (v[77] * v[77]); } // 2E48
                                             if (activeLane) { v[69] = (v[70] + v[69]); } // 2E50
                                             if (activeLane) { v[66] = (v[67] + v[66] + v[68]); } // 2E54
                                             if (activeLane) { v[67] = v[18u + m0]; } // 2E5C
                                             if (activeLane) { v[68] = v[34u + m0]; } // 2E60
                                             if (activeLane) { v[70] = (v[71] * v[71]); } // 2E64
                                             if (activeLane) { v[71] = (v[73] + v[72] + v[74]); } // 2E6C
                                             if (activeLane) { v[73] = v[50u + m0]; } // 2E74
                                             if (activeLane) { v[67] = asuint(saturate(max(asfloat(v[67]), asfloat(v[67])))); } // 2E78
                                             if (activeLane) { v[68] = asuint(saturate(max(asfloat(v[68]), asfloat(v[68])))); } // 2E80
                                             if (activeLane) { v[72] = (v[76] + v[75] + v[77]); } // 2E88
                                             if (activeLane) { v[66] = ((v[66] << (2u & 31u)) | 3u); } // 2E90
                                             if (activeLane) { v[71] = ((v[71] << (2u & 31u)) | 1u); } // 2E98
                                             if (activeLane) { v[67] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[67]))); } // 2EA0
                                             if (activeLane) { v[68] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[68]))); } // 2EA8
                                             if (activeLane) { v[69] = ((v[70] + v[69]) << (2u & 31u)); } // 2EB0
                                             if (activeLane) { v[70] = ((v[72] << (2u & 31u)) | 2u); } // 2EB8
                                             if (activeLane) { v[72] = asuint(saturate(max(asfloat(v[73]), asfloat(v[73])))); } // 2EC0
                                             if (activeLane) { v[67] = asuint(round(asfloat(v[67]))); } // 2EC8
                                             if (activeLane) { v[68] = asuint(round(asfloat(v[68]))); } // 2ECC
                                             m0 = s[1] + asuint(-2); // 2ED0
                                             if (activeLane) { v[66] = min(v[70], v[66]); } // 2ED4
                                             if (activeLane) { v[72] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[72]))); } // 2ED8
                                             if (activeLane) { v[67] = asuint(FloatToInt(asfloat(v[67]))); } // 2EE0
                                             if (activeLane) { v[68] = asuint(FloatToInt(asfloat(v[68]))); } // 2EE4
                                             if (activeLane) { v[66] = min(min(v[69], v[71]), v[66]); } // 2EE8
                                             if (activeLane) { v[70] = asuint(round(asfloat(v[72]))); } // 2EF0
                                             if (activeLane) { v[72] = (v[67] - v[106]); } // 2EF4
                                             if (activeLane) { v[73] = (v[68] - v[97]); } // 2EF8
                                             if (activeLane) { v[75] = (v[67] - v[107]); } // 2EFC
                                             if (activeLane) { v[76] = (v[68] - v[95]); } // 2F00
                                             if (activeLane) { v[69] = asuint(FloatToInt(asfloat(v[70]))); } // 2F04
                                             if (activeLane) { v[72] = (v[72] * v[72]); } // 2F08
                                             if (activeLane) { v[73] = (v[73] * v[73]); } // 2F10
                                             if (activeLane) { v[71] = (v[111] << (2u & 31u)); } // 2F18
                                             if (activeLane) { v[111] = (v[67] - v[108]); } // 2F1C
                                             if (activeLane) { v[77] = (v[69] - v[101]); } // 2F20
                                             if (activeLane) { v[74] = (v[69] - v[103]); } // 2F24
                                             if (activeLane) { v[67] = (v[67] - v[109]); } // 2F28
                                             if (activeLane) { v[112] = (v[68] - v[99]); } // 2F2C
                                             if (activeLane) { v[68] = (v[68] - v[100]); } // 2F30
                                             if (activeLane) { v[113] = (v[69] - v[104]); } // 2F34
                                             if (activeLane) { v[69] = (v[69] - v[105]); } // 2F38
                                             if (activeLane) { v[72] = (v[73] + v[72]); } // 2F3C
                                             if (activeLane) { v[73] = (v[75] * v[75]); } // 2F40
                                             if (activeLane) { v[75] = (v[76] * v[76]); } // 2F48
                                             if (activeLane) { v[76] = (v[77] * v[77]); } // 2F50
                                             if (activeLane) { v[67] = (v[67] * v[67]); } // 2F58
                                             if (activeLane) { v[68] = (v[68] * v[68]); } // 2F60
                                             if (activeLane) { v[69] = (v[69] * v[69]); } // 2F68
                                             if (activeLane) { v[77] = (v[111] * v[111]); } // 2F70
                                             if (activeLane) { v[111] = (v[112] * v[112]); } // 2F78
                                             if (activeLane) { v[112] = (v[113] * v[113]); } // 2F80
                                             if (activeLane) { v[74] = (v[74] * v[74]); } // 2F88
                                             if (activeLane) { v[73] = (v[75] + v[73] + v[76]); } // 2F90
                                             if (activeLane) { v[75] = v[18u + m0]; } // 2F98
                                             if (activeLane) { v[76] = v[34u + m0]; } // 2F9C
                                             if (activeLane) { v[67] = (v[68] + v[67] + v[69]); } // 2FA0
                                             if (activeLane) { v[113] = v[50u + m0]; } // 2FA8
                                             if (activeLane) { v[73] = ((v[73] << (2u & 31u)) | 1u); } // 2FAC
                                             if (activeLane) { v[68] = asuint(saturate(max(asfloat(v[75]), asfloat(v[75])))); } // 2FB4
                                             if (activeLane) { v[69] = asuint(saturate(max(asfloat(v[76]), asfloat(v[76])))); } // 2FBC
                                             if (activeLane) { v[77] = (v[111] + v[77] + v[112]); } // 2FC4
                                             if (activeLane) { v[75] = asuint(saturate(max(asfloat(v[113]), asfloat(v[113])))); } // 2FCC
                                             if (activeLane) { v[72] = ((v[74] + v[72]) << (2u & 31u)); } // 2FD4
                                             if (activeLane) { v[68] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[68]))); } // 2FDC
                                             if (activeLane) { v[69] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[69]))); } // 2FE4
                                             if (activeLane) { v[74] = ((v[77] << (2u & 31u)) | 2u); } // 2FEC
                                             if (activeLane) { v[67] = ((v[67] << (2u & 31u)) | 3u); } // 2FF4
                                             if (activeLane) { v[75] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[75]))); } // 2FFC
                                             if (activeLane) { v[68] = asuint(round(asfloat(v[68]))); } // 3004
                                             if (activeLane) { v[69] = asuint(round(asfloat(v[69]))); } // 3008
                                             if (activeLane) { v[70] = (v[66] >> (2u & 31u)); } // 300C
                                             if (activeLane) { v[67] = min(v[74], v[67]); } // 3010
                                             if (activeLane) { v[75] = asuint(round(asfloat(v[75]))); } // 3014
                                             if (activeLane) { v[68] = asuint(FloatToInt(asfloat(v[68]))); } // 3018
                                             if (activeLane) { v[69] = asuint(FloatToInt(asfloat(v[69]))); } // 301C
                                             if (activeLane) { v[66] = ((v[66] & 3u) | v[71]); } // 3020
                                             if (activeLane) { v[67] = min(min(v[72], v[73]), v[67]); } // 3028
                                             if (activeLane) { v[71] = asuint(FloatToInt(asfloat(v[75]))); } // 3030
                                             if (activeLane) { v[72] = (v[68] - v[106]); } // 3034
                                             if (activeLane) { v[73] = (v[69] - v[97]); } // 3038
                                             if (activeLane) { v[75] = (v[68] - v[107]); } // 303C
                                             if (activeLane) { v[76] = (v[69] - v[95]); } // 3040
                                             if (activeLane) { v[74] = (v[71] - v[103]); } // 3044
                                             if (activeLane) { v[72] = (v[72] * v[72]); } // 3048
                                             if (activeLane) { v[73] = (v[73] * v[73]); } // 3050
                                             if (activeLane) { v[77] = (v[71] - v[101]); } // 3058
                                             m0 = s[1] + asuint(-3); // 305C
                                             if (activeLane) { v[111] = (v[68] - v[108]); } // 3060
                                             if (activeLane) { v[114] = v[34u + m0]; } // 3064
                                             if (activeLane) { v[115] = v[50u + m0]; } // 3068
                                             if (activeLane) { v[112] = (v[69] - v[99]); } // 306C
                                             if (activeLane) { v[113] = (v[71] - v[104]); } // 3070
                                             if (activeLane) { v[72] = (v[73] + v[72]); } // 3074
                                             if (activeLane) { v[73] = (v[74] * v[74]); } // 3078
                                             if (activeLane) { v[74] = (v[75] * v[75]); } // 3080
                                             if (activeLane) { v[75] = (v[76] * v[76]); } // 3088
                                             if (activeLane) { v[76] = (v[77] * v[77]); } // 3090
                                             if (activeLane) { v[77] = v[18u + m0]; } // 3098
                                             if (activeLane) { v[114] = asuint(saturate(max(asfloat(v[114]), asfloat(v[114])))); } // 309C
                                             if (activeLane) { v[115] = asuint(saturate(max(asfloat(v[115]), asfloat(v[115])))); } // 30A4
                                             if (activeLane) { v[68] = (v[68] - v[109]); } // 30AC
                                             if (activeLane) { v[69] = (v[69] - v[100]); } // 30B0
                                             if (activeLane) { v[77] = asuint(saturate(max(asfloat(v[77]), asfloat(v[77])))); } // 30B4
                                             if (activeLane) { v[114] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[114]))); } // 30BC
                                             if (activeLane) { v[115] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[115]))); } // 30C4
                                             if (activeLane) { v[71] = (v[71] - v[105]); } // 30CC
                                             if (activeLane) { v[111] = (v[111] * v[111]); } // 30D0
                                             if (activeLane) { v[77] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[77]))); } // 30D8
                                             if (activeLane) { v[112] = (v[112] * v[112]); } // 30E0
                                             if (activeLane) { v[113] = (v[113] * v[113]); } // 30E8
                                             if (activeLane) { v[114] = asuint(round(asfloat(v[114]))); } // 30F0
                                             if (activeLane) { v[115] = asuint(round(asfloat(v[115]))); } // 30F4
                                             if (activeLane) { v[77] = asuint(round(asfloat(v[77]))); } // 30F8
                                             if (activeLane) { v[68] = (v[68] * v[68]); } // 30FC
                                             if (activeLane) { v[69] = (v[69] * v[69]); } // 3104
                                             if (activeLane) { v[71] = (v[71] * v[71]); } // 310C
                                             if (activeLane) { v[74] = (v[75] + v[74] + v[76]); } // 3114
                                             if (activeLane) { v[75] = (v[112] + v[111] + v[113]); } // 311C
                                             if (activeLane) { v[76] = asuint(FloatToInt(asfloat(v[77]))); } // 3124
                                             if (activeLane) { v[77] = asuint(FloatToInt(asfloat(v[114]))); } // 3128
                                             if (activeLane) { v[111] = asuint(FloatToInt(asfloat(v[115]))); } // 312C
                                             if (activeLane) { v[66] = (v[66] << (2u & 31u)); } // 3130
                                             if (activeLane) { v[75] = ((v[75] << (2u & 31u)) | 2u); } // 3134
                                             if (activeLane) { v[68] = (v[69] + v[68] + v[71]); } // 313C
                                             if (activeLane) { v[69] = ((v[73] + v[72]) << (2u & 31u)); } // 3144
                                             if (activeLane) { v[71] = (v[76] - v[106]); } // 314C
                                             if (activeLane) { v[72] = (v[77] - v[97]); } // 3150
                                             if (activeLane) { v[73] = (v[111] - v[103]); } // 3154
                                             if (activeLane) { v[112] = (v[76] - v[107]); } // 3158
                                             if (activeLane) { v[115] = (v[76] - v[108]); } // 315C
                                             if (activeLane) { v[113] = (v[77] - v[95]); } // 3160
                                             if (activeLane) { v[116] = (v[77] - v[99]); } // 3164
                                             if (activeLane) { v[114] = (v[111] - v[101]); } // 3168
                                             if (activeLane) { v[117] = (v[111] - v[104]); } // 316C
                                             if (activeLane) { v[76] = (v[76] - v[109]); } // 3170
                                             if (activeLane) { v[77] = (v[77] - v[100]); } // 3174
                                             if (activeLane) { v[111] = (v[111] - v[105]); } // 3178
                                             if (activeLane) { v[115] = (v[115] * v[115]); } // 317C
                                             if (activeLane) { v[116] = (v[116] * v[116]); } // 3184
                                             if (activeLane) { v[117] = (v[117] * v[117]); } // 318C
                                             if (activeLane) { v[76] = (v[76] * v[76]); } // 3194
                                             if (activeLane) { v[77] = (v[77] * v[77]); } // 319C
                                             if (activeLane) { v[111] = (v[111] * v[111]); } // 31A4
                                             if (activeLane) { v[71] = (v[71] * v[71]); } // 31AC
                                             if (activeLane) { v[72] = (v[72] * v[72]); } // 31B4
                                             if (activeLane) { v[112] = (v[112] * v[112]); } // 31BC
                                             if (activeLane) { v[113] = (v[113] * v[113]); } // 31C4
                                             if (activeLane) { v[114] = (v[114] * v[114]); } // 31CC
                                             if (activeLane) { v[68] = ((v[68] << (2u & 31u)) | 3u); } // 31D4
                                             if (activeLane) { v[115] = (v[116] + v[115] + v[117]); } // 31DC
                                             if (activeLane) { v[76] = (v[77] + v[76] + v[111]); } // 31E4
                                             if (activeLane) { v[73] = (v[73] * v[73]); } // 31EC
                                             if (activeLane) { v[71] = (v[72] + v[71]); } // 31F4
                                             if (activeLane) { v[66] = ((v[67] & 3u) | v[66]); } // 31F8
                                             if (activeLane) { v[74] = ((v[74] << (2u & 31u)) | 1u); } // 3200
                                             if (activeLane) { v[72] = (v[113] + v[112] + v[114]); } // 3208
                                             if (activeLane) { v[68] = min(v[75], v[68]); } // 3210
                                             if (activeLane) { v[77] = ((v[115] << (2u & 31u)) | 2u); } // 3214
                                             if (activeLane) { v[76] = ((v[76] << (2u & 31u)) | 3u); } // 321C
                                             if (activeLane) { v[71] = ((v[73] + v[71]) << (2u & 31u)); } // 3224
                                             if (activeLane) { v[72] = ((v[72] << (2u & 31u)) | 1u); } // 322C
                                             if (activeLane) { v[68] = min(min(v[69], v[74]), v[68]); } // 3234
                                             if (activeLane) { v[66] = (v[66] << (2u & 31u)); } // 323C
                                             if (activeLane) { v[73] = min(v[77], v[76]); } // 3240
                                             if (activeLane) { v[67] = (v[67] >> (2u & 31u)); } // 3244
                                             m0 = s[1] + asuint(-4); // 3248
                                             scc = s[0] == 0u; // 324C
                                             if (activeLane) { v[66] = ((v[68] & 3u) | v[66]); } // 3250
                                             if (activeLane) { v[69] = min(min(v[71], v[72]), v[73]); } // 3258
                                             if (activeLane) { v[67] = (v[70] + v[110] + v[67]); } // 3260
                                             if (activeLane) { v[68] = (v[68] >> (2u & 31u)); } // 3268
                                             if (activeLane) { v[71] = v[34u + m0]; } // 326C
                                             if (activeLane) { v[66] = (v[66] << (2u & 31u)); } // 3270
                                             if (activeLane) { v[70] = (v[69] >> (2u & 31u)); } // 3274
                                             if (activeLane) { v[75] = v[50u + m0]; } // 3278
                                             if (activeLane) { v[111] = ((v[69] & 3u) | v[66]); } // 327C
                                             if (activeLane) { v[110] = (v[68] + v[67] + v[70]); } // 3284
                                             if (activeLane) { v[67] = v[18u + m0]; } // 328C
                                             if (scc) { break; } // 3290
                                             s[1] -= 4u; // 3290
                                         } while (true); // 3290
                                         m[0] = activeLane && (v[110] < v[91]); // 3294
                                         vcc = activeLane && !m[16]; // 329C
                                         if (activeLane) { v[19] = (m[0] ? v[107] : v[87]); } // 32A0
                                         if (activeLane) { v[20] = (m[0] ? v[95] : v[88]); } // 32A8
                                         if (activeLane) { v[22] = (m[0] ? v[106] : v[84]); } // 32B0
                                         if (activeLane) { v[23] = (m[0] ? v[97] : v[85]); } // 32B8
                                         if (activeLane) { v[21] = (m[0] ? v[101] : v[89]); } // 32C0
                                         if (activeLane) { v[19] = (v[19] << (8u & 31u)); } // 32C8
                                         if (activeLane) { v[20] = (v[20] << (3u & 31u)); } // 32CC
                                         if (activeLane) { v[22] = (v[22] << (8u & 31u)); } // 32D0
                                         if (activeLane) { v[23] = (v[23] << (3u & 31u)); } // 32D4
                                         if (activeLane) { v[18] = (m[0] ? v[103] : v[86]); } // 32D8
                                         if (activeLane) { v[21] = (v[21] >> (3u & 31u)); } // 32E0
                                         if (activeLane) { v[19] = (0xfffff800u & v[19]); } // 32E4
                                         if (activeLane) { v[20] = (0x1fffffe0u & v[20]); } // 32EC
                                         if (activeLane) { v[22] = (0xfffff800u & v[22]); } // 32F4
                                         if (activeLane) { v[24] = (v[18] >> (3u & 31u)); } // 32FC
                                         if (activeLane) { v[23] = (0x1fffffe0u & v[23]); } // 3300
                                         if (activeLane) { v[18] = (m[0] ? v[111] : v[90]); } // 3308
                                         if (activeLane) { v[21] = (v[20] | v[19] | v[21]); } // 3310
                                         if (activeLane) { v[22] = (v[23] | v[22] | v[24]); } // 3318
                                         if (!vcc) { // 3320
                                             if (activeLane) { v[23] = (m[0] ? v[92] : v[78]); } // 3324
                                             if (activeLane) { v[24] = (m[0] ? v[93] : v[79]); } // 332C
                                             if (activeLane) { v[21] = (m[0] ? v[96] : v[80]); } // 3334
                                             if (activeLane) { v[22] = (m[0] ? v[102] : v[81]); } // 333C
                                             if (activeLane) { v[20] = (m[0] ? v[94] : v[82]); } // 3344
                                             if (activeLane) { v[19] = (m[0] ? v[98] : v[83]); } // 334C
                                             m[0] = activeLane; // 3354
                                             activeLane = activeLane && (asfloat(0x3b4d2e1cu) < asfloat(v[23])); // 3358
                                             if (activeLane) { v[23] = asuint(log2(asfloat(v[23]))); } // 3360
                                             s[2] = 0x3f870a3du; // 3364
                                             if (activeLane) { v[23] = asuint(LegacyMul(asfloat(0x3ed55555u), asfloat(v[23]))); } // 336C
                                             if (activeLane) { v[23] = asuint(exp2(asfloat(v[23]))); } // 3374
                                             if (activeLane) { v[23] = asuint(mad(asfloat(v[23]), asfloat(s[2]), asfloat(0xbd6147aeu))); } // 3378
                                             activeLane = m[0] && !activeLane; // 3384
                                             if (activeLane) { v[23] = asuint(LegacyMul(asfloat(0x414eb852u), asfloat(v[23]))); } // 3388
                                             activeLane = m[0]; // 3390
                                             m[0] = activeLane; // 3394
                                             activeLane = activeLane && (asfloat(0x3b4d2e1cu) < asfloat(v[24])); // 3398
                                             if (activeLane) { v[24] = asuint(log2(asfloat(v[24]))); } // 33A0
                                             s[2] = 0x3f870a3du; // 33A4
                                             if (activeLane) { v[24] = asuint(LegacyMul(asfloat(0x3ed55555u), asfloat(v[24]))); } // 33AC
                                             if (activeLane) { v[24] = asuint(exp2(asfloat(v[24]))); } // 33B4
                                             if (activeLane) { v[24] = asuint(mad(asfloat(v[24]), asfloat(s[2]), asfloat(0xbd6147aeu))); } // 33B8
                                             activeLane = m[0] && !activeLane; // 33C4
                                             if (activeLane) { v[24] = asuint(LegacyMul(asfloat(0x414eb852u), asfloat(v[24]))); } // 33C8
                                             activeLane = m[0]; // 33D0
                                             m[0] = activeLane; // 33D4
                                             activeLane = activeLane && (asfloat(0x3b4d2e1cu) < asfloat(v[21])); // 33D8
                                             if (activeLane) { v[21] = asuint(log2(asfloat(v[21]))); } // 33E0
                                             s[2] = 0x3f870a3du; // 33E4
                                             if (activeLane) { v[21] = asuint(LegacyMul(asfloat(0x3ed55555u), asfloat(v[21]))); } // 33EC
                                             if (activeLane) { v[21] = asuint(exp2(asfloat(v[21]))); } // 33F4
                                             if (activeLane) { v[21] = asuint(mad(asfloat(v[21]), asfloat(s[2]), asfloat(0xbd6147aeu))); } // 33F8
                                             activeLane = m[0] && !activeLane; // 3404
                                             if (activeLane) { v[21] = asuint(LegacyMul(asfloat(0x414eb852u), asfloat(v[21]))); } // 3408
                                             activeLane = m[0]; // 3410
                                             if (activeLane) { v[23] = asuint(saturate(max(asfloat(v[23]), asfloat(v[23])))); } // 3414
                                             if (activeLane) { v[24] = asuint(saturate(max(asfloat(v[24]), asfloat(v[24])))); } // 341C
                                             if (activeLane) { v[21] = asuint(saturate(max(asfloat(v[21]), asfloat(v[21])))); } // 3424
                                             m[0] = activeLane; // 342C
                                             if (activeLane) { v[23] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[23]))); } // 3430
                                             if (activeLane) { v[24] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[24]))); } // 3438
                                             if (activeLane) { v[21] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[21]))); } // 3440
                                             if (activeLane) { v[23] = asuint(round(asfloat(v[23]))); } // 3448
                                             if (activeLane) { v[24] = asuint(round(asfloat(v[24]))); } // 344C
                                             if (activeLane) { v[21] = asuint(round(asfloat(v[21]))); } // 3450
                                             if (activeLane) { v[23] = asuint((4.0f + asfloat(v[23]))); } // 3454
                                             if (activeLane) { v[24] = asuint((2.0f + asfloat(v[24]))); } // 3458
                                             if (activeLane) { v[21] = asuint((4.0f + asfloat(v[21]))); } // 345C
                                             if (activeLane) { v[23] = FloatToUint(asfloat(v[23])); } // 3460
                                             if (activeLane) { v[24] = FloatToUint(asfloat(v[24])); } // 3464
                                             if (activeLane) { v[21] = FloatToUint(asfloat(v[21])); } // 3468
                                             if (activeLane) { v[25] = (v[23] >> (5u & 31u)); } // 346C
                                             if (activeLane) { v[26] = (v[24] >> (6u & 31u)); } // 3470
                                             if (activeLane) { v[23] = (v[23] - v[25]); } // 3474
                                             if (activeLane) { v[24] = (v[24] - v[26]); } // 3478
                                             if (activeLane) { v[25] = (v[21] >> (5u & 31u)); } // 347C
                                             if (activeLane) { v[26] = (v[23] >> (5u & 31u)); } // 3480
                                             if (activeLane) { v[27] = (v[24] >> (6u & 31u)); } // 3484
                                             if (activeLane) { v[21] = (v[21] - v[25]); } // 3488
                                             if (activeLane) { v[23] = ((v[23] & 0xf8u) | v[26]); } // 348C
                                             if (activeLane) { v[24] = ((v[24] & 0xfcu) | v[27]); } // 3498
                                             if (activeLane) { v[25] = (v[21] >> (5u & 31u)); } // 34A4
                                             if (activeLane) { v[23] = (v[23] << (8u & 31u)); } // 34A8
                                             if (activeLane) { v[24] = (v[24] << (3u & 31u)); } // 34AC
                                             if (activeLane) { v[21] = ((v[21] & 0xf8u) | v[25]); } // 34B0
                                             if (activeLane) { v[23] = (0xfffff800u & v[23]); } // 34BC
                                             if (activeLane) { v[24] = (0x1fffffe0u & v[24]); } // 34C4
                                             if (activeLane) { v[21] = (v[21] >> (3u & 31u)); } // 34CC
                                             if (activeLane) { v[21] = (v[24] | v[23] | v[21]); } // 34D0
                                             activeLane = activeLane && (asfloat(0x3b4d2e1cu) < asfloat(v[22])); // 34D8
                                             if (activeLane) { v[22] = asuint(log2(asfloat(v[22]))); } // 34E0
                                             s[2] = 0x3f870a3du; // 34E4
                                             if (activeLane) { v[22] = asuint(LegacyMul(asfloat(0x3ed55555u), asfloat(v[22]))); } // 34EC
                                             if (activeLane) { v[22] = asuint(exp2(asfloat(v[22]))); } // 34F4
                                             if (activeLane) { v[22] = asuint(mad(asfloat(v[22]), asfloat(s[2]), asfloat(0xbd6147aeu))); } // 34F8
                                             activeLane = m[0] && !activeLane; // 3504
                                             if (activeLane) { v[22] = asuint(LegacyMul(asfloat(0x414eb852u), asfloat(v[22]))); } // 3508
                                             activeLane = m[0]; // 3510
                                             m[0] = activeLane; // 3514
                                             activeLane = activeLane && (asfloat(0x3b4d2e1cu) < asfloat(v[20])); // 3518
                                             if (activeLane) { v[20] = asuint(log2(asfloat(v[20]))); } // 3520
                                             s[2] = 0x3f870a3du; // 3524
                                             if (activeLane) { v[20] = asuint(LegacyMul(asfloat(0x3ed55555u), asfloat(v[20]))); } // 352C
                                             if (activeLane) { v[20] = asuint(exp2(asfloat(v[20]))); } // 3534
                                             if (activeLane) { v[20] = asuint(mad(asfloat(v[20]), asfloat(s[2]), asfloat(0xbd6147aeu))); } // 3538
                                             activeLane = m[0] && !activeLane; // 3544
                                             if (activeLane) { v[20] = asuint(LegacyMul(asfloat(0x414eb852u), asfloat(v[20]))); } // 3548
                                             activeLane = m[0]; // 3550
                                             m[0] = activeLane; // 3554
                                             activeLane = activeLane && (asfloat(0x3b4d2e1cu) < asfloat(v[19])); // 3558
                                             if (activeLane) { v[19] = asuint(log2(asfloat(v[19]))); } // 3560
                                             s[2] = 0x3f870a3du; // 3564
                                             if (activeLane) { v[19] = asuint(LegacyMul(asfloat(0x3ed55555u), asfloat(v[19]))); } // 356C
                                             if (activeLane) { v[19] = asuint(exp2(asfloat(v[19]))); } // 3574
                                             if (activeLane) { v[19] = asuint(mad(asfloat(v[19]), asfloat(s[2]), asfloat(0xbd6147aeu))); } // 3578
                                             activeLane = m[0] && !activeLane; // 3584
                                             if (activeLane) { v[19] = asuint(LegacyMul(asfloat(0x414eb852u), asfloat(v[19]))); } // 3588
                                             activeLane = m[0]; // 3590
                                             if (activeLane) { v[22] = asuint(saturate(max(asfloat(v[22]), asfloat(v[22])))); } // 3594
                                             if (activeLane) { v[20] = asuint(saturate(max(asfloat(v[20]), asfloat(v[20])))); } // 359C
                                             if (activeLane) { v[19] = asuint(saturate(max(asfloat(v[19]), asfloat(v[19])))); } // 35A4
                                             if (activeLane) { v[22] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[22]))); } // 35AC
                                             if (activeLane) { v[20] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[20]))); } // 35B4
                                             if (activeLane) { v[19] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[19]))); } // 35BC
                                             if (activeLane) { v[22] = asuint(round(asfloat(v[22]))); } // 35C4
                                             if (activeLane) { v[20] = asuint(round(asfloat(v[20]))); } // 35C8
                                             if (activeLane) { v[19] = asuint(round(asfloat(v[19]))); } // 35CC
                                             if (activeLane) { v[22] = asuint((4.0f + asfloat(v[22]))); } // 35D0
                                             if (activeLane) { v[20] = asuint((2.0f + asfloat(v[20]))); } // 35D4
                                             if (activeLane) { v[19] = asuint((4.0f + asfloat(v[19]))); } // 35D8
                                             if (activeLane) { v[22] = FloatToUint(asfloat(v[22])); } // 35DC
                                             if (activeLane) { v[20] = FloatToUint(asfloat(v[20])); } // 35E0
                                             if (activeLane) { v[19] = FloatToUint(asfloat(v[19])); } // 35E4
                                             if (activeLane) { v[23] = (v[22] >> (5u & 31u)); } // 35E8
                                             if (activeLane) { v[24] = (v[20] >> (6u & 31u)); } // 35EC
                                             if (activeLane) { v[22] = (v[22] - v[23]); } // 35F0
                                             if (activeLane) { v[20] = (v[20] - v[24]); } // 35F4
                                             if (activeLane) { v[23] = (v[19] >> (5u & 31u)); } // 35F8
                                             if (activeLane) { v[24] = (v[22] >> (5u & 31u)); } // 35FC
                                             if (activeLane) { v[25] = (v[20] >> (6u & 31u)); } // 3600
                                             if (activeLane) { v[19] = (v[19] - v[23]); } // 3604
                                             if (activeLane) { v[22] = ((v[22] & 0xf8u) | v[24]); } // 3608
                                             if (activeLane) { v[20] = ((v[20] & 0xfcu) | v[25]); } // 3614
                                             if (activeLane) { v[23] = (v[19] >> (5u & 31u)); } // 3620
                                             if (activeLane) { v[22] = (v[22] << (8u & 31u)); } // 3624
                                             if (activeLane) { v[20] = (v[20] << (3u & 31u)); } // 3628
                                             if (activeLane) { v[19] = ((v[19] & 0xf8u) | v[23]); } // 362C
                                             if (activeLane) { v[22] = (0xfffff800u & v[22]); } // 3638
                                             if (activeLane) { v[20] = (0x1fffffe0u & v[20]); } // 3640
                                             if (activeLane) { v[19] = (v[19] >> (3u & 31u)); } // 3648
                                             if (activeLane) { v[22] = (v[20] | v[22] | v[19]); } // 364C
                                         } // 3654
                                         // s_waitcnt (synchronous host lowering) // 3654
                                         if (activeLane) { v[19] = asuint(min(asfloat(v[13]), asfloat(v[12]))); } // 3658
                                         if (activeLane) { v[23] = asuint(max(asfloat(v[13]), asfloat(v[12]))); } // 365C
                                         if (activeLane) { v[26] = (0x55555555u ^ v[18]); } // 3660
                                         vcc = activeLane && (v[21] > v[22]); // 3668
                                         m[0] = activeLane; // 366C
                                         // s_waitcnt (synchronous host lowering) // 3670
                                         if (activeLane) { v[19] = asuint(min(min(asfloat(v[19]), asfloat(v[17])), asfloat(v[16]))); } // 3674
                                         if (activeLane) { v[20] = asuint(max(max(asfloat(v[23]), asfloat(v[17])), asfloat(v[16]))); } // 367C
                                         if (activeLane) { v[18] = (vcc ? v[26] : v[18]); } // 3684
                                         if (activeLane) { v[19] = asuint(min(min(asfloat(v[19]), asfloat(v[10])), asfloat(v[11]))); } // 3688
                                         if (activeLane) { v[20] = asuint(max(max(asfloat(v[20]), asfloat(v[10])), asfloat(v[11]))); } // 3690
                                         if (activeLane) { v[19] = asuint(min(min(asfloat(v[19]), asfloat(v[14])), asfloat(v[15]))); } // 3698
                                         if (activeLane) { v[23] = asuint(max(max(asfloat(v[20]), asfloat(v[14])), asfloat(v[15]))); } // 36A0
                                         // s_waitcnt (synchronous host lowering) // 36A8
                                         if (activeLane) { v[19] = asuint(min(min(asfloat(v[19]), asfloat(v[9])), asfloat(v[8]))); } // 36AC
                                         if (activeLane) { v[23] = asuint(max(max(asfloat(v[23]), asfloat(v[9])), asfloat(v[8]))); } // 36B4
                                         if (activeLane) { v[19] = asuint(min(min(asfloat(v[19]), asfloat(v[5])), asfloat(v[4]))); } // 36BC
                                         if (activeLane) { v[20] = asuint(max(max(asfloat(v[23]), asfloat(v[5])), asfloat(v[4]))); } // 36C4
                                         if (activeLane) { v[19] = asuint(min(min(asfloat(v[19]), asfloat(v[6])), asfloat(v[7]))); } // 36CC
                                         if (activeLane) { v[20] = asuint(max(max(asfloat(v[20]), asfloat(v[6])), asfloat(v[7]))); } // 36D4
                                         if (activeLane) { v[25] = asuint(min(min(asfloat(v[19]), asfloat(v[2])), asfloat(v[3]))); } // 36DC
                                         if (activeLane) { v[23] = asuint(max(max(asfloat(v[20]), asfloat(v[2])), asfloat(v[3]))); } // 36E4
                                         if (activeLane) { v[19] = max(v[21], v[22]); } // 36EC
                                         if (activeLane) { v[20] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[25]))); } // 36F0
                                         if (activeLane) { v[24] = asuint(LegacyMul(asfloat(0x437f0000u), asfloat(v[23]))); } // 36F8
                                         if (activeLane) { v[27] = asuint(round(asfloat(v[20]))); } // 3700
                                         if (activeLane) { v[20] = min(v[21], v[22]); } // 3704
                                         if (activeLane) { v[24] = asuint(round(asfloat(v[24]))); } // 3708
                                         if (activeLane) { v[22] = 0u; } // 370C
                                         if (activeLane) { v[26] = FloatToUint(asfloat(v[27])); } // 3710
                                         vcc = activeLane && (v[20] != v[19]); // 3714
                                         if (activeLane) { v[27] = FloatToUint(asfloat(v[24])); } // 3718
                                         if (activeLane) { v[24] = (vcc ? v[18] : 0u); } // 371C
                                         if (activeLane) { v[21] = ((v[26] << (8u & 31u)) | v[27]); } // 3720
                                         activeLane = activeLane && (v[26] < v[27]); // 3728
                                         // inactive lanes remain guarded until EXEC restoration // 372C
                                         if (activeLane) { v[18] = asuint((asfloat(v[25]) - asfloat(v[23]))); } // 3730
                                         if (activeLane) { v[13] = asuint((asfloat(v[13]) - asfloat(v[23]))); } // 3734
                                         if (activeLane) { v[12] = asuint((asfloat(v[12]) - asfloat(v[23]))); } // 3738
                                         if (activeLane) { v[11] = asuint((asfloat(v[11]) - asfloat(v[23]))); } // 373C
                                         if (activeLane) { v[17] = asuint((asfloat(v[17]) - asfloat(v[23]))); } // 3740
                                         if (activeLane) { v[18] = asuint(rcp(asfloat(v[18]))); } // 3744
                                         if (activeLane) { v[14] = asuint((asfloat(v[14]) - asfloat(v[23]))); } // 3748
                                         if (activeLane) { v[15] = asuint((asfloat(v[15]) - asfloat(v[23]))); } // 374C
                                         if (activeLane) { v[16] = asuint((asfloat(v[16]) - asfloat(v[23]))); } // 3750
                                         if (activeLane) { v[9] = asuint((asfloat(v[9]) - asfloat(v[23]))); } // 3754
                                         if (activeLane) { v[8] = asuint((asfloat(v[8]) - asfloat(v[23]))); } // 3758
                                         if (activeLane) { v[5] = asuint((asfloat(v[5]) - asfloat(v[23]))); } // 375C
                                         if (activeLane) { v[4] = asuint((asfloat(v[4]) - asfloat(v[23]))); } // 3760
                                         if (activeLane) { v[10] = asuint((asfloat(v[10]) - asfloat(v[23]))); } // 3764
                                         if (activeLane) { v[7] = asuint((asfloat(v[7]) - asfloat(v[23]))); } // 3768
                                         if (activeLane) { v[18] = asuint(LegacyMul(asfloat(0x40e00000u), asfloat(v[18]))); } // 376C
                                         if (activeLane) { v[3] = asuint((asfloat(v[3]) - asfloat(v[23]))); } // 3774
                                         if (activeLane) { v[13] = asuint(LegacyMul(asfloat(v[13]), asfloat(v[18]))); } // 3778
                                         if (activeLane) { v[12] = asuint(LegacyMul(asfloat(v[12]), asfloat(v[18]))); } // 377C
                                         if (activeLane) { v[11] = asuint(LegacyMul(asfloat(v[11]), asfloat(v[18]))); } // 3780
                                         if (activeLane) { v[17] = asuint(LegacyMul(asfloat(v[17]), asfloat(v[18]))); } // 3784
                                         if (activeLane) { v[14] = asuint(LegacyMul(asfloat(v[14]), asfloat(v[18]))); } // 3788
                                         if (activeLane) { v[13] = asuint(round(asfloat(v[13]))); } // 378C
                                         if (activeLane) { v[12] = asuint(round(asfloat(v[12]))); } // 3790
                                         if (activeLane) { v[11] = asuint(round(asfloat(v[11]))); } // 3794
                                         if (activeLane) { v[17] = asuint(round(asfloat(v[17]))); } // 3798
                                         if (activeLane) { v[14] = asuint(round(asfloat(v[14]))); } // 379C
                                         if (activeLane) { v[13] = FloatToUint(asfloat(v[13])); } // 37A0
                                         if (activeLane) { v[12] = FloatToUint(asfloat(v[12])); } // 37A4
                                         if (activeLane) { v[11] = FloatToUint(asfloat(v[11])); } // 37A8
                                         if (activeLane) { v[17] = FloatToUint(asfloat(v[17])); } // 37AC
                                         if (activeLane) { v[14] = FloatToUint(asfloat(v[14])); } // 37B0
                                         vcc = activeLane && (7u == v[13]); // 37B4
                                         if (activeLane) { v[15] = asuint(LegacyMul(asfloat(v[15]), asfloat(v[18]))); } // 37B8
                                         if (activeLane) { v[16] = asuint(LegacyMul(asfloat(v[16]), asfloat(v[18]))); } // 37BC
                                         if (activeLane) { v[9] = asuint(LegacyMul(asfloat(v[9]), asfloat(v[18]))); } // 37C0
                                         if (activeLane) { v[8] = asuint(LegacyMul(asfloat(v[8]), asfloat(v[18]))); } // 37C4
                                         if (activeLane) { v[22] = (vcc ? 0xfff9u : 0u); } // 37C8
                                         vcc = activeLane && (7u == v[12]); // 37D4
                                         if (activeLane) { v[15] = asuint(round(asfloat(v[15]))); } // 37D8
                                         if (activeLane) { v[16] = asuint(round(asfloat(v[16]))); } // 37DC
                                         if (activeLane) { v[9] = asuint(round(asfloat(v[9]))); } // 37E0
                                         if (activeLane) { v[8] = asuint(round(asfloat(v[8]))); } // 37E4
                                         if (activeLane) { v[25] = (vcc ? 0x1ff9u : 0u); } // 37E8
                                         vcc = activeLane && (0u != v[11]); // 37F4
                                         if (activeLane) { v[15] = FloatToUint(asfloat(v[15])); } // 37F8
                                         if (activeLane) { v[16] = FloatToUint(asfloat(v[16])); } // 37FC
                                         if (activeLane) { v[9] = FloatToUint(asfloat(v[9])); } // 3800
                                         if (activeLane) { v[8] = FloatToUint(asfloat(v[8])); } // 3804
                                         if (activeLane) { v[26] = (vcc ? 1u : 0u); } // 3808
                                         vcc = activeLane && (7u == v[11]); // 3810
                                         if (activeLane) { v[5] = asuint(LegacyMul(asfloat(v[5]), asfloat(v[18]))); } // 3814
                                         if (activeLane) { v[4] = asuint(LegacyMul(asfloat(v[4]), asfloat(v[18]))); } // 3818
                                         if (activeLane) { v[10] = asuint(LegacyMul(asfloat(v[10]), asfloat(v[18]))); } // 381C
                                         if (activeLane) { v[7] = asuint(LegacyMul(asfloat(v[7]), asfloat(v[18]))); } // 3820
                                         if (activeLane) { v[27] = (vcc ? 7u : 0u); } // 3824
                                         vcc = activeLane && (0u != v[13]); // 382C
                                         if (activeLane) { v[5] = asuint(round(asfloat(v[5]))); } // 3830
                                         if (activeLane) { v[4] = asuint(round(asfloat(v[4]))); } // 3834
                                         if (activeLane) { v[10] = asuint(round(asfloat(v[10]))); } // 3838
                                         if (activeLane) { v[7] = asuint(round(asfloat(v[7]))); } // 383C
                                         if (activeLane) { carryA=v[22]; carryB=v[13]; carrySum=carryA+carryB; v[13]=carrySum+(vcc?1u:0u); vcc=carrySum<carryA || v[13]<carrySum; } // 3840
                                         vcc = activeLane && (0u != v[12]); // 3844
                                         if (activeLane) { v[22] = (v[26] - v[27]); } // 3848
                                         if (activeLane) { v[5] = FloatToUint(asfloat(v[5])); } // 384C
                                         if (activeLane) { v[4] = FloatToUint(asfloat(v[4])); } // 3850
                                         if (activeLane) { v[10] = FloatToUint(asfloat(v[10])); } // 3854
                                         if (activeLane) { carryA=v[25]; carryB=v[12]; carrySum=carryA+carryB; v[12]=carrySum+(vcc?1u:0u); vcc=carrySum<carryA || v[12]<carrySum; } // 3858
                                         vcc = activeLane && (7u == v[17]); // 385C
                                         if (activeLane) { v[11] = (v[22] + v[11]); } // 3860
                                         if (activeLane) { v[3] = asuint(LegacyMul(asfloat(v[3]), asfloat(v[18]))); } // 3864
                                         if (activeLane) { v[13] = (v[13] << (16u & 31u)); } // 3868
                                         if (activeLane) { v[12] = (v[12] << (19u & 31u)); } // 386C
                                         if (activeLane) { v[25] = (vcc ? 0x3f9u : 0u); } // 3870
                                         vcc = activeLane && (0u != v[17]); // 387C
                                         if (activeLane) { v[22] = (v[11] >> (1u & 31u)); } // 3880
                                         if (activeLane) { v[3] = asuint(round(asfloat(v[3]))); } // 3884
                                         if (activeLane) { carryA=v[25]; carryB=v[17]; carrySum=carryA+carryB; v[17]=carrySum+(vcc?1u:0u); vcc=carrySum<carryA || v[17]<carrySum; } // 3888
                                         vcc = activeLane && (7u == v[14]); // 388C
                                         if (activeLane) { v[3] = FloatToUint(asfloat(v[3])); } // 3890
                                         if (activeLane) { v[17] = (v[17] << (22u & 31u)); } // 3894
                                         if (activeLane) { v[25] = (vcc ? 0x3ffffff9u : 0u); } // 3898
                                         vcc = activeLane && (0u != v[14]); // 38A4
                                         if (activeLane) { carryA=v[25]; carryB=v[14]; carrySum=carryA+carryB; v[14]=carrySum+(vcc?1u:0u); vcc=carrySum<carryA || v[14]<carrySum; } // 38A8
                                         vcc = activeLane && (7u == v[15]); // 38AC
                                         if (activeLane) { v[14] = ((v[14] << (2u & 31u)) | v[22]); } // 38B0
                                         if (activeLane) { v[22] = (vcc ? asuint(-7) : 0u); } // 38B8
                                         vcc = activeLane && (0u != v[15]); // 38C0
                                         if (activeLane) { carryA=v[22]; carryB=v[15]; carrySum=carryA+carryB; v[15]=carrySum+(vcc?1u:0u); vcc=carrySum<carryA || v[15]<carrySum; } // 38C4
                                         vcc = activeLane && (7u == v[16]); // 38C8
                                         if (activeLane) { v[14] = ((v[15] << (5u & 31u)) | v[14]); } // 38CC
                                         if (activeLane) { v[22] = (vcc ? 0x79u : 0u); } // 38D4
                                         vcc = activeLane && (7u == v[9]); // 38E0
                                         if (activeLane) { v[15] = (vcc ? asuint(-7) : 0u); } // 38E4
                                         vcc = activeLane && (0u != v[9]); // 38EC
                                         if (activeLane) { carryA=v[15]; carryB=v[9]; carrySum=carryA+carryB; v[9]=carrySum+(vcc?1u:0u); vcc=carrySum<carryA || v[9]<carrySum; } // 38F0
                                         vcc = activeLane && (7u == v[8]); // 38F4
                                         if (activeLane) { v[9] = ((v[9] << (8u & 31u)) | v[14]); } // 38F8
                                         if (activeLane) { v[15] = (vcc ? asuint(-7) : 0u); } // 3900
                                         vcc = activeLane && (0u != v[8]); // 3908
                                         if (activeLane) { carryA=v[15]; carryB=v[8]; carrySum=carryA+carryB; v[8]=carrySum+(vcc?1u:0u); vcc=carrySum<carryA || v[8]<carrySum; } // 390C
                                         vcc = activeLane && (0u != v[16]); // 3910
                                         if (activeLane) { v[8] = ((v[8] << (11u & 31u)) | v[9]); } // 3914
                                         if (activeLane) { carryA=v[22]; carryB=v[16]; carrySum=carryA+carryB; v[14]=carrySum+(vcc?1u:0u); vcc=carrySum<carryA || v[14]<carrySum; } // 391C
                                         vcc = activeLane && (7u == v[5]); // 3920
                                         if (activeLane) { v[16] = asuint((asfloat(v[6]) - asfloat(v[23]))); } // 3924
                                         if (activeLane) { v[14] = (v[14] << (25u & 31u)); } // 3928
                                         if (activeLane) { v[15] = (vcc ? asuint(-7) : 0u); } // 392C
                                         vcc = activeLane && (0u != v[5]); // 3934
                                         if (activeLane) { v[6] = asuint(LegacyMul(asfloat(v[16]), asfloat(v[18]))); } // 3938
                                         if (activeLane) { carryA=v[15]; carryB=v[5]; carrySum=carryA+carryB; v[5]=carrySum+(vcc?1u:0u); vcc=carrySum<carryA || v[5]<carrySum; } // 393C
                                         vcc = activeLane && (7u == v[4]); // 3940
                                         if (activeLane) { v[6] = asuint(round(asfloat(v[6]))); } // 3944
                                         if (activeLane) { v[5] = ((v[5] << (14u & 31u)) | v[8]); } // 3948
                                         if (activeLane) { v[15] = (vcc ? asuint(-7) : 0u); } // 3950
                                         vcc = activeLane && (0u != v[4]); // 3958
                                         if (activeLane) { v[6] = FloatToUint(asfloat(v[6])); } // 395C
                                         if (activeLane) { carryA=v[15]; carryB=v[4]; carrySum=carryA+carryB; v[4]=carrySum+(vcc?1u:0u); vcc=carrySum<carryA || v[4]<carrySum; } // 3960
                                         vcc = activeLane && (7u == v[10]); // 3964
                                         if (activeLane) { v[15] = asuint((asfloat(v[2]) - asfloat(v[23]))); } // 3968
                                         if (activeLane) { v[4] = ((v[4] << (17u & 31u)) | v[5]); } // 396C
                                         if (activeLane) { v[8] = (vcc ? 9u : 0u); } // 3974
                                         vcc = activeLane && (7u == v[6]); // 397C
                                         if (activeLane) { v[2] = asuint(LegacyMul(asfloat(v[15]), asfloat(v[18]))); } // 3980
                                         if (activeLane) { v[5] = (vcc ? asuint(-7) : 0u); } // 3984
                                         vcc = activeLane && (0u != v[6]); // 398C
                                         if (activeLane) { v[2] = asuint(round(asfloat(v[2]))); } // 3990
                                         if (activeLane) { carryA=v[5]; carryB=v[6]; carrySum=carryA+carryB; v[5]=carrySum+(vcc?1u:0u); vcc=carrySum<carryA || v[5]<carrySum; } // 3994
                                         vcc = activeLane && (0u != v[10]); // 3998
                                         if (activeLane) { v[6] = FloatToUint(asfloat(v[7])); } // 399C
                                         if (activeLane) { v[2] = FloatToUint(asfloat(v[2])); } // 39A0
                                         if (activeLane) { v[4] = ((v[5] << (20u & 31u)) | v[4]); } // 39A4
                                         if (activeLane) { carryA=v[8]; carryB=v[10]; carrySum=carryA+carryB; v[7]=carrySum+(vcc?1u:0u); vcc=carrySum<carryA || v[7]<carrySum; } // 39AC
                                         vcc = activeLane && (7u == v[6]); // 39B0
                                         if (activeLane) { v[8] = (v[13] | v[21] | v[12]); } // 39B4
                                         if (activeLane) { v[5] = (vcc ? asuint(-7) : 0u); } // 39BC
                                         vcc = activeLane && (0u != v[6]); // 39C4
                                         if (activeLane) { carryA=v[5]; carryB=v[6]; carrySum=carryA+carryB; v[5]=carrySum+(vcc?1u:0u); vcc=carrySum<carryA || v[5]<carrySum; } // 39C8
                                         vcc = activeLane && (7u == v[2]); // 39CC
                                         if (activeLane) { v[6] = (v[7] << (28u & 31u)); } // 39D0
                                         if (activeLane) { v[4] = ((v[5] << (23u & 31u)) | v[4]); } // 39D4
                                         if (activeLane) { v[7] = (vcc ? asuint(-7) : 0u); } // 39DC
                                         vcc = activeLane && (0u != v[2]); // 39E4
                                         if (activeLane) { v[5] = (v[11] << (31u & 31u)); } // 39E8
                                         if (activeLane) { carryA=v[7]; carryB=v[2]; carrySum=carryA+carryB; v[2]=carrySum+(vcc?1u:0u); vcc=carrySum<carryA || v[2]<carrySum; } // 39EC
                                         vcc = activeLane && (7u == v[3]); // 39F0
                                         if (activeLane) { v[2] = ((v[2] << (26u & 31u)) | v[4]); } // 39F4
                                         if (activeLane) { v[10] = (vcc ? asuint(-7) : 0u); } // 39FC
                                         vcc = activeLane && (0u != v[3]); // 3A04
                                         if (activeLane) { v[4] = (v[8] | v[17] | v[14]); } // 3A08
                                         if (activeLane) { carryA=v[10]; carryB=v[3]; carrySum=carryA+carryB; v[3]=carrySum+(vcc?1u:0u); vcc=carrySum<carryA || v[3]<carrySum; } // 3A10
                                         if (activeLane) { v[21] = (v[4] | v[6] | v[5]); } // 3A14
                                         if (activeLane) { v[22] = ((v[3] << (29u & 31u)) | v[2]); } // 3A1C
                                         activeLane = m[0]; // 3A24
                                         // typed host resource binding replaces descriptor fetch // 3A28
                                         if (activeLane) { v[23] = ((v[20] << (16u & 31u)) | v[19]); } // 3A30
                                         // s_waitcnt (synchronous host lowering) // 3A38
                                         if (activeLane) { OutputBlocks[uint2(v[0],v[1])] = uint4(v[21],v[22],v[23],v[24]); } // 3A3C
                                         // s_endpgm (synchronous host lowering) // 3A44
                                     }
                                     """;

    // This captured program has one reciprocal extent for both axes. Keep square
    // sources only. A BC3 block spans four texels; a group spans eight blocks.
    private static bool IsSupportedSourceExtent(
        ulong width,
        uint height)
    {
        return width == height && width is >= 1 and <= 16384 && (width is 1 or 2 || (width & 3UL) == 0);
    }

    public static bool ValidateDispatchCoverage(
        ulong width,
        uint height,
        ulong outputWidth,
        uint outputHeight,
        uint groupsX,
        uint groupsY)
    {
        if (!IsSupportedSourceExtent(
                width: width,
                height: height))
        {
            return false;
        }

        var blocks = ((uint)width + 3U) / 4U;
        var groups = (blocks + 7U) / 8U;

        return outputWidth == blocks && outputHeight == blocks && groupsX == groups && groupsY == groups;
    }

    public static bool ValidateParameters(
        ReadOnlySpan<byte> data,
        uint width,
        uint height)
    {
        if (data.Length != ConstantBytes
            || !IsSupportedSourceExtent(
                width: width,
                height: height))
        {
            return false;
        }

        var scale = BinaryPrimitives.ReadSingleLittleEndian(source: data);
        var mode = BinaryPrimitives.ReadSingleLittleEndian(source: data[8..]);

        return scale == 1.0f / width && float.IsFinite(f: mode);
    }
}
