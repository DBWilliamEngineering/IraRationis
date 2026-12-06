// /*
//  * @file HleExport.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Models\HleExport.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.HLE.Runtime.Models;

public sealed record HleExport(
    string Name,
    nuint Address);
