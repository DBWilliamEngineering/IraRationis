// /*
//  * @file XMemWorkingSet.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Memory\Models\XMemWorkingSet.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Memory.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct XMemWorkingSet
{
    public nuint TitleLimit;

    public nuint TitleUsed;

    public nuint ToolsLimit;

    public nuint ToolsUsed;

    public uint StackUsed;

    public uint PhysicalPages;

    public nuint GpuOptimalLimit;

    public nuint GpuOptimalUsed;

    public nuint ToolsGpuOptimalLimit;

    public nuint ToolsGpuOptimalUsed;

    public uint KernelPoolUsed;

    public uint KernelPoolLimit;
}
