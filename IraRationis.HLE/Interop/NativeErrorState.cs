// /*
//  * @file NativeErrorState.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Interop\NativeErrorState.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;

namespace IraRationis.HLE.Interop;

internal readonly struct NativeErrorState
{
    private NativeErrorState(
        int systemError,
        int pinvokeError)
    {
        SystemError = systemError;
        PInvokeError = pinvokeError;
    }

    internal int SystemError
    {
        get;
    }

    internal int PInvokeError
    {
        get;
    }

    internal static NativeErrorState Capture()
    {
        var systemError = Marshal.GetLastSystemError();
        var pinvokeError = Marshal.GetLastPInvokeError();

        return new NativeErrorState(
            systemError: systemError,
            pinvokeError: pinvokeError);
    }

    internal void Restore()
    {
        Marshal.SetLastPInvokeError(error: PInvokeError);
        Marshal.SetLastSystemError(error: SystemError);
    }
}
