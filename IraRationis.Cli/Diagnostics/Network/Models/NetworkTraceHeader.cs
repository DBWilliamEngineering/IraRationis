// /*
//  * @file NetworkTraceHeader.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Diagnostics\Network\Models\NetworkTraceHeader.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Cli.Diagnostics.Network.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct NetworkTraceHeader
{
    public uint BufferSize;

    public uint ProviderId;

    public ulong HistoricalContext;

    public long Timestamp;

    public Guid Guid;

    public uint ClientContext;

    public uint Flags;
}
