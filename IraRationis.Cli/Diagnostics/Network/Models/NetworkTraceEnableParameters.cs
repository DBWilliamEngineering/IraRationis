// /*
//  * @file NetworkTraceEnableParameters.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Diagnostics\Network\Models\NetworkTraceEnableParameters.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Runtime.InteropServices;

namespace IraRationis.Cli.Diagnostics.Network.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal unsafe struct NetworkTraceEnableParameters
{
    public uint Version;

    public uint EnableProperty;

    public uint ControlFlags;

    public Guid SourceId;

    public NetworkTraceFilterDescriptor* Filters;

    public uint FilterCount;
}
