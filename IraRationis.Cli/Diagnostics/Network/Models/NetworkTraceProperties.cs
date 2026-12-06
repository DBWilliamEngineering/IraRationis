// /*
//  * @file NetworkTraceProperties.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Diagnostics\Network\Models\NetworkTraceProperties.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Cli.Diagnostics.Network.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct NetworkTraceProperties
{
    public NetworkTraceHeader Header;

    public uint BufferSize;

    public uint MinimumBuffers;

    public uint MaximumBuffers;

    public uint MaximumFileSize;

    public uint LogFileMode;

    public uint FlushTimer;

    public uint EnableFlags;

    public int AgeLimit;

    public uint NumberOfBuffers;

    public uint FreeBuffers;

    public uint EventsLost;

    public uint BuffersWritten;

    public uint LogBuffersLost;

    public uint RealTimeBuffersLost;

    public nint LoggerThreadId;

    public uint LogFileNameOffset;

    public uint LoggerNameOffset;
}
