// /*
//  * @file WorkgroupImageAccess.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Compute\Workgroups\WorkgroupImageAccess.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file WorkgroupImageAccess.cs
 * @description Records the register operands of an admitted 2D image query or mip load.
 * @author Damon William
 * @date 2026-12-05
 */

namespace IraRationis.Shaders.Compute.Workgroups;

internal readonly record struct WorkgroupImageAccess(
    int ResourceRegister,
    int DestinationRegister,
    int XRegister,
    int YRegister,
    int LodRegister,
    int ResultCount)
{
    internal bool IsQuery
    {
        get
        {
            return ResultCount == 2;
        }
    }
}
