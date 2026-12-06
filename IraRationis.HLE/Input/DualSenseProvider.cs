// /*
//  * @file DualSenseProvider.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Input\DualSenseProvider.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;
using IraRationis.HLE.Input.Diagnostics.Models;
using IraRationis.HLE.Input.Models;
using GameInput = IraRationis.HLE.Input.GameInputModule.GameInputModule;

namespace IraRationis.HLE.Input;

internal sealed unsafe class DualSenseProvider
{
    private DualSenseReadingState? _latest;

    private int _reports;

    public DualSenseProvider()
    {
        var thread = new Thread(start: Run) { IsBackground = true, Name = "irx DualSense HID" };

        thread.Start();
    }

    public GameInputPadState? Current
    {
        get
        {
            return Volatile.Read(location: ref _latest)
                ?.Pad;
        }
    }

    private void Run()
    {
        for (;;)
        {
            try
            {
                ReadDevice();
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine(value: $"[input] IRX-R30-HID: reader error: {exception.Message}");
            }
            finally
            {
                if (Interlocked.Exchange(
                        location1: ref _latest,
                        value: null) is not null)
                {
                    Console.WriteLine(value: "[input] IRX-R30-HID: disconnected");
                }
            }

            Thread.Sleep(millisecondsTimeout: 1000);
        }
    }

    private void ReadDevice()
    {
        var path = FindDualSensePath();

        if (path is null)
        {
            return;
        }

        // A blocking read is isolated on this background thread. No guest thread or hub lock waits on HID.
        fixed (char* name = path)
        {
            var handle = GameInput.HidOpen(
                path: name,
                access: 0x80000000,
                share: 3,
                security: 0,
                creation: 3,
                flags: 0,
                template: 0);

            if (handle == -1)
            {
                if (GameInput.TraceInput && GameInput.SampleInput(value: Interlocked.Increment(location: ref _reports)))
                {
                    Console.Error.WriteLine(
                        value: $"[input] IRX-R30-HID: open failed ({Marshal.GetLastPInvokeError()})");
                }

                return;
            }

            try
            {
                if (!IsUsbReport(handle: handle))
                {
                    if (GameInput.TraceInput
                        && GameInput.SampleInput(value: Interlocked.Increment(location: ref _reports)))
                    {
                        Console.Error.WriteLine(
                            value: "[input] IRX-R30-HID: unsupported report length; wired USB only");
                    }

                    return;
                }

                Console.WriteLine(value: "[input] IRX-R30-HID: Sony DualSense USB opened (054C:0CE6)");

                Span<byte> report = stackalloc byte[64];

                var previous = uint.MaxValue;

                fixed (byte* data = report)
                {
                    while (GameInput.HidRead(
                               handle: handle,
                               data: data,
                               bytes: 64,
                               read: out var bytes,
                               overlapped: 0)
                           != 0)
                    {
                        if (bytes != 64
                            || !GameInput.TryDecodeDualSenseUsb(
                                report: report,
                                pad: out var pad))
                        {
                            Console.Error.WriteLine(
                                value:
                                $"[input] IRX-R30-HID: unsupported report bytes={bytes}; id=0x{report[index: 0]:X2}");

                            return;
                        }

                        var latest = Volatile.Read(location: ref _latest);

                        if (latest is null || latest.Pad != pad)
                        {
                            Volatile.Write(
                                location: ref _latest,
                                value: new DualSenseReadingState(Pad: pad));
                        }

                        if (GameInput.TraceInput && previous != pad.Buttons)
                        {
                            ReportButtons(
                                previousButtons: previous,
                                currentButtons: pad.Buttons);
                        }

                        previous = pad.Buttons;
                    }
                }

                if (GameInput.TraceInput)
                {
                    Console.WriteLine(value: $"[input] IRX-R30-HID: read ended ({Marshal.GetLastPInvokeError()})");
                }
            }
            finally
            {
                _ = GameInput.HidClose(handle: handle);
            }
        }
    }

    private static void ReportButtons(
        uint previousButtons,
        uint currentButtons)
    {
        var category = InputDiagnosticCategory.HidButtonsChanged;

        if (previousButtons == uint.MaxValue)
        {
            category = InputDiagnosticCategory.HidReading;
        }
        else if (((previousButtons ^ currentButtons) & 32) != 0)
        {
            category = (currentButtons & 32) != 0
                ? InputDiagnosticCategory.HidYPressed
                : InputDiagnosticCategory.HidYReleased;
        }

        GameInput.InputDiagnostics.Write(
            category: category,
            state: currentButtons,
            describe: static buttons => $"buttons=0x{buttons:X8}; Y={(buttons & 32) != 0}");
    }

    private static string? FindDualSensePath()
    {
        uint count = 0;

        var entrySize = (uint)sizeof(GameInputRawDevice);

        if (GameInput.RawList(
                list: null,
                count: ref count,
                entrySize: entrySize)
            == uint.MaxValue
            || count is 0 or > 4096)
        {
            return null;
        }

        var devices = new GameInputRawDevice[count];

        fixed (GameInputRawDevice* entries = devices)
        {
            var found = GameInput.RawList(
                list: entries,
                count: ref count,
                entrySize: entrySize);

            if (found == uint.MaxValue || found > devices.Length)
            {
                return null;
            }

            for (var index = 0; index < found; index++)
            {
                if (entries[index].Type != 2)
                {
                    continue;
                }

                var info = new GameInputRawInfo { Size = (uint)sizeof(GameInputRawInfo) };
                var bytes = info.Size;

                if (GameInput.RawInfoQuery(
                        device: entries[index].Handle,
                        command: 0x2000000B,
                        data: &info,
                        size: ref bytes)
                    == uint.MaxValue
                    || info.Type != 2
                    || info.Vendor != 0x054C
                    || info.Product != 0x0CE6
                    || info.UsagePage != 1
                    || info.Usage is not (4 or 5))
                {
                    continue;
                }

                uint chars = 0;

                if (GameInput.RawInfoQuery(
                        device: entries[index].Handle,
                        command: 0x20000007,
                        data: null,
                        size: ref chars)
                    == uint.MaxValue
                    || chars is 0 or > 4096)
                {
                    continue;
                }

                var name = new char[chars + 1];

                fixed (char* buffer = name)
                {
                    if (GameInput.RawInfoQuery(
                            device: entries[index].Handle,
                            command: 0x20000007,
                            data: buffer,
                            size: ref chars)
                        == uint.MaxValue)
                    {
                        continue;
                    }

                    var end = Array.IndexOf(
                        array: name,
                        value: '\0');

                    if (end > 0)
                    {
                        return new string(
                            value: name,
                            startIndex: 0,
                            length: end);
                    }
                }
            }
        }

        return null;
    }

    private static bool IsUsbReport(
        nint handle)
    {
        if (GameInput.HidPreparsed(
                handle: handle,
                data: out var data)
            == 0
            || data == 0)
        {
            return false;
        }

        try
        {
            // HIDP_CAPS is 64 bytes; its first four USHORT fields are usage, usage page, input and output sizes.
            GameInputHidCaps caps = default;

            return GameInput.HidGetCaps(
                    preparsed: data,
                    caps: &caps)
                == 0x00110000
                && caps.InputReportBytes == 64
                && caps.UsagePage == 1
                && caps.Usage is 4 or 5;
        }
        finally
        {
            _ = GameInput.HidFreePreparsed(data: data);
        }
    }
}
