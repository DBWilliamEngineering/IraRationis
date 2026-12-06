// /*
//  * @file IImportResolver.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Loader\Imports\IImportResolver.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.Loader.Imports.Models;
using IraRationis.PE.Models;

namespace IraRationis.Loader.Imports;

public interface IImportResolver
{
    ImportResolution? Resolve(
        string dll,
        ImportSymbol symbol);
}
