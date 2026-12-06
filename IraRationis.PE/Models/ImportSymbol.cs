// /*
//  * @file ImportSymbol.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.PE\Models\ImportSymbol.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.PE.Models;

public sealed record ImportSymbol(
    string? Name,
    ushort HintOrOrdinal)
{
    public override string ToString()
    {
        return Name ?? $"#{HintOrOrdinal}";
    }
}
