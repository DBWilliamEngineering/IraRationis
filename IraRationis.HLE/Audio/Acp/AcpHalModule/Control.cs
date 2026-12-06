// /*
//  * @file Control.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Acp\AcpHalModule\Control.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.HLE.Audio.Acp.Models;

namespace IraRationis.HLE.Audio.Acp.AcpHalModule;

public static unsafe partial class AcpHalModule
{
    private const int NotImplemented = unchecked((int)0x80004001);

    private const uint RegisterMessages = 2;

    private const uint UnregisterMessages = 3;

    // Known command identifiers; these XMA commands remain unsupported.
    private const uint EnableXmaCommand = 5;

    private const uint EnableXmaBatchCommand = 6;

    private const uint DisableXmaCommand = 7;

    private const uint DisableXmaBatchCommand = 8;

    private const uint AdvanceXmaReadCommand = 18;

    private const int AcpMessageAbiBytes = 28;

    private const int AcpControlTableSlots = 6;

    private const int AcpConnectSlot = 0;

    private const int AcpDisconnectSlot = 1;

    private const int AcpSubmitSlot = 2;

    private const int AcpPopMessageSlot = 3;

    private const int AcpCountMessagesSlot = 4;

    private const int AcpReleaseSlot = 5;

    private const uint AcpNotificationCompleteValue = 1;

    internal const uint CommandCompleted = 0x10;

    private const uint Disconnected = 0x80;

    private const uint MaxMessageCapacity = 1_048_576;

    private static readonly ConcurrentDictionary<nint, AcpHalAcpConnection> Connections = new();

    private static readonly nint AcpTable = CreateAcpTable();

    private static long _reportedUnsupportedCommands;

    private static int _reportedOtherCommand;

    private static int _reportedCreate;

