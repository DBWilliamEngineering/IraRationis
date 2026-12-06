// /*
//  * @file VersionedUploadBufferSnapshot.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Resources\Models\VersionedUploadBufferSnapshot.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Resources.Models;

internal sealed class VersionedUploadBufferSnapshot(
    ulong version,
    int offset,
    byte[] bytes)
{
    internal ulong Version
    {
        get;
    } = version;

    internal int Offset
    {
        get;
    } = offset;

    internal ReadOnlySpan<byte> Bytes
    {
        get
        {
            return bytes;
        }
    }
}
