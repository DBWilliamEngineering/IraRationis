// /*
//  * @file MeshVertexEvidence.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Diagnostics\MeshVertexEvidence.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file MeshVertexEvidence.cs
 * @description Captures the exact shader-derived vertex stream ranges for the observed mesh contract.
 * @author Damon William
 * @date 2026-11-29
 */

using IraRationis.Graphics.Commands;
using IraRationis.Shaders.Mesh;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    private const int MaximumMeshVertexCaptureBytes = 8 * 1024 * 1024;

    private static void WriteMeshRootVertexEvidence(
        TextWriter report,
        RecordedCommandState state,
        string directory,
        ulong address,
        uint maximumReference)
    {
        var header = new byte[MeshVertexStreams.HeaderBytes];

        if (!TryReadGuestMemory(
                address: address,
                destination: header))
        {
            report.WriteLine(value: "[graphics] IRX-MESH-R3: vertex header unreadable.");

            return;
        }

        File.WriteAllBytes(
            path: Path.Combine(
                path1: directory,
                path2: "mesh-root3-header.bin"),
            bytes: header);

        report.WriteLine(
            value: $"[graphics] IRX-MESH-R3: root=0x{address:X}; maxReference={maximumReference}; "
            + $"uvScale={MeshVertexStreams.ReadUvScale(header: header):R}; diagnostic snapshot only.");

        var remaining = MaximumMeshVertexCaptureBytes;
        var captured = 0;
        ulong requiredExtent = MeshVertexStreams.HeaderBytes;

        for (var index = 0; index < MeshVertexStreams.StreamCount; index++)
        {
            if (!MeshVertexStreams.TryReadStream(
                    header: header,
                    stream: index,
                    result: out var stream)
                || !stream.TryGetExtent(
                    maximumReference: maximumReference,
                    end: out var end)
                || end > ulong.MaxValue - address)
            {
                report.WriteLine(value: $"[graphics] IRX-MESH-R3: stream {index} invalid address calculation.");

                continue;
            }

            requiredExtent = Math.Max(
                val1: requiredExtent,
                val2: end);

            var length = end - stream.BaseOffset;

            report.WriteLine(
                value: $"[graphics] IRX-MESH-R3 stream={index}; header=0x{stream.HeaderOffset:X}; "
                + $"format={stream.Format}; stride={stream.Stride}; offset={stream.BaseOffset}; "
                + $"elementBytes={stream.ElementBytes}; bytes={length}.");

            if (length > (ulong)remaining)
            {
                report.WriteLine(value: $"[graphics] IRX-MESH-R3: stream {index} exceeds remaining capture budget.");

                continue;
            }

            // ReadProcessMemory via the existing guarded helper; readability is not ownership or coherence.
            // Do not create a resource or bind a host SRV from this diagnostic extent.
            var data = new byte[(int)length];
            remaining -= data.Length;

            if (!TryReadGuestMemory(
                    address: address + stream.BaseOffset,
                    destination: data))
            {
                report.WriteLine(value: $"[graphics] IRX-MESH-R3: stream {index} unreadable.");

                continue;
            }

            File.WriteAllBytes(
                path: Path.Combine(
                    path1: directory,
                    path2: $"mesh-root3-stream-{index}.bin"),
                bytes: data);

            captured++;
        }

        report.WriteLine(
            value: $"[graphics] IRX-MESH-R3: streamsCaptured={captured}/{MeshVertexStreams.StreamCount}; "
            + $"requiredExtent={requiredExtent}; not a proven allocation extent or GPU writer.");

        ReportRetainedBuffers(
            state: state,
            address: address,
            extent: requiredExtent,
            report: report);
    }
}
