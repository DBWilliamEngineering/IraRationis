// /*
//  * @file RootSignatureObject.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\RootSignatures\Models\RootSignatureObject.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;
using IraRationis.Graphics.Device.Models;

namespace IraRationis.Graphics.RootSignatures.Models;

[StructLayout(layoutKind: LayoutKind.Sequential)]
internal struct RootSignatureObject
{
    public GraphicsObjectHeader Header;

    public nuint BlobSize;
}
