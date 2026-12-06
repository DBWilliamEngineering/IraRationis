// /*
//  * @file CpuInstructionSets.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Core\Hardware\Models\CpuInstructionSets.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

namespace IraRationis.Core.Hardware.Models;

[Flags]
public enum CpuInstructionSets
{
    None = 0,

    Sse2 = 1 << 0,

    Sse3 = 1 << 1,

    Ssse3 = 1 << 2,

    Sse41 = 1 << 3,

    Sse42 = 1 << 4,

    Avx = 1 << 5,

    Avx2 = 1 << 6,

    Fma = 1 << 7,

    Avx512F = 1 << 8,

    Avx512Bw = 1 << 9,

    Avx512Dq = 1 << 10,

    Avx512Vl = 1 << 11,

    AdvSimd = 1 << 12
}