    private static nint CreateAcpTable()
    {
        if (sizeof(AcpHalAcpMessage) != AcpMessageAbiBytes)
        {
            throw new InvalidOperationException(message: "ACP message ABI layout mismatch.");
        }

        // Process-lifetime immutable native table; objects own only one pointer.
        var table = (nint*)NativeMemory.Alloc(
            elementCount: AcpControlTableSlots,
            elementSize: (nuint)sizeof(nint));

        table[AcpConnectSlot] = (nint)(delegate* unmanaged[Stdcall]<nint, uint, uint, int>)&ConnectAcp;

        table[AcpDisconnectSlot] = (nint)(delegate* unmanaged[Stdcall]<nint, int>)&DisconnectAcp;

        table[AcpSubmitSlot]
            = (nint)(delegate* unmanaged[Stdcall]<nint, uint, ulong, uint, void*, uint, int>)&SubmitAcp;

        table[AcpPopMessageSlot] = (nint)(delegate* unmanaged[Stdcall]<nint, AcpHalAcpMessage*, byte>)&PopAcpMessage;

        table[AcpCountMessagesSlot] = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&CountAcpMessages;

        table[AcpReleaseSlot] = (nint)(delegate* unmanaged[Stdcall]<nint, void>)&ReleaseAcp;

        return (nint)table;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int CreateAcp(
        nint* output)
    {
        if (output == null)
        {
            return InvalidArgument;
        }

        *output = 0;

        var memory = (nint)0;

        try
        {
            var state = new AcpHalAcpConnection();

            memory = (nint)NativeMemory.Alloc(byteCount: (nuint)sizeof(nint));

            *(nint*)memory = AcpTable;

            if (!Connections.TryAdd(
                    key: memory,
                    value: state))
            {
                return Failure;
            }

            *output = memory;

            memory = 0;

            if (Interlocked.Exchange(
                    location1: ref _reportedCreate,
                    value: 1)
                == 0)
            {
                Console.Error.WriteLine(
                    value: "[audio] IRX-ACP-R7: ACP control interface created (no audio decoder or mixer).");
            }

            return 0;
        }
        catch (OutOfMemoryException)
        {
            return OutOfMemory;
        }
        finally
        {
            NativeMemory.Free(ptr: (void*)memory);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int ConnectAcp(
        nint self,
        uint commands,
        uint messages)
    {
        if (commands == 0
            || messages > MaxMessageCapacity
            || !Connections.TryGetValue(
                key: self,
                value: out var state))
        {
            return InvalidArgument;
        }

        lock (state.Gate)
        {
            if (state.Released || state.Connected)
            {
                return Failure;
            }

            try
            {
                state.Messages = messages == 0
                    ? []
                    : new AcpHalAcpMessage[(int)messages];
            }
            catch (OutOfMemoryException)
            {
                return OutOfMemory;
            }

            state.Mask = 0;

            state.Dropped = 0;

            state.Head = 0;

            state.Count = 0;

            state.Connected = true;
        }

        Console.Error.WriteLine(
            value:
            $"[audio] ACP connected: commands={commands}, messages={messages} (immediate control commands only).");

        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int DisconnectAcp(
        nint self)
    {
        if (!Connections.TryGetValue(
                key: self,
                value: out var state))
        {
            return InvalidArgument;
        }

        lock (state.Gate)
        {
            if (state.Released || !state.Connected)
            {
                return Failure;
            }

            state.Post(kind: Disconnected);

            state.Connected = false;

            return 0;
        }
    }

    // Caller holds HeapGate until the notification is published. This keeps
    // the entire aligned word within a live allocation and prevents free races.
    private static bool TryGetNotificationWord(
        uint address,
        out uint* word)
    {
        word = null;

        var index = FloorIndex(
            index: ByDevice,
            address: address);

        if (index < 0 || (address & 3) != 0)
        {
            return false;
        }

        var block = ByDevice.GetValueAtIndex(index: index);
        var offset = address - block.Device;

        if (block.Size < sizeof(uint) || offset > block.Size - sizeof(uint))
        {
            return false;
        }

        word = (uint*)(block.Host + offset);

        return true;
    }

    private static void ReportUnsupportedCommand(
        uint command,
        uint frame)
    {
        var first = command < sizeof(long) * 8
            ? (Interlocked.Or(
                    location1: ref _reportedUnsupportedCommands,
                    value: 1L << (int)command)
                & (1L << (int)command))
            == 0
            : Interlocked.Exchange(
                location1: ref _reportedOtherCommand,
                value: 1)
            == 0;

        if (first)
        {
            var operation = command switch
            {
                EnableXmaCommand => "EnableXma",
                EnableXmaBatchCommand => "EnableXmaBatch",
                DisableXmaCommand => "DisableXma",
                DisableXmaBatchCommand => "DisableXmaBatch",
                AdvanceXmaReadCommand => "AdvanceXmaRead",
                var _ => "Unknown"
            };

            Console.Error.WriteLine(
                value:
                $"[audio] ACP command {command} ({operation}, frame={frame}) not implemented; no completion or notification published.");
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int SubmitAcp(
        nint self,
        uint command,
        ulong id,
        uint frame,
        void* data,
        uint notification)
    {
        if (!Connections.TryGetValue(
                key: self,
                value: out var state))
        {
            return InvalidArgument;
        }

        lock (state.Gate)
        {
            if (state.Released || !state.Connected)
            {
                return Failure;
            }

            // Do not claim DSP, XMA or flowgraph execution. Only message
            // registration has real execution semantics in this revision.
            if (command is not (RegisterMessages or UnregisterMessages))
            {
                ReportUnsupportedCommand(
                    command: command,
                    frame: frame);

                return NotImplemented;
            }

            if (data == null)
            {
                return InvalidArgument;
            }

            var mask = Unsafe.ReadUnaligned<uint>(source: data);

            if (notification == 0)
            {
                CompleteRegistration(
                    state: state,
                    command: command,
                    id: id,
                    mask: mask);

                return 0;
            }

            lock (HeapGate)
            {
                if (!TryGetNotificationWord(
                        address: notification,
                        word: out var word))
                {
                    return InvalidArgument;
                }

                CompleteRegistration(
                    state: state,
                    command: command,
                    id: id,
                    mask: mask);

                Volatile.Write(
                    location: ref *word,
                    value: AcpNotificationCompleteValue);

                return 0;
            }
        }
    }

    private static void CompleteRegistration(
        AcpHalAcpConnection state,
        uint command,
        ulong id,
        uint mask)
    {
        state.Mask = command == RegisterMessages
            ? state.Mask | mask
            : state.Mask & ~mask;

        if (id != 0)
        {
            state.Post(
                kind: CommandCompleted,
                command: command,
                id: id);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static byte PopAcpMessage(
        nint self,
        AcpHalAcpMessage* output)
    {
        if (!Connections.TryGetValue(
                key: self,
                value: out var state))
        {
            return 0;
        }

        lock (state.Gate)
        {
            if (state.Released || state.Count == 0)
            {
                return 0;
            }

            if (output != null)
            {
                Unsafe.WriteUnaligned(
                    destination: output,
                    value: state.Messages[state.Head]);
            }

            state.Head++;

            if (state.Head == state.Messages.Length)
            {
                state.Head = 0;
            }

            state.Count--;

            return 1;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint CountAcpMessages(
        nint self)
    {
        if (!Connections.TryGetValue(
                key: self,
                value: out var state))
        {
            return 0;
        }

        lock (state.Gate)
        {
            return state.Released
                ? 0
                : (uint)state.Count;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void ReleaseAcp(
        nint self)
    {
        if (!Connections.TryRemove(
                key: self,
                value: out var state))
        {
            return;
        }

        lock (state.Gate)
        {
            state.Released = true;

            state.Connected = false;

            state.Messages = [];

            state.Count = 0;

            NativeMemory.Free(ptr: (void*)self);
        }
    }
}
