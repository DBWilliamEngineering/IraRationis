// /*
//  * @file RuntimeBridgeQuerySeries.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Diagnostics\Models\RuntimeBridgeQuerySeries.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.HLE.Runtime.Diagnostics.Models;

internal sealed class RuntimeBridgeQuerySeries
{
    internal long Completed;

    internal long Failures;

    internal long Reported;

    internal long Started;
}
