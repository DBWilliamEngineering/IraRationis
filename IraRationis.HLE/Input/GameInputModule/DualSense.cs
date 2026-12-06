// /*
//  * @file DualSense.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Input\GameInputModule\DualSense.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;
using IraRationis.HLE.Input.Diagnostics;
using IraRationis.HLE.Input.Models;

namespace IraRationis.HLE.Input.GameInputModule;

public static unsafe partial class GameInputModule
{
    internal static readonly bool TraceInput = Environment.GetEnvironmentVariable(variable: "IRX_INPUT_TRACE") == "1";

    internal static readonly InputDiagnosticReport InputDiagnostics = new(enabled: TraceInput);

    private static long _padReads;

    private static readonly int[] GuestButtons = new int[DeviceCount];

    internal static bool SampleInput(
        long value)
    {
        return value <= 8 || (value & (value - 1)) == 0;
    }

    // Standard 64-byte USB report, ID 1. The layout is corroborated by hid-playstation.
    // Reject other transports and report formats rather than interpreting unknown bytes.
    public static bool TryDecodeDualSenseUsb(
        ReadOnlySpan<byte> report,
        out GameInputPadState pad)
    {
        pad = default(GameInputPadState);

        if (report.Length != 64 || report[index: 0] != 1)
        {
            return false;
        }

        var face = report[index: 8];
        var other = report[index: 9];
        var hat = face & 0x0f;

        uint buttons = hat switch
        {
            0 => 64,
            1 => 64 | 512,
            2 => 512,
            3 => 128 | 512,
            4 => 128,
            5 => 128 | 256,
            6 => 256,
            7 => 64 | 256,
            8 => 0,
            var _ => uint.MaxValue
        };

        if (buttons == uint.MaxValue)
        {
            return false;
        }

        if ((face & 0x10) != 0) // Square -> X
        {
            buttons |= 16;
        }

        if ((face & 0x20) != 0) // Cross -> A
        {
            buttons |= 4;
        }

        if ((face & 0x40) != 0) // Circle -> B
        {
            buttons |= 8;
        }

        if ((face & 0x80) != 0) // Triangle -> Y
        {
            buttons |= 32;
        }

        if ((other & 0x01) != 0)
        {
            buttons |= 1024;
        }

        if ((other & 0x02) != 0)
        {
            buttons |= 2048;
        }

        if ((other & 0x10) != 0) // Create -> View
        {
            buttons |= 2;
        }

        if ((other & 0x20) != 0) // Options -> Menu
        {
            buttons |= 1;
        }

        if ((other & 0x40) != 0)
        {
            buttons |= 4096;
        }

        if ((other & 0x80) != 0)
        {
            buttons |= 8192;
        }

        pad = new GameInputPadState(
            Buttons: buttons,
            LeftTrigger: report[index: 5] / 255F,
            RightTrigger: report[index: 6] / 255F,
            LeftX: Axis(value: report[index: 1]),
            LeftY: -Axis(value: report[index: 2]),
            RightX: Axis(value: report[index: 3]),
            RightY: -Axis(value: report[index: 4]));

        return true;
    }

    private static void VerifyDualSense()
    {
        if (sizeof(GameInputRawDevice) != 16 || sizeof(GameInputRawInfo) != 32 || sizeof(GameInputHidCaps) != 64)
        {
            throw new InvalidOperationException(message: "DualSense HID ABI layout mismatch.");
        }

        Span<byte> report = stackalloc byte[64];

        report.Clear();

        report[index: 0] = 1;

        report
            .Slice(
                start: 1,
                length: 4)
            .Fill(value: 128);

        report[index: 8] = 8;

        if (!TryDecodeDualSenseUsb(
                report: report,
                pad: out var neutral)
            || neutral != default)
        {
            throw new InvalidOperationException(message: "DualSense neutral report mismatch.");
        }

        report[index: 8] = 0x88;

        if (!TryDecodeDualSenseUsb(
                report: report,
                pad: out var triangle)
            || triangle.Buttons != 32)
        {
            throw new InvalidOperationException(message: "DualSense Triangle mapping mismatch.");
        }

        report[index: 8] = 1;

        report[index: 9] = 0xf3;

        report[index: 1] = 0;

        report[index: 2] = 0;

        report[index: 3] = 255;

        report[index: 4] = 255;

        report[index: 5] = 255;

        if (!TryDecodeDualSenseUsb(
                report: report,
                pad: out var all)
            || all.Buttons != (64U | 512U | 1024U | 2048U | 1U | 2U | 4096U | 8192U)
            || all.LeftX != -1
            || all.LeftY != 1
            || all.RightX != 1
            || all.RightY != -1
            || all.LeftTrigger != 1)
        {
            throw new InvalidOperationException(message: "DualSense axis/button report mismatch.");
        }

        report[index: 0] = 0x31;

        if (TryDecodeDualSenseUsb(
                report: report,
                pad: out var _)
            || TryDecodeDualSenseUsb(
                report: report[..10],
                pad: out var _))
        {
            throw new InvalidOperationException(message: "DualSense unsupported report accepted.");
        }
    }

    private static float Axis(
        byte value)
    {
        var offset = value - 128;

        // Small fixed dead zone suppresses rest-position jitter; remap remaining range.
        const int deadZone = 8;

        if (Math.Abs(value: offset) <= deadZone)
        {
            return 0;
        }

        return offset < 0
            ? (offset + deadZone) / (128F - deadZone)
            : (offset - deadZone) / (127F - deadZone);
    }

    [LibraryImport(
         libraryName: "user32.dll",
         EntryPoint = "GetRawInputDeviceList",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    internal static partial uint RawList(
        GameInputRawDevice* list,
        ref uint count,
        uint entrySize);

    [LibraryImport(
         libraryName: "user32.dll",
         EntryPoint = "GetRawInputDeviceInfoW",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    internal static partial uint RawInfoQuery(
        nint device,
        uint command,
        void* data,
        ref uint size);

    [LibraryImport(
         libraryName: "kernel32.dll",
         EntryPoint = "CreateFileW",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    internal static partial nint HidOpen(
        char* path,
        uint access,
        uint share,
        nint security,
        uint creation,
        uint flags,
        nint template);

    [LibraryImport(
         libraryName: "kernel32.dll",
         EntryPoint = "ReadFile",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    internal static partial int HidRead(
        nint handle,
        byte* data,
        uint bytes,
        out uint read,
        nint overlapped);

    [LibraryImport(
         libraryName: "kernel32.dll",
         EntryPoint = "CloseHandle"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    internal static partial int HidClose(
        nint handle);

    [LibraryImport(
         libraryName: "hid.dll",
         EntryPoint = "HidD_GetPreparsedData"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    internal static partial byte HidPreparsed(
        nint handle,
        out nint data);

    [LibraryImport(
         libraryName: "hid.dll",
         EntryPoint = "HidD_FreePreparsedData"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    internal static partial byte HidFreePreparsed(
        nint data);

    [LibraryImport(
         libraryName: "hid.dll",
         EntryPoint = "HidP_GetCaps"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    internal static partial int HidGetCaps(
        nint preparsed,
        GameInputHidCaps* caps);
}
