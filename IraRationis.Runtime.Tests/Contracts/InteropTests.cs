// /*
//  * @file InteropTests.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Contracts\InteropTests.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using IraRationis.HLE.Audio.Acp.AcpHalModule;
using IraRationis.HLE.Audio.Apu.XApuModule;
using IraRationis.HLE.Audio.Dsp;
using IraRationis.HLE.Audio.Dsp.Models;
using IraRationis.HLE.Memory.XMemModule;
using IraRationis.HLE.Runtime;
using IraRationis.HLE.Storage;

namespace IraRationis.Runtime.Tests.Contracts;

internal static unsafe class InteropTests
{
    internal static void Run()
    {
        Require(
            condition: XMemModule.AddressRange(flags: 4) == (0UL, uint.MaxValue),
            message: "32-bit address range");

        Require(
            condition: XMemModule.AddressRange(flags: 0) == (1UL << 32, (1UL << 40) - 1),
            message: "Default address range");

        var pointer = XMemModule.AllocateDefaultCore(
            size: 4096,
            attributes: 8UL << 24);

        Require(
            condition: pointer != null,
            message: "Default allocation");

        try
        {
            Require(
                condition: ((nuint)pointer & 255) == 0,
                message: "256-byte alignment");

            new Span<byte>(
                pointer: pointer,
                length: 4096).Fill(value: 0xA5);
        }
        finally
        {
            XMemModule.FreeDefaultCore(
                address: pointer,
                attributes: 8UL << 24);
        }

        TestDsp();

        TestAcpHal();

        TestAcpControl();

        TestXApu();

        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var root = Path.GetFullPath(
            path: Path.Combine(
                path1: Path.GetTempPath(),
                path2: "irx-files-test"));

        FileSystemModule.Mount(
            letter: 'G',
            root: root);

        Require(
            condition: FileSystemModule.Translate(path: @"g:\foo\..\test.dat")
            == Path.Combine(
                path1: root,
                path2: "test.dat"),
            message: "Virtual drive normalization");

        Require(
            condition: FileSystemModule.Translate(path: @"G:\..\test.dat")
            == Path.Combine(
                path1: root,
                path2: "test.dat"),
            message: "Virtual drive parent clamping");

        Require(
            condition: FileSystemModule.Translate(path: @"Z:\other.dat") is null,
            message: "Unmapped drive");
    }

    private static void TestDsp()
    {
        var backing = stackalloc byte[0x10000];
        var dsp = (DspHandle*)null;

        Require(
            condition: DspModule.ConnectCore(
                memory: backing,
                length: 0x10000,
                irSeconds: 24,
                maxStreams: 1,
                maxChannels: 2,
                output: &dsp)
            == 0,
            message: "DSP connect");

        var description = new DspStreamDescription { Kind = 1, Options = 2, Frames = 512, Channels = 2 };
        var status = (DspStatus*)null;
        var stream = (DspStream*)null;

        Require(
            condition: DspModule.ActivateCore(
                dsp: dsp,
                description: &description,
                status: &status,
                stream: &stream)
            == 0,
            message: "DSP activate");

        try
        {
            var samples = stackalloc float[1024];

            new Span<float>(
                pointer: samples,
                length: 1024).Fill(value: 1);

            var command = new DspCommand { Output = samples };
            var ticket = 0U;

            Require(
                condition: DspModule.SubmitCore(
                    stream: stream,
                    command: &command,
                    ticket: &ticket)
                == 0
                && ticket == 1
                && status->Completed == ticket,
                message: "DSP completion");

            foreach (var sample in new ReadOnlySpan<float>(
                         pointer: samples,
                         length: 1024))
            {
                Require(
                    condition: sample == 0,
                    message: "Upstream DSP silent output");
            }
        }
        finally
        {
            Require(
                condition: DspModule.DeactivateCore(stream: stream) == 0,
                message: "DSP deactivate");

            Require(
                condition: DspModule.DisconnectCore(dsp: dsp) == 0,
                message: "DSP disconnect");
        }
    }

