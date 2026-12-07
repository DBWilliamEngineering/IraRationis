// /*
//  * @file IndirectDispatchSource.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Commands\Models\IndirectDispatchSource.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file IndirectDispatchSource.cs
 * @description Retains a generation-qualified CPU-backed dispatch argument range for submission.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Graphics.Commands.Models;

internal readonly record struct IndirectDispatchCountSource(
    nint Resource,
    long Generation,
    ulong Offset,
    ulong Address);

internal readonly record struct IndirectDispatchSource(
    nint Resource,
    long Generation,
    ulong Offset,
    ulong Address,
    IndirectDispatchCountSource? CountSource = null,
    uint MaximumCount = 1,
    uint Stride = 0)
{
    public const int Bytes = 3 * sizeof(uint);
}
