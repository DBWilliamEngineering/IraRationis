// /*
//  * @file GlobalBarrierGroup.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Synchronization\Models\GlobalBarrierGroup.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.Synchronization.Models;

// The SDK union has a pointer-sized member at offset 8 on x64.
// Keep its representation explicit instead of depending on a generated union member name.
[StructLayout(layoutKind: LayoutKind.Sequential)]
internal unsafe struct GlobalBarrierGroup
{
    public D3D12_BARRIER_TYPE Type;

    public uint Count;

    public D3D12_GLOBAL_BARRIER* Barriers;
}
