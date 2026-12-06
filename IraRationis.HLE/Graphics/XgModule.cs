// /*
//  * @file XgModule.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Graphics\XgModule.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.Graphics.Textures;
using IraRationis.HLE.Runtime.Models;

namespace IraRationis.HLE.Graphics;

public static class XgModule
{
    public static HleModule Create()
    {
        return new HleModule(
            Name: "xg",
            Dlls: ["xg_xs.dll"],
            Exports:
            [
                new HleExport(
                    Name: "XGSuggestSwizzleMode",
                    Address: (nuint)TextureComputer.SuggestAddress),
                new HleExport(
                    Name: "XGCreateTextureComputer",
                    Address: (nuint)TextureComputer.CreateAddress)
            ]);
    }
}
