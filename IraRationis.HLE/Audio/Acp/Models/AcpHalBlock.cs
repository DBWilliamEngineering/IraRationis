// /*
//  * @file AcpHalBlock.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Acp\Models\AcpHalBlock.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.HLE.Audio.Acp.Models;

internal readonly record struct AcpHalBlock(
    nuint Host,
    uint Device,
    uint Size,
    bool ContextOwned);
