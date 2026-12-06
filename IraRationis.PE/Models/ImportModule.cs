// /*
//  * @file ImportModule.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.PE\Models\ImportModule.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.PE.Models;

public sealed record ImportModule(
    string Dll,
    IReadOnlyList<ImportEntry> Entries);
