// /*
//  * @file IHostFunctionObserver.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Diagnostics\IHostFunctionObserver.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.PE.Models;

namespace IraRationis.HLE.Runtime.Diagnostics;

public interface IHostFunctionObserver
{
    nuint Observe(
        string library,
        ImportSymbol symbol,
        nuint address);
}
