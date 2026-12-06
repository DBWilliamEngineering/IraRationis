// /*
//  * @file ConsoleInstruction.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Loader\Instructions\Models\ConsoleInstruction.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Loader.Instructions.Models;

public readonly record struct ConsoleInstruction(
    ConsoleInstructionKind Kind,
    int Length,
    int Destination = 0,
    int? Source = null,
    bool RegisterField = false,
    byte FieldLength = 0,
    byte FieldIndex = 0);
