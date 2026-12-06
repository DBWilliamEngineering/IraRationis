// /*
//  * @file GraphicsHooks.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Memory\XMemModule\GraphicsHooks.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.HLE.Memory.XMemModule;

public static partial class XMemModule
{
    internal static (nint Allocate, nint Free) GetGraphicsAllocationHooks()
    {
        return (GetHook(index: 0), GetHook(index: 1));
    }
}
