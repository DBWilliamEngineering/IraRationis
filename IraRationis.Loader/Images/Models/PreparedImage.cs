// /*
//  * @file PreparedImage.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Loader\Images\Models\PreparedImage.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.PE.Parsing;

namespace IraRationis.Loader.Images.Models;

public sealed record PreparedImage(
    PeImage Info,
    byte[] Bytes,
    string OriginalHash)
{
    public string FileName
    {
        get
        {
            return $"irx-image-{OriginalHash[..16]}.dll";
        }
    }
}
