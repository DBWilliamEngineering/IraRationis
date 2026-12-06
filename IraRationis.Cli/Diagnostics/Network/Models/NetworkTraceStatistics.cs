// /*
//  * @file NetworkTraceStatistics.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Diagnostics\Network\Models\NetworkTraceStatistics.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

namespace IraRationis.Cli.Diagnostics.Network.Models;

internal readonly record struct NetworkTraceStatistics(
    uint EventsLost,
    uint BuffersLost,
    uint BuffersWritten);
