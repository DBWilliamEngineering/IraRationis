// /*
//  * @file IdentityCopyClassification.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\IdentityCopyClassification.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Compute;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    private static bool IsIdentityImageCopyShader(
        ComputeShaderContainer shader)
    {
        var result = Volatile.Read(location: ref shader.IdentityCopyClassification);

        if (result == 0)
        {
            result = IdentityImageCopyCompiler.Matches(container: shader.Bytes)
                ? 1
                : -1;

            Interlocked.CompareExchange(
                location1: ref shader.IdentityCopyClassification,
                value: result,
                comparand: 0);
        }

        return result == 1;
    }
}
