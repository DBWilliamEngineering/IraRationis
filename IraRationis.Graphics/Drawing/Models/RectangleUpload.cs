// /*
//  * @file RectangleUpload.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Drawing\Models\RectangleUpload.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Commands.Models;
using GraphicsDevice = IraRationis.Graphics.ConsoleGraphicsDevice.ConsoleGraphicsDevice;

namespace IraRationis.Graphics.Drawing.Models;

internal sealed class RectangleUpload(
    ulong table,
    ulong vertex,
    uint stride,
    RecordedUploadSlice slice)
{
    public readonly RecordedUploadSlice Slice = slice;

    public readonly uint Stride = stride;

    public readonly ulong Table = table;

    public readonly ulong Vertex = vertex;

    public bool AlphaOnlyTarget;

    public int Capacity;

    public int ConstantBytes = GraphicsDevice.RectangleConstantBytes;

    public int ConstantOffset;

    public nint DepthTarget;

    public DualMaskRectangleBindings? DualMask;

    public IndexedUploadPlan? Indexed;

    public bool IndexedArray;

    public bool IndexedColor;

    public int NonIndexedVertexBytes;

    public int Phase;

    public nint Target;
}
