// /*
//  * @file RootSignatureDescription.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Graphics\Models\RootSignatureDescription.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Graphics.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct RootSignatureDescription
{
    public uint ParameterCount;

    public nint Parameters;

    public uint SamplerCount;

    public nint Samplers;

    public uint Flags;
}
