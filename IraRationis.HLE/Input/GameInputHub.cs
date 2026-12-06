// /*
//  * @file GameInputHub.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Input\GameInputHub.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;
using IraRationis.HLE.Input.Diagnostics.Models;
using IraRationis.HLE.Input.Models;
using GameInput = IraRationis.HLE.Input.GameInputModule.GameInputModule;

namespace IraRationis.HLE.Input;

internal sealed unsafe class GameInputHub
{
    public readonly nint[] Devices = new nint[GameInput.DeviceCount];

    public readonly object Gate = new();

    public readonly nint Object;

    public readonly List<GameInputNotification> Pending = [];

    public readonly nint ReadingTable;

    public readonly List<GameInputRegistration> Registrations = [];

    public readonly List<(ulong Token, int Thread)> Running = [];

    public readonly GameInputSlot[] Slots = Enumerable
        .Range(
            start: 0,
            count: GameInput.DeviceCount)
        .Select(selector: _ => new GameInputSlot())
        .ToArray();

    private readonly DualSenseProvider? _dualSense;

    private readonly long[] _retryAt = new long[4];

    private bool _usingDualSense;

    public GameInputHub()
    {
        var inputTable = GameInput.CreateInputTable();
        var deviceTable = GameInput.CreateDeviceTable();

        ReadingTable = GameInput.CreateReadingTable();

        var input = (nint*)NativeMemory.Alloc(byteCount: (nuint)sizeof(nint));

        *input = inputTable;

        Object = (nint)input;

        for (var index = 0; index < GameInput.DeviceCount; index++)
        {
            var device = (GameInputDevice*)NativeMemory.AllocZeroed(byteCount: (nuint)sizeof(GameInputDevice));

            device->Table = deviceTable;

            device->Index = index;

            device->Info.Size = (uint)sizeof(GameInputDeviceInfo);

            device->Info.SupportedInput = GameInput.Kind(index: index);

            device->Info.RumbleMotors = index < 4
                ? 3U
                : 0U;

            "victory"u8.CopyTo(
                destination: new Span<byte>(
                    pointer: device->Info.Id,
                    length: 32));

            device->Info.Id[31] = (byte)(index + 1);

            new ReadOnlySpan<byte>(
                pointer: device->Info.Id,
                length: 32).CopyTo(
                destination: new Span<byte>(
                    pointer: device->Info.RootId,
                    length: 32));

            Devices[index] = (nint)device;
        }

        if (Environment.GetEnvironmentVariable(variable: "IRX_INPUT_DUALSENSE") != "0")
        {
            _dualSense = new DualSenseProvider();
        }

        Poll();

        var thread = new Thread(start: PollLoop) { IsBackground = true, Name = "irx input poll" };

        thread.Start();
    }

    private void PollLoop()
    {
        for (;;)
        {
            Thread.Sleep(millisecondsTimeout: 8);

            try
            {
                Poll();
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine(value: $"[input] Poll failed: {exception.Message}");

                Thread.Sleep(millisecondsTimeout: 1000);
            }
        }
    }

    private void Poll()
    {
        var pads = new GameInputPadState?[4];
        var now = Environment.TickCount64;

        for (var index = 0; index < pads.Length; index++)
        {
            if (now < _retryAt[index])
            {
                continue;
            }

            if (GameInput.XInputGetState(
                    index: (uint)index,
                    state: out var state)
                == 0)
            {
                pads[index] = GameInput.ConvertPad(
                    buttons: state.Buttons,
                    leftTrigger: state.LeftTrigger,
                    rightTrigger: state.RightTrigger,
                    leftX: state.LeftX,
                    leftY: state.LeftY,
                    rightX: state.RightX,
                    rightY: state.RightY);
            }
            else
            {
                _retryAt[index] = now + 1000;
            }
        }

        var keys = GameInput.ReadKeys();

        // Prefer existing XInput devices to avoid duplicate events from a virtual controller.
        var dualSense = pads.Any(predicate: pad => pad.HasValue)
            ? null
            : _dualSense?.Current;

        List<GameInputNotification> events;

        lock (Gate)
        {
            events = new List<GameInputNotification>(collection: Pending);

            Pending.Clear();

            var timestamp = GameInput.Now();

            for (var index = 0; index < pads.Length; index++)
            {
                Update(
                    index: index,
                    connected: pads[index].HasValue,
                    pad: pads[index],
                    keys: [],
                    timestamp: timestamp,
                    events: events);
            }

            // Keep the same virtual controller identity when moving from keyboard to native HID.
            var useFallback = !pads.Any(predicate: pad => pad.HasValue);

            if (_usingDualSense != dualSense.HasValue)
            {
                _usingDualSense = dualSense.HasValue;

                Console.WriteLine(
                    value:
                    $"[input] IRX-R30-ROUTE: slot={GameInput.Fallback}; source={(_usingDualSense ? "DualSense USB" : "keyboard/XInput")}");
            }

            Update(
                index: GameInput.Fallback,
                connected: useFallback,
                pad: useFallback
                    ? dualSense ?? GameInput.FallbackPad(keys: keys)
                    : null,
                keys: [],
                timestamp: timestamp,
                events: events);

            Update(
                index: GameInput.Keyboard,
                connected: true,
                pad: null,
                keys: keys,
                timestamp: timestamp,
                events: events);
        }

        Deliver(events: events);
    }

