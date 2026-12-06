// /*
//  * @file ImportThunksSite.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Loader\Imports\Models\ImportThunksSite.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Loader.Imports.Models;

internal sealed class ImportThunksSite(
    MissingImport import,
    UnimplementedPolicy policy)
{
    public int Calls;

    public MissingImport Import
    {
        get;
    } = import;

    public UnimplementedPolicy Policy
    {
        get;
    } = policy;
}
