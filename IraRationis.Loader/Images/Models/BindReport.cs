// /*
//  * @file BindReport.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Loader\Images\Models\BindReport.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.Loader.Imports.Models;

namespace IraRationis.Loader.Images.Models;

public sealed record BindReport(
    int Hle,
    int Host,
    int Title,
    IReadOnlyList<MissingImport> Missing);