    private static void TestAcpHal()
    {
        var registry = new HleRegistry(modules: [AcpHalModule.Create()]);

        nuint Export(
            string name)
        {
            return registry.Lookup(
                    dll: "AcpHal.dll",
                    symbol: name)
                ?? throw new InvalidOperationException(message: $"Missing AcpHal export {name}.");
        }

        var create = (delegate* unmanaged[Stdcall]<uint, uint, int>)Export(name: "ApuCreateHeap");
        var allocate = (delegate* unmanaged[Stdcall]<void**, uint*, uint, uint, uint, int>)Export(name: "ApuAlloc");
        var free = (delegate* unmanaged[Stdcall]<void*, void>)Export(name: "ApuFree");
        var mapHost = (delegate* unmanaged[Stdcall]<void*, uint>)Export(name: "ApuMapVirtualAddress");
        var mapDevice = (delegate* unmanaged[Stdcall]<uint, void*>)Export(name: "ApuMapApuAddress");
        var valid = (delegate* unmanaged[Stdcall]<void*, uint, byte>)Export(name: "ApuIsVirtualAddressValid");
        var allocateContexts = (delegate* unmanaged[Stdcall]<byte*, int>)Export(name: "AcpHalAllocateShapeContexts");
        var releaseContexts = (delegate* unmanaged[Stdcall]<int>)Export(name: "AcpHalReleaseShapeContexts");

        Require(
            condition: create(
                0,
                0)
            == unchecked((int)0x80070057),
            message: "APU invalid heap size");

        Require(
            condition: create(
                0x100000,
                0x10000)
            == 0,
            message: "APU create heap");

        Require(
            condition: create(
                0x100000,
                0)
            == unchecked((int)0x8ACA0001),
            message: "APU duplicate heap");

        var firstAllocation = (void*)null;
        var secondAllocation = (void*)null;
        var c = (void*)null;
        var first = 0U;
        var second = 0U;
        var third = 0U;

        try
        {
            Require(
                condition: allocate(
                    &firstAllocation,
                    &first,
                    0x1000,
                    6,
                    0)
                == unchecked((int)0x80070057)
                && firstAllocation == null
                && first == 0,
                message: "APU invalid alignment");

            Require(
                condition: allocate(
                    &firstAllocation,
                    &first,
                    0x1000,
                    0x1000,
                    1)
                == 0
                && firstAllocation != null,
                message: "APU first allocation");

            Require(
                condition: allocate(
                    &secondAllocation,
                    &second,
                    0x1000,
                    0x1000,
                    0)
                == 0
                && secondAllocation != null,
                message: "APU second allocation");

            Require(
                condition: first != 0
                && second != 0
                && first != second
                && (first & 0xFFF) == 0
                && ((nuint)firstAllocation & 0xFFF) == 0,
                message: "APU non-overlap and alignment");

            Require(
                condition: new ReadOnlySpan<byte>(
                    pointer: firstAllocation,
                    length: 0x1000).IndexOfAnyExcept(value: (byte)0)
                < 0,
                message: "APU zero initialization");

            Require(
                condition: mapHost((byte*)firstAllocation + 0x44) == first + 0x44
                && mapDevice(first + 0x44) == (byte*)firstAllocation + 0x44,
                message: "APU interior bidirectional translation");

            Require(
                condition: valid(
                    firstAllocation,
                    0x1000)
                == 1
                && valid(
                    (byte*)firstAllocation + 1,
                    0x1000)
                == 0
                && valid(
                    null,
                    0)
                == 0,
                message: "APU alignment validation");

            Require(
                condition: mapHost((byte*)firstAllocation + 0xFFF) == first + 0xFFF && mapDevice(0) == null,
                message: "APU range boundary");

            var oldHost = firstAllocation;

            free(firstAllocation);

            firstAllocation = null;

            Require(
                condition: mapHost(oldHost) == 0 && mapDevice(first) == null,
                message: "APU invalidation on free");

            Require(
                condition: allocate(
                    &c,
                    &third,
                    0x800,
                    0x800,
                    1)
                == 0
                && third == first,
                message: "APU free gap reuse");

            free(c);

            c = null;

            free(secondAllocation);

            secondAllocation = null;

            Require(
                condition: allocate(
                    &c,
                    &third,
                    0x2000,
                    0x1000,
                    1)
                == 0
                && third == first,
                message: "APU adjacent gap coalescing");
        }
        finally
        {
            free(firstAllocation);

            free(secondAllocation);

            free(c);
        }

        var description = stackalloc byte[96];

        new Span<byte>(
            pointer: description,
            length: 96).Clear();

        ((uint*)description)[4] = 2; // XMA: two 64-byte context records.

        Require(
            condition: allocateContexts(description) == 0,
            message: "SHAPE context allocation");

        try
        {
            var host = (void*)Unsafe.ReadUnaligned<ulong>(source: description + 24 + 4 * 8);
            var device = Unsafe.ReadUnaligned<uint>(source: description + 72 + 4 * 4);

            Require(
                condition: host != null && device != 0 && mapDevice(device + 127) == (byte*)host + 127,
                message: "SHAPE packed layout");

            Require(
                condition: allocateContexts(description) < 0,
                message: "SHAPE duplicate allocation");

            free(host);

            Require(
                condition: mapDevice(device) == host,
                message: "SHAPE ownership protected until release");
        }
        finally
        {
            Require(
                condition: releaseContexts() == 0,
                message: "SHAPE release");
        }

        var releasedAddress = Unsafe.ReadUnaligned<uint>(source: description + 72 + 4 * 4);

        Require(
            condition: mapDevice(releasedAddress) == null && releaseContexts() < 0,
            message: "SHAPE release invalidates mapping");

        Console.WriteLine(
            value:
            "[audio-probe] AcpHal exports, heap alignment, mapping, gap reuse and SHAPE storage passed (CPU only).");
    }

