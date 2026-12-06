// /*
//  * @file RuntimeBridgeQueryObservation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Diagnostics\Models\RuntimeBridgeQueryObservation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.HLE.Runtime.Diagnostics.Models;

internal readonly record struct RuntimeBridgeQueryObservation(
    long Id,
    RuntimeBridgeQueryKey Key,
    RuntimeBridgeQuerySeries? Series,
    long Sequence,
    long StartedTicks,
    nint Output,
    bool BeginRecorded);
