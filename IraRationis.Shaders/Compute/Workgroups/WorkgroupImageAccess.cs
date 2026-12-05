/*
 * @file WorkgroupImageAccess.cs
 * @description Records the register operands of an admitted 2D image query or mip load.
 * @author Damon William
 * @date 2026-12-05
 */

namespace IraRationis.Shaders.Compute.Workgroups;

internal readonly record struct WorkgroupImageAccess(int ResourceRegister, int DestinationRegister,
    int XRegister, int YRegister, int LodRegister, int ResultCount)
{
    internal bool IsQuery
    {
        get
        {
            return ResultCount == 2;
        }
    }
}
