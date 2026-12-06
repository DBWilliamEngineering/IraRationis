// /*
//  * @file XAsyncOperation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Services\Async\Models\XAsyncOperation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.HLE.Runtime.Services.Async.Models;

internal enum XAsyncOperation : uint
{
    Begin = 0,

    DoWork = 1,

    GetResult = 2,

    Cancel = 3,

    Cleanup = 4
}
