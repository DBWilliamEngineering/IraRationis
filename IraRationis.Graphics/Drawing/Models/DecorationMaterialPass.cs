// /*
//  * @file DecorationMaterialPass.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Drawing\Models\DecorationMaterialPass.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-02-2026::11:12:37
//  */

/*
 * @file DecorationMaterialPass.cs
 * @description Identifies the verified decoration material pipeline variants.
 * @author Damon William
 * @date 2026-12-02
 */

namespace IraRationis.Graphics.Drawing.Models;

internal enum DecorationMaterialPass
{
    Atlas,

    SparseBlend,

    ColorAndNormal,

    MaterialFamily
}
