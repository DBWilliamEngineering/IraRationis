// /*
//  * @file XMemBasicInformation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Memory\Models\XMemBasicInformation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Memory.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct XMemBasicInformation
{
    public XMemMemoryInformation Host;

    public ulong Flags;

    public uint TagCode;

    public uint Tag;
}