    private static void TestAcpControl()
    {
        var registry = new HleRegistry(modules: [AcpHalModule.Create()]);

        var create = (delegate* unmanaged[Stdcall]<nint*, int>)Export(name: "AcpHalCreate");
        var allocate = (delegate* unmanaged[Stdcall]<void**, uint*, uint, uint, uint, int>)Export(name: "ApuAlloc");
        var free = (delegate* unmanaged[Stdcall]<void*, void>)Export(name: "ApuFree");
        var acp = (nint)0;
        var notification = (void*)null;
        var address = 0U;

        Require(
            condition: create(null) == unchecked((int)0x80070057),
            message: "ACP null output");

        Require(
            condition: create(&acp) == 0 && acp != 0,
            message: "ACP creation");

        var table = *(nint**)acp;
        var connect = (delegate* unmanaged[Stdcall]<nint, uint, uint, int>)table[0];
        var disconnect = (delegate* unmanaged[Stdcall]<nint, int>)table[1];
        var submit = (delegate* unmanaged[Stdcall]<nint, uint, ulong, uint, void*, uint, int>)table[2];
        var pop = (delegate* unmanaged[Stdcall]<nint, byte*, byte>)table[3];
        var count = (delegate* unmanaged[Stdcall]<nint, uint>)table[4];
        var release = (delegate* unmanaged[Stdcall]<nint, void>)table[5];

        try
        {
            var mask = 0x90U;

            Require(
                condition: submit(
                    acp,
                    2,
                    1,
                    uint.MaxValue,
                    &mask,
                    0)
                < 0,
                message: "ACP disconnected submission");

            Require(
                condition: connect(
                    acp,
                    0,
                    2)
                < 0,
                message: "ACP invalid command capacity");

            Require(
                condition: connect(
                    acp,
                    16,
                    2)
                == 0
                && connect(
                    acp,
                    16,
                    2)
                < 0,
                message: "ACP connect lifecycle");

            Require(
                condition: allocate(
                    &notification,
                    &address,
                    5,
                    4,
                    0)
                == 0,
                message: "ACP notification allocation");

            Require(
                condition: submit(
                    acp,
                    2,
                    1,
                    uint.MaxValue,
                    &mask,
                    address + 4)
                < 0
                && count(acp) == 0,
                message: "ACP notification range rejection");

            Require(
                condition: submit(
                    acp,
                    2,
                    1,
                    uint.MaxValue,
                    &mask,
                    address)
                == 0
                && *(uint*)notification == 1,
                message: "ACP registration notification");

            *(uint*)notification = 0;

            Require(
                condition: submit(
                    acp,
                    5,
                    2,
                    uint.MaxValue,
                    &mask,
                    address)
                == unchecked((int)0x80004001)
                && *(uint*)notification == 0
                && count(acp) == 1,
                message: "ACP unsupported command must not complete");

            Require(
                condition: submit(
                    acp,
                    2,
                    3,
                    uint.MaxValue,
                    &mask,
                    0)
                == 0,
                message: "ACP second registration");

            Require(
                condition: submit(
                    acp,
                    2,
                    4,
                    uint.MaxValue,
                    &mask,
                    0)
                == 0
                && count(acp) == 2,
                message: "ACP bounded queue");

            var message = stackalloc byte[28];

            Require(
                condition: pop(
                    acp,
                    message)
                == 1
                && *(uint*)message == 0x10
                && Unsafe.ReadUnaligned<ulong>(source: message + 16) == 1,
                message: "ACP message ABI and FIFO");

            Require(
                condition: submit(
                    acp,
                    2,
                    5,
                    uint.MaxValue,
                    &mask,
                    0)
                == 0,
                message: "ACP ring wrap");

            Require(
                condition: pop(
                    acp,
                    message)
                == 1
                && Unsafe.ReadUnaligned<ulong>(source: message + 16) == 3,
                message: "ACP second message");

            Require(
                condition: pop(
                    acp,
                    message)
                == 1
                && *(uint*)(message + 4) == 1
                && Unsafe.ReadUnaligned<ulong>(source: message + 16) == 5,
                message: "ACP dropped count");

            Require(
                condition: pop(
                    acp,
                    message)
                == 0,
                message: "ACP empty queue");

            var unregister = 0x10U;

            Require(
                condition: submit(
                    acp,
                    3,
                    6,
                    uint.MaxValue,
                    &unregister,
                    0)
                == 0
                && count(acp) == 0,
                message: "ACP unregister mask");

            Require(
                condition: disconnect(acp) == 0
                && pop(
                    acp,
                    message)
                == 1
                && *(uint*)message == 0x80,
                message: "ACP disconnect message");

            Require(
                condition: disconnect(acp) < 0,
                message: "ACP duplicate disconnect");

            Require(
                condition: connect(
                    acp,
                    1,
                    0)
                == 0
                && disconnect(acp) == 0,
                message: "ACP zero capacity reconnect");
        }
        finally
        {
            free(notification);

            release(acp);
        }

        Console.WriteLine(
            value:
            "[audio-probe] ACP control ABI, lifecycle, bounded FIFO, notification bounds and unsupported command rejection passed.");

        return;

        nuint Export(
            string name)
        {
            return registry.Lookup(
                    dll: "AcpHal.dll",
                    symbol: name)
                ?? throw new InvalidOperationException(message: $"Missing AcpHal export {name}.");
        }
    }

