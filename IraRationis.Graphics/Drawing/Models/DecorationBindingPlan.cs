// /*
//  * @file DecorationBindingPlan.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Drawing\Models\DecorationBindingPlan.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-02-2026::11:12:54
//  */

/*
 * @file DecorationBindingPlan.cs
 * @description Describes the guest root table and byte offsets used by decoration materials.
 * @author Damon William
 * @date 2026-12-02
 */

namespace IraRationis.Graphics.Drawing.Models;

internal sealed record DecorationBindingPlan(
    uint Slot,
    ulong MaterialOffset,
    ulong ConstantOffset);
