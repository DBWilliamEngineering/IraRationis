// /*
//  * @file ComputeBindingForm.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\RootSignatures\Models\ComputeBindingForm.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-04-2026::17:12:19
//  */

/*
 * @file ComputeBindingForm.cs
 * @description Identifies how a native compute resource reaches its shader registers.
 * @author Damon William
 * @date 2026-12-04
 */

namespace IraRationis.Graphics.RootSignatures.Models;

public enum ComputeBindingForm : uint
{
    Constants = 0,

    RootView = 1,

    Table = 3,

    StaticSampler = 4
}
