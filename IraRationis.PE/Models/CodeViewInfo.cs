// /*
//  * @file CodeViewInfo.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.PE\Models\CodeViewInfo.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.PE.Models;

public sealed record CodeViewInfo(
    string PdbPath,
    Guid Guid,
    uint Age)
{
    public string SymbolKey
    {
        get
        {
            return $"{Guid:N}{Age:X}".ToUpperInvariant();
        }
    }
}
