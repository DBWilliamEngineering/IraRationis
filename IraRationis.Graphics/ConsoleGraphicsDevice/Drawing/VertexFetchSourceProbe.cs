// /*
//  * @file VertexFetchSourceProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\VertexFetchSourceProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Buffers;
using System.Buffers.Binary;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Shaders.VertexFetch;
using IraRationis.Shaders.VertexFetch.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int MaximumShaderHeaderBytes = 4096;

    private const int MaximumGuestSourceBytes = 16 * 1024 * 1024;

    private static readonly bool VerifyGuestVertexSource =
        Environment.GetEnvironmentVariable(variable: "IRX_VERIFY_GUEST_SOURCE") == "1";

    // Only on the first blocked draw, with a recognized shader pair. A CPU-readable
    // virtual range is not a GPU mapping, ownership guarantee or submission-time snapshot.
    private static void InspectGuestSource(
        VertexFetchShaderPair pair,
        RecordedCommandState state,
        VertexFetchDrawRange draw,
        TextWriter report)
    {
        if (!VerifyGuestVertexSource)
        {
            return;
        }

        if (draw.Indexed
            || draw.Count == 0
            || draw.Instances == 0
            || draw.BaseVertex != 0
            || state.Graphics.Tables.Count != 0
            || state.Graphics.Constants.Count != 0
            || state.Graphics.Views.Count != 1
            || !state.Graphics.Views.TryGetValue(
                key: 0,
                value: out var view)
            || view.Kind != 1
            || view.Address == 0
            || (view.Address & 3UL) != 0)
        {
            report.WriteLine(value: "[graphics] IRX-GFX-SOURCE-R12: refused unsupported draw or root binding.");

            return;
        }

        if (!TryReadShaderHeaderLength(
                pair: pair,
                length: out var headerLength))
        {
            report.WriteLine(value: "[graphics] IRX-GFX-SOURCE-R12: refused unsupported header range.");

            return;
        }

        report.WriteLine(
            value: $"[graphics] IRX-GFX-SOURCE-R12: address=0x{view.Address:X}, "
            + $"first={draw.First}, count={draw.Count}, instances={draw.Instances}, "
            + $"priorBoundaries={state.MemoryBoundaries.Count} (recording-time only).");

        Span<byte> header = stackalloc byte[headerLength];

        if (!TryReadGuestMemory(
                address: view.Address,
                destination: header))
        {
            report.WriteLine(value: "[graphics] R12 source header is not fully CPU-readable.");

            return;
        }

        WriteShaderHeaderField(
            report: report,
            name: "position",
            field: pair.Position,
            header: header);

        WriteShaderHeaderField(
            report: report,
            name: "attribute",
            field: pair.Attribute,
            header: header);

        if (!Rdna2VertexFetchCompiler.TryGetReadExtent(
                pair: pair,
                header: header,
                firstVertex: draw.First,
                vertexCount: draw.Count,
                maximumBytes: MaximumGuestSourceBytes,
                bytes: out var extent)
            || extent < (ulong)headerLength
            || extent > MaximumGuestSourceBytes
            || extent > ulong.MaxValue - view.Address)
        {
            report.WriteLine(value: $"[graphics] R12 source extent refused (budget={MaximumGuestSourceBytes} bytes).");

            return;
        }

        ReportRetainedBuffers(
            state: state,
            address: view.Address,
            extent: extent,
            report: report);

        // No guest content is logged or written to disk. Rent only the bounded prefix
        // required by the recognized shader; a later execution path must resolve it again.
        var length = checked((int)extent);
        var rented = ArrayPool<byte>.Shared.Rent(minimumLength: length);

        try
        {
            var source = rented.AsSpan(
                start: 0,
                length: length);

            if (!TryReadGuestMemory(
                    address: view.Address,
                    destination: source))
            {
                report.WriteLine(value: $"[graphics] R12 source range not fully CPU-readable: bytes={length}.");

                return;
            }

            // Detect header drift between the extent calculation and the source copy.
            // This does not detect concurrent changes to the payload or an ABA remap.
            if (!source[..headerLength]
                    .SequenceEqual(other: header))
            {
                report.WriteLine(value: "[graphics] R12 source header changed while reading; snapshot refused.");

                return;
            }

            report.WriteLine(
                value: $"[graphics] IRX-GFX-SOURCE-R12: PASS CPU-readable source extent={length}; "
                + "headers matched; GPU coherence and submission-time ownership unverified.");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(
                array: rented,
                clearArray: true);
        }
    }

    private static bool TryReadShaderHeaderLength(
        VertexFetchShaderPair pair,
        out int length)
    {
        length = 0;

        var end = Math.Max(
                val1: (ulong)pair.Position.HeaderOffset,
                val2: pair.Attribute.HeaderOffset)
            + sizeof(uint);

        if (end > MaximumShaderHeaderBytes
            || (pair.Position.HeaderOffset & 3U) != 0
            || (pair.Attribute.HeaderOffset & 3U) != 0)
        {
            return false;
        }

        length = (int)end;

        return true;
    }

    private static bool TryReadGuestMemory(
        ulong address,
        Span<byte> destination)
    {
        if (address == 0 || destination.IsEmpty || (ulong)destination.Length > ulong.MaxValue - address)
        {
            return false;
        }

        fixed (byte* target = destination)
        {
            nuint transferred = 0;

            var count = (nuint)destination.Length;

            return ReadProcessMemory(
                    process: -1,
                    address: (void*)(nuint)address,
                    buffer: target,
                    size: count,
                    transferred: &transferred)
                != 0
                && transferred == count;
        }
    }

    private static void WriteShaderHeaderField(
        TextWriter report,
        string name,
        VertexFetchField field,
        ReadOnlySpan<byte> header)
    {
        var packed = BinaryPrimitives.ReadUInt32LittleEndian(source: header[(int)field.HeaderOffset..]);
        var components = packed & 15U;
        var stride = (packed >> 3) & 60U;
        var offset = (packed >> 7) & 0x01fffffcU;

        report.WriteLine(
            value: $"[graphics] R12 {name}: components={components}, expected={field.Components}, "
            + $"stride={stride}, baseOffset={offset}, active={components == field.Components}.");
    }

    private static void ReportRetainedBuffers(
        RecordedCommandState state,
        ulong address,
        ulong extent,
        TextWriter report)
    {
        var matches = 0;
        var materialized = 0;

        foreach (var value in state.Owned)
        {
            if (!IsResource(value: value))
            {
                continue;
            }

            // The command state owns a reference for the lifetime of this inspection.
            var resource = (ResourceObject*)value;

            if (resource->Description.Dimension != 1 || resource->Address == 0 || address < resource->Address)
            {
                continue;
            }

            var offset = address - resource->Address;

            if (offset > resource->Description.Width || extent > resource->Description.Width - offset)
            {
                continue;
            }

            matches++;

            if (resource->HostResource != 0)
            {
                materialized++;
            }
        }

        report.WriteLine(
            value: $"[graphics] R12 retained covering buffers={matches}, hostMaterialized={materialized}; "
            + "not a global allocation lookup or coherence proof.");
    }

    private static void VerifySourcePlanning()
    {
        var pair = new VertexFetchShaderPair(
            VertexSource: string.Empty,
            PixelSource: string.Empty,
            Register: 0,
            Space: 3,
            Position: new VertexFetchField(
                HeaderOffset: 0,
                Components: 3),
            Attribute: new VertexFetchField(
                HeaderOffset: 12,
                Components: 4));

        var invalid = pair with
        {
            Attribute = new VertexFetchField(
                HeaderOffset: uint.MaxValue,
                Components: 4)
        };

        if (!TryReadShaderHeaderLength(
                pair: pair,
                length: out var length)
            || length != 16
            || TryReadShaderHeaderLength(
                pair: invalid,
                length: out var _)
            || TryReadGuestMemory(
                address: 0,
                destination: Span<byte>.Empty))
        {
            throw new InvalidOperationException(message: "R12 header bounds regression failed.");
        }

        Span<byte> source = stackalloc byte[128];

        source.Clear();

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: source,
            value: (32U << 7) | (12U << 3) | 3U);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: source[12..],
            value: (80U << 7) | (16U << 3) | 4U);

        if (!Rdna2VertexFetchCompiler.TryGetReadExtent(
                pair: pair,
                header: source[..length],
                firstVertex: 0,
                vertexCount: 3,
                maximumBytes: MaximumGuestSourceBytes,
                bytes: out var extent)
            || extent != 128)
        {
            throw new InvalidOperationException(message: "R12 extent regression failed.");
        }

        if (OperatingSystem.IsWindows())
        {
            Span<byte> copy = stackalloc byte[128];

            fixed (byte* pointer = source)
            {
                if (!TryReadGuestMemory(
                        address: (nuint)pointer,
                        destination: copy)
                    || !copy.SequenceEqual(other: source))
                {
                    throw new InvalidOperationException(message: "R12 CPU source copy regression failed.");
                }
            }
        }

        Console.WriteLine(value: "[graphics-probe] R12 vertex source planning and bounds passed (CPU only).");
    }
}
