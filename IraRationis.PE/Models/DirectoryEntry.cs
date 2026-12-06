// /*
//  * @file DirectoryEntry.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.PE\Models\DirectoryEntry.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.PE.Models;

public readonly record struct DirectoryEntry(
    uint Rva,
    uint Size)
{
    public bool Present
    {
        get
        {
            return Rva != 0 && Size != 0;
        }
    }
}
