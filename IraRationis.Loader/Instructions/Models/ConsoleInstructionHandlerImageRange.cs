// /*
//  * @file ConsoleInstructionHandlerImageRange.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Loader\Instructions\Models\ConsoleInstructionHandlerImageRange.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Loader.Instructions.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal readonly struct ConsoleInstructionHandlerImageRange
{
    public readonly nuint Start;

    public readonly nuint End;

    public ConsoleInstructionHandlerImageRange(
        nuint start,
        nuint end)
    {
        Start = start;

        End = end;
    }
}
