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
    PackedChannels
}