    private static void TestXApu()
    {
        var registry = new HleRegistry(modules: [XApuModule.Create()]);

        var connect = (delegate* unmanaged[Stdcall]<uint*, nint*, nint*, int>)Export(name: "XApuConnect");
        var disconnect = (delegate* unmanaged[Stdcall]<nint, int>)Export(name: "XApuDisconnect");
        var enqueue = (delegate* unmanaged[Stdcall]<nint, byte*, uint*, int>)Export(name: "XApuEnqueueCommand");
        var dequeue = (delegate* unmanaged[Stdcall]<nint, byte*, int>)Export(name: "XApuDequeueResult");
        var count = (delegate* unmanaged[Stdcall]<nint, uint*, uint>)Export(name: "XApuGetResultCount");
        var input = stackalloc uint[6] { 1, 2, 2, 65536, 0, 0 };
        var output = stackalloc nint[2];
        var handle = (nint)0;

        Require(
            condition: connect(
                null,
                output,
                &handle)
            < 0
            && handle == 0,
            message: "XApu null connect");

        input[0] = uint.MaxValue;

        Require(
            condition: connect(
                input,
                output,
                &handle)
            == unchecked((int)0x80004001)
            && handle == 0,
            message: "XApu unsupported processing");

        input[0] = 1;

        Require(
            condition: connect(
                input,
                output,
                &handle)
            == 0
            && handle != 0
            && output[0] != 0,
            message: "XApu connect");

        try
        {
            var memory = (byte*)output[0];

            Require(
                condition: ((nuint)memory & 15) == 0 && memory[0] == 0 && memory[65535] == 0,
                message: "XApu zeroed aligned backing");

            // Synthetic 440 Hz stereo, 20 ms Opus packet generated with FFmpeg/libopus.
            var packet = Convert.FromBase64String(
                s:
                "/LQGWqe14f0LvgB/+QdyhNj0C69bh6dmtpD7sail85yTi1ueGeRgTYRPqYtjhKqkjPtSY0+EOenwjqA8KAaZE8Hu/n/KnGus1EAeaHscF95RABf3LfAPgm/XglZ+p4zh+MLd5oSTnZDV8VmfNi3Y9o7JGpQxKW243UkC7OBBZ1C2zFaXpTO5pTQPCUw0kKlTr418VyfjNJP5pPBhmd7PeddQ5YuJhGRyz4OIgzM7S6hSVdEQ59J64P0Q59IjgxQ5t1eqRLbfL4r+WGH12MBXJflBkV3msKUTYhWG9DaLDBcKUF8sg6v87g4oduJtPaBqdLgT/d2QqeVb03I2Hq5m0z/iTKHpy+AuYKPZ7G2T/Tz4i7haUHF7D5DEiWzewH8hNtL9Uq2k/tVt");

            packet
                .AsSpan()
                .CopyTo(
                    destination: new Span<byte>(
                        pointer: memory,
                        length: packet.Length));

            var command = stackalloc byte[64];
            var result = stackalloc byte[80];

            var commandBytes = new Span<byte>(
                pointer: command,
                length: 64);

            var resultBytes = new Span<byte>(
                pointer: result,
                length: 80);

            var total = 0U;

            Require(
                condition: dequeue(
                    handle,
                    result)
                == unchecked((int)0x8AC81001),
                message: "XApu empty result");

            commandBytes.Clear();

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: commandBytes,
                value: 1);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: commandBytes[4..],
                value: 1);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: commandBytes[8..],
                value: 7);

            BinaryPrimitives.WriteUInt64LittleEndian(
                destination: commandBytes[16..],
                value: 0x1234);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: commandBytes[24..],
                value: 2);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: commandBytes[40..],
                value: 1);

            Require(
                condition: enqueue(
                    handle,
                    command,
                    &total)
                == 0
                && total == 1,
                message: "XApu activate");

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: commandBytes,
                value: 3);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: commandBytes[8..],
                value: 8);

            commandBytes[24..]
                .Clear();

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: commandBytes[28..],
                value: 1);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: commandBytes[36..],
                value: 960);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: commandBytes[40..],
                value: (uint)packet.Length);

            BinaryPrimitives.WriteUInt64LittleEndian(
                destination: commandBytes[44..],
                value: (nuint)memory);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: commandBytes[52..],
                value: 960 * 2 * sizeof(float));

            BinaryPrimitives.WriteUInt64LittleEndian(
                destination: commandBytes[56..],
                value: (nuint)(memory + 4096));

            Require(
                condition: enqueue(
                    handle,
                    command,
                    &total)
                == 0
                && total == 2,
                message: "XApu decode submit");

            Require(
                condition: enqueue(
                    handle,
                    command,
                    &total)
                == unchecked((int)0x8AC81000),
                message: "XApu per-stream queue full");

            Require(
                condition: count(
                    handle,
                    &total)
                == 2
                && total == 0,
                message: "XApu result count");

            Require(
                condition: dequeue(
                    handle,
                    result)
                == 0
                && BinaryPrimitives.ReadInt32LittleEndian(source: resultBytes[44..]) == 0
                && BinaryPrimitives.ReadUInt64LittleEndian(source: resultBytes[16..]) == 0x1234,
                message: "XApu activate result identity");

            Require(
                condition: dequeue(
                    handle,
                    result)
                == 0
                && BinaryPrimitives.ReadInt32LittleEndian(source: resultBytes[44..]) == 0
                && BinaryPrimitives.ReadUInt32LittleEndian(source: resultBytes[48..]) == 960
                && BinaryPrimitives.ReadUInt32LittleEndian(source: resultBytes[52..]) == 7680,
                message: "XApu decoded result shape");

            var energy = 0.0;

            foreach (var sample in new ReadOnlySpan<float>(
                         pointer: memory + 4096,
                         length: 1920))
            {
                Require(
                    condition: float.IsFinite(f: sample),
                    message: "XApu finite PCM");

                energy += sample * sample;
            }

            Require(
                condition: energy > 0.01,
                message: "XApu real non-silent Opus PCM");

            Require(
                condition: count(
                    handle,
                    &total)
                == 0
                && total == 2,
                message: "XApu dequeued total");

            // Actual guest decode commands carry 48 kHz at +0x1C, not 1.0.
            BinaryPrimitives.WriteSingleLittleEndian(
                destination: commandBytes[28..],
                value: 48_000);

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: commandBytes[32..],
                value: 312);

            Require(
                condition: enqueue(
                    handle,
                    command,
                    null)
                == 0
                && dequeue(
                    handle,
                    result)
                == 0
                && BinaryPrimitives.ReadInt32LittleEndian(source: resultBytes[44..]) == 0
                && BinaryPrimitives.ReadUInt32LittleEndian(source: resultBytes[48..]) == 648
                && BinaryPrimitives.ReadUInt32LittleEndian(source: resultBytes[52..]) == 5184,
                message: "XApu guest 48 kHz and per-channel pre-skip");

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: commandBytes[28..],
                value: 44_100);

            Require(
                condition: enqueue(
                    handle,
                    command,
                    null)
                == 0
                && dequeue(
                    handle,
                    result)
                == 0
                && BinaryPrimitives.ReadInt32LittleEndian(source: resultBytes[44..]) == unchecked((int)0x80004001),
                message: "XApu unsupported sample-rate conversion rejected");

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: commandBytes[28..],
                value: 48_000);

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: commandBytes[24..],
                value: 1);

            Require(
                condition: enqueue(
                    handle,
                    command,
                    null)
                == 0
                && dequeue(
                    handle,
                    result)
                == 0
                && BinaryPrimitives.ReadInt32LittleEndian(source: resultBytes[44..]) == unchecked((int)0x80004001),
                message: "XApu unsupported pitch ramp rejected");

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: commandBytes[24..],
                value: 0);

            BinaryPrimitives.WriteUInt64LittleEndian(
                destination: commandBytes[56..],
                value: (nuint)(memory + 65535));

            Require(
                condition: enqueue(
                    handle,
                    command,
                    null)
                == 0
                && dequeue(
                    handle,
                    result)
                == 0
                && BinaryPrimitives.ReadInt32LittleEndian(source: resultBytes[44..]) == unchecked((int)0x80070057),
                message: "XApu out-of-range output rejected");

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: commandBytes,
                value: 5);

            Require(
                condition: enqueue(
                    handle,
                    command,
                    null)
                == 0
                && dequeue(
                    handle,
                    result)
                == 0
                && BinaryPrimitives.ReadInt32LittleEndian(source: resultBytes[44..]) == 0,
                message: "XApu reset");

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: commandBytes,
                value: 2);

            Require(
                condition: enqueue(
                    handle,
                    command,
                    null)
                == 0
                && dequeue(
                    handle,
                    result)
                == 0,
                message: "XApu deactivate");

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: commandBytes,
                value: 3);

            Require(
                condition: enqueue(
                    handle,
                    command,
                    null)
                == 0
                && dequeue(
                    handle,
                    result)
                == 0
                && BinaryPrimitives.ReadInt32LittleEndian(source: resultBytes[44..]) == unchecked((int)0x8AC81003),
                message: "XApu inactive stream");
        }
        finally
        {
            Require(
                condition: disconnect(handle) == 0,
                message: "XApu disconnect");
        }

        Require(
            condition: disconnect(handle) < 0
            && count(
                handle,
                null)
            == 0,
            message: "XApu stale handle rejected");

        Console.WriteLine(
            value:
            "[audio-probe] XApu ABI, bounded results, shared memory, guest 48 kHz, pre-skip and non-silent Opus PCM passed.");

        return;

        nuint Export(
            string name)
        {
            return registry.Lookup(
                    dll: "xapu.dll",
                    symbol: name)
                ?? throw new InvalidOperationException(message: $"Missing XApu export {name}.");
        }
    }

    private static void Require(
        bool condition,
        string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: message);
        }
    }
}
