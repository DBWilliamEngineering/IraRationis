// SPDX-License-Identifier: GPL-3.0-or-later
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Compute;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static bool IsIdentityImageCopyShader(ComputeShaderContainer shader)
    {
        var result = Volatile.Read(ref shader.IdentityCopyClassification);
        if (result == 0)
        {
            result = IdentityImageCopyCompiler.Matches(shader.Bytes) ? 1 : -1;
            Interlocked.CompareExchange(ref shader.IdentityCopyClassification, result, 0);
        }

        return result == 1;
    }
}
