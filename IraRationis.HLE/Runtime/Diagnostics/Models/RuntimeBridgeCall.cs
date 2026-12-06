// /*
//  * @file RuntimeBridgeCall.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Diagnostics\Models\RuntimeBridgeCall.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.HLE.Runtime.Diagnostics.Models;

internal readonly record struct RuntimeBridgeCall(
    RuntimeBridgeDiagnostics? Session,
    RuntimeBridgeOperation Operation,
    long Id,
    RuntimeBridgeQueryObservation? Query = null);
