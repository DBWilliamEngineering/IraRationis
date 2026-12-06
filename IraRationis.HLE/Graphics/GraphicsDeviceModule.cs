// /*
//  * @file GraphicsDeviceModule.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Graphics\GraphicsDeviceModule.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.Graphics.ConsoleGraphicsDevice;
using IraRationis.HLE.Memory;
using IraRationis.HLE.Memory.XMemModule;
using IraRationis.HLE.Runtime.Models;

namespace IraRationis.HLE.Graphics;

public static class GraphicsDeviceModule
{
    public static HleModule Create()
    {
        ConsoleGraphicsDevice.ConfigureResourceAllocator(resolver: XMemModule.GetGraphicsAllocationHooks);

        ConsoleGraphicsDevice.ConfigurePageMapper(mapper: PhysicalPageModule.MapAlias);

        var address = ConsoleGraphicsDevice.ExportAddress;

        return new HleModule(
            Name: "d3d12-device",
            Dlls: ["d3d12_xs.dll"],
            Exports:
            [
                new HleExport(
                    Name: "D3D12XboxCreateDevice",
                    Address: (nuint)address)
            ]);
    }
}
