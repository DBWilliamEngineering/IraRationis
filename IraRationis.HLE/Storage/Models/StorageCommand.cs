// /*
//  * @file StorageCommand.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Storage\Models\StorageCommand.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.HLE.Storage.Models;

internal sealed record StorageCommand(
    StorageRequest Request,
    nint File,
    nint Status,
    uint Index);
