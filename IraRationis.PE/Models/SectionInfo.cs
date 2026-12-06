// /*
//  * @file SectionInfo.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.PE\Models\SectionInfo.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.PE.Models;

public sealed record SectionInfo(
    string Name,
    uint Rva,
    uint VirtualSize,
    uint FileOffset,
    uint FileSize,
    uint Characteristics)
{
    public uint BackedSize
    {
        get
        {
            return VirtualSize == 0
                ? FileSize
                : Math.Min(
                    val1: VirtualSize,
                    val2: FileSize);
        }
    }
}
