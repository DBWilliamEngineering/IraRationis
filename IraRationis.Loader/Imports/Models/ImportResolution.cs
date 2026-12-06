// /*
//  * @file ImportResolution.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Loader\Imports\Models\ImportResolution.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Loader.Imports.Models;

public readonly record struct ImportResolution(
    nuint Address,
    ImportProvenance Provenance);
