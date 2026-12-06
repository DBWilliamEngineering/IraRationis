// /*
//  * @file InputDiagnosticNativeMethods.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Input\Diagnostics\InputDiagnosticNativeMethods.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Input.Diagnostics;

internal static partial class InputDiagnosticNativeMethods
{
    [LibraryImport(libraryName: "kernel32.dll")]
    internal static partial uint GetCurrentThreadId();
}