    private void Update(
        int index,
        bool connected,
        GameInputPadState? pad,
        GameInputKeyState[] keys,
        ulong timestamp,
        List<GameInputNotification> events)
    {
        var slot = Slots[index];
        var previous = slot.Connected;

        slot.Connected = connected;

        var last = slot.History.Count == 0
            ? null
            : slot.History[^1];

        if (connected
            && (!previous
                || last is null
                || last.Pad != pad
                || !last
                    .Keys.AsSpan()
                    .SequenceEqual(other: keys)))
        {
            slot.History.Add(
                item: new GameInputSnapshot(
                    Index: index,
                    Sequence: ++slot.Sequence,
                    Timestamp: timestamp,
                    Pad: pad,
                    Keys: keys));

            if (slot.History.Count > GameInput.HistoryLimit)
            {
                slot.History.RemoveAt(index: 0);
            }
        }

        if (previous == connected)
        {
            return;
        }

        if (GameInput.TraceInput)
        {
            GameInput.InputDiagnostics.Write(
                category: InputDiagnosticCategory.DeviceConnection,
                state: (Slot: index, Connected: connected, Timestamp: timestamp),
                describe: static connection => $"slot={connection.Slot}; connected={connection.Connected}; "
                    + $"inputTimestamp={connection.Timestamp}");
        }

        foreach (var registration in Registrations)
        {
            if (Matches(
                    registration: registration,
                    index: index)
                && (registration.Status & GameInput.Connected) != 0)
            {
                events.Add(
                    item: new GameInputNotification(
                        Registration: registration,
                        Index: index,
                        Timestamp: timestamp,
                        Current: connected
                            ? GameInput.Connected
                            : 0,
                        Previous: previous
                            ? GameInput.Connected
                            : 0));
            }
        }
    }

    public bool Matches(
        GameInputRegistration registration,
        int index)
    {
        return (registration.Kind & GameInput.Kind(index: index)) != 0
            && (registration.Device == 0 || registration.Device == Devices[index]);
    }

    public void Deliver(
        IEnumerable<GameInputNotification> events)
    {
        var thread = Environment.CurrentManagedThreadId;

        foreach (var notification in events)
        {
            var registration = notification.Registration;

            lock (Gate)
            {
                if (!Registrations.Any(predicate: value => value.Token == registration.Token))
                {
                    ReportCallback(
                        category: InputDiagnosticCategory.DeviceCallbackSkipped,
                        notification: notification);

                    continue;
                }

                Running.Add(item: (registration.Token, thread));
            }

            try
            {
                var callback =
                    (delegate* unmanaged[Stdcall]<ulong, nint, nint, ulong, uint, uint, void>)registration.Callback;

                ReportCallback(
                    category: InputDiagnosticCategory.DeviceCallbackEnter,
                    notification: notification);

                callback(
                    registration.Token,
                    registration.Context,
                    Devices[notification.Index],
                    notification.Timestamp,
                    notification.Current,
                    notification.Previous);

                ReportCallback(
                    category: InputDiagnosticCategory.DeviceCallbackReturn,
                    notification: notification);
            }
            finally
            {
                lock (Gate)
                {
                    Running.Remove(item: (registration.Token, thread));

                    Monitor.PulseAll(obj: Gate);
                }
            }
        }
    }

    private void ReportCallback(
        InputDiagnosticCategory category,
        GameInputNotification notification)
    {
        if (GameInput.TraceInput)
        {
            GameInput.InputDiagnostics.Write(
                category: category,
                state: (Notification: notification, Device: Devices[notification.Index]),
                describe: static delivery => $"token={delivery.Notification.Registration.Token}; "
                    + $"callback=0x{delivery.Notification.Registration.Callback:X}; "
                    + $"context=0x{delivery.Notification.Registration.Context:X}; "
                    + $"slot={delivery.Notification.Index}; device=0x{delivery.Device:X}; "
                    + $"inputTimestamp={delivery.Notification.Timestamp}; "
                    + $"status=0x{delivery.Notification.Current:X}; previousStatus=0x{delivery.Notification.Previous:X}");
        }
    }

    public void Forget(
        ulong token)
    {
        Registrations.RemoveAll(match: value => value.Token == token);

        Pending.RemoveAll(match: value => value.Registration.Token == token);
    }
}
