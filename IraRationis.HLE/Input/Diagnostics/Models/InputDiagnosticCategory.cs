// /*
//  * @file InputDiagnosticCategory.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Input\Diagnostics\Models\InputDiagnosticCategory.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.HLE.Input.Diagnostics.Models;

internal enum InputDiagnosticCategory
{
    CurrentReading,

    GuestReading,

    GuestButtonsChanged,

    GuestYPressed,

    GuestYReleased,

    HidReading,

    HidButtonsChanged,

    HidYPressed,

    HidYReleased,

    DeviceConnection,

    ReadingRegistration,

    DeviceRegistration,

    DeviceRegistrationFailure,

    DeviceCallbackEnter,

    DeviceCallbackReturn,

    DeviceCallbackSkipped,

    FindDeviceSuccess,

    FindDeviceFailure,

    GuestAPressed,

    GuestAReleased
}
