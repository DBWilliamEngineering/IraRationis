// /*
//  * @file MissingImport.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Loader\Imports\Models\MissingImport.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Loader.Imports.Models;

public sealed record MissingImport(
    string Dll,
    string Symbol,
    uint SlotRva);
