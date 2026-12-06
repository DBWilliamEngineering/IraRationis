// /*
//  * @file ConsoleInstructionKind.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Loader\Instructions\Models\ConsoleInstructionKind.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Loader.Instructions.Models;

public enum ConsoleInstructionKind
{
    Clwb,

    Clzero,

    ClzeroLoop,

    Rdpru,

    Monitorx,

    Mwaitx,

    Rdpid,

    Extrq,

    Insertq,

    Ud2
}
