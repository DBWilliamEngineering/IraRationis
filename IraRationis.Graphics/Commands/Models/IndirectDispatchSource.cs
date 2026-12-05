/*
 * @file IndirectDispatchSource.cs
 * @description Retains a generation-qualified CPU-backed dispatch argument range for submission.
 * @author Damon William
 * @date 2026-12-03
 */

namespace IraRationis.Graphics.Commands.Models;

internal readonly record struct IndirectDispatchCountSource(nint Resource, long Generation, ulong Offset, ulong Address);

internal readonly record struct IndirectDispatchSource(nint Resource, long Generation, ulong Offset, ulong Address,
    IndirectDispatchCountSource? CountSource = null)
{
    public const int Bytes = 3 * sizeof(uint);
}
