// /*
//  * @file NativeInstructionHandlerOptions.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Loader\Instructions\Models\NativeInstructionHandlerOptions.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Loader.Instructions.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
public readonly struct NativeInstructionHandlerOptions
{
    public readonly uint Size;

    public readonly uint Flags;

    public NativeInstructionHandlerOptions(
        InstructionEmulationOptions options)
    {
        ArgumentNullException.ThrowIfNull(argument: options);

        Size = 8;

        Flags = (options.BatchClzero
                ? 1U
                : 0U)
            | (options.ProfileInstructions
                ? 2U
                : 0U)
            | (options.ResidentPageQueries
                ? 4U
                : 0U);
    }
}
