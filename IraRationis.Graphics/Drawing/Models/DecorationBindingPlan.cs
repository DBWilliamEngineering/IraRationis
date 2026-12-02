/*
 * @file DecorationBindingPlan.cs
 * @description Describes the guest root table and byte offsets used by decoration materials.
 * @author Damon William
 * @date 2026-12-02
 */

namespace IraRationis.Graphics.Drawing.Models;

internal sealed record DecorationBindingPlan(uint Slot, ulong MaterialOffset, ulong ConstantOffset);
