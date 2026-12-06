// /*
//  * @file GameInputSlot.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Input\Models\GameInputSlot.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.HLE.Input.Models;

internal sealed class GameInputSlot
{
    public bool Connected;

    public ulong Sequence;

    public List<GameInputSnapshot> History
    {
        get;
    } = [];
}
