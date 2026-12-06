// /*
//  * @file GraphicsMemoryBudgetSnapshot.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Device\Hardware\Models\GraphicsMemoryBudgetSnapshot.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Device.Hardware.Models;

public sealed record GraphicsMemoryBudgetSnapshot
{
    public GraphicsMemoryBudgetSnapshot(
        ulong budgetBytes,
        ulong currentUsageBytes)
    {
        BudgetBytes = budgetBytes;
        CurrentUsageBytes = currentUsageBytes;
    }

    public ulong BudgetBytes
    {
        get;
    }

    public ulong CurrentUsageBytes
    {
        get;
    }

    public ulong HeadroomBytes
    {
        get
        {
            return CurrentUsageBytes >= BudgetBytes
                ? 0
                : BudgetBytes - CurrentUsageBytes;
        }
    }
}
