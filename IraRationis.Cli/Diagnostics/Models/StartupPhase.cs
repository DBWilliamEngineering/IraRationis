// /*
//  * @file StartupPhase.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Diagnostics\Models\StartupPhase.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

namespace IraRationis.Cli.Diagnostics.Models;

internal enum StartupPhase
{
    Preparing,

    ImageLoaded,

    DependenciesMapped,

    ImportsBound,

    BindOnlyComplete,

    EnteringNative,

    NativeReturned
}
