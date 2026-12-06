// /*
//  * @file DspModule.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Dsp\DspModule.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.HLE.Audio.Dsp.Models;
using IraRationis.HLE.Runtime.Models;

namespace IraRationis.HLE.Audio.Dsp;

public static unsafe class DspModule
{
    private const int InvalidArgument = unchecked((int)0x80070057);

    private const int PointerError = unchecked((int)0x80004003);

    private const int OutOfMemory = unchecked((int)0x8007000E);

    public static HleModule Create()
    {
        return new HleModule(
            Name: "dsp",
            Dlls: ["chad.dll"],
            Exports:
            [
                new HleExport(
                    Name: "XDspConnectWithMaximumStreamLimit",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<void*, uint, uint, uint, uint, DspHandle**, int>)
                    &Connect),
                new HleExport(
                    Name: "XDspDisconnect",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<DspHandle*, int>)&Disconnect),
                new HleExport(
                    Name: "XDspActivate",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<DspHandle*, DspStreamDescription*, DspStatus**,
                        DspStream**, int>)
                    &Activate),
                new HleExport(
                    Name: "XDspDeactivate",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<DspStream*, int>)&Deactivate),
                new HleExport(
                    Name: "XDspSubmitCommand",
                    Address: (nuint)(delegate* unmanaged[Stdcall]<DspStream*, DspCommand*, uint*, int>)&Submit)
            ]);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Connect(
        void* memory,
        uint length,
        uint irSeconds,
        uint maxStreams,
        uint maxChannels,
        DspHandle** output)
    {
        return ConnectCore(
            memory: memory,
            length: length,
            irSeconds: irSeconds,
            maxStreams: maxStreams,
            maxChannels: maxChannels,
            output: output);
    }

    public static int ConnectCore(
        void* memory,
        uint length,
        uint irSeconds,
        uint maxStreams,
        uint maxChannels,
        DspHandle** output)
    {
        if (memory == null
            || length is < 0x10000 or > 0x1F400000
            || irSeconds > 128
            || maxStreams > 256
            || maxChannels > 2)
        {
            return InvalidArgument;
        }

        if (output == null)
        {
            return PointerError;
        }

        *output = null;

        try
        {
            var dsp = (DspHandle*)NativeMemory.AllocZeroed(byteCount: (nuint)sizeof(DspHandle));

            dsp->MaxStreams = maxStreams;

            *output = dsp;

            return 0;
        }
        catch (OutOfMemoryException)
        {
            return OutOfMemory;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Disconnect(
        DspHandle* dsp)
    {
        return DisconnectCore(dsp: dsp);
    }

    public static int DisconnectCore(
        DspHandle* dsp)
    {
        if (dsp == null || Volatile.Read(location: ref dsp->Active) != 0)
        {
            return InvalidArgument;
        }

        NativeMemory.Free(ptr: dsp);

        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Activate(
        DspHandle* dsp,
        DspStreamDescription* description,
        DspStatus** status,
        DspStream** stream)
    {
        return ActivateCore(
            dsp: dsp,
            description: description,
            status: status,
            stream: stream);
    }

    public static int ActivateCore(
        DspHandle* dsp,
        DspStreamDescription* description,
        DspStatus** status,
        DspStream** stream)
    {
        if (status == null || stream == null)
        {
            return PointerError;
        }

        *status = null;

        *stream = null;

        if (dsp == null || description == null)
        {
            return InvalidArgument;
        }

        var value = *description;

        var shape = value.Kind == 1
            ? value.Channels is 1 or 2 && value.Frames is 0x200 or 0x400 && (value.Options & 4) == 0
            : value.Channels == 1 && value.Frames is 0x200 or 0x400 or 0x800;

        if (!shape || ((value.Options & 10) != 0 && value.Channels != 2))
        {
            return InvalidArgument;
        }

        for (;;)
        {
            var active = Volatile.Read(location: ref dsp->Active);

            if (active >= dsp->MaxStreams)
            {
                return OutOfMemory;
            }

            if (Interlocked.CompareExchange(
                    location1: ref dsp->Active,
                    value: active + 1,
                    comparand: active)
                == active)
            {
                break;
            }
        }

        try
        {
            var created = (DspStream*)NativeMemory.AllocZeroed(byteCount: (nuint)sizeof(DspStream));

            created->Owner = dsp;

            created->Frames = value.Frames;

            created->Channels = value.Channels;

            *status = &created->Status;

            *stream = created;

            return 0;
        }
        catch (OutOfMemoryException)
        {
            _ = Interlocked.Decrement(location: ref dsp->Active);

            return OutOfMemory;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Deactivate(
        DspStream* stream)
    {
        return DeactivateCore(stream: stream);
    }

    public static int DeactivateCore(
        DspStream* stream)
    {
        if (stream == null)
        {
            return InvalidArgument;
        }

        _ = Interlocked.Decrement(location: ref stream->Owner->Active);

        NativeMemory.Free(ptr: stream);

        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Submit(
        DspStream* stream,
        DspCommand* command,
        uint* ticket)
    {
        return SubmitCore(
            stream: stream,
            command: command,
            ticket: ticket);
    }

    public static int SubmitCore(
        DspStream* stream,
        DspCommand* command,
        uint* ticket)
    {
        if (stream == null || command == null)
        {
            return InvalidArgument;
        }

        // Preserve upstream's limitation: convolution format is unknown, so reverb returns silence.
        if (command->Output != null)
        {
            NativeMemory.Clear(
                ptr: command->Output,
                byteCount: stream->Frames * stream->Channels * sizeof(float));
        }

        var next = unchecked(stream->Status.Submitted + 1);

        Volatile.Write(
            location: ref stream->Status.Submitted,
            value: next);

        Volatile.Write(
            location: ref stream->Status.Result,
            value: 0);

        Volatile.Write(
            location: ref stream->Status.Completed,
            value: next);

        if (ticket != null)
        {
            *ticket = next;
        }

        return 0;
    }
}
