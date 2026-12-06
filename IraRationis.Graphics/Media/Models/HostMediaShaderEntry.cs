// /*
//  * @file HostMediaShaderEntry.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Media\Models\HostMediaShaderEntry.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using GraphicsDevice = IraRationis.Graphics.ConsoleGraphicsDevice.ConsoleGraphicsDevice;

namespace IraRationis.Graphics.Media.Models;

internal sealed class HostMediaShaderEntry(
    string source,
    TextWriter report,
    long lastUse)
{
    public readonly Lazy<byte[]> Bytecode = new(
        valueFactory: () => GraphicsDevice.CompileUncachedHostMediaShader(
            source: source,
            report: report),
        mode: LazyThreadSafetyMode.ExecutionAndPublication);

    public bool Accounted;

    public long LastUse = lastUse;

    public int Size;
}
