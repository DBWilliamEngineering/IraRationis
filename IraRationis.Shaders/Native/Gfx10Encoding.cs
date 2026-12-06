// /*
//  * @file Gfx10Encoding.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Native\Gfx10Encoding.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Shaders.Native;

public enum Gfx10Encoding : byte
{
    Sop1,

    Sop2,

    Sopk,

    Sopc,

    Sopp,

    Smem,

    Vop1,

    Vop2,

    Vopc,

    Vop3,

    Vop3P,

    Vintrp,

    Ds,

    Mubuf,

    Mtbuf,

    Mimg,

    Exp,

    Flat,

    Global,

    Scratch
}
