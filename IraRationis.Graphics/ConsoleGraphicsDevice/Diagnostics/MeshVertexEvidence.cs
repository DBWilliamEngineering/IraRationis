/*
 * @file MeshVertexEvidence.cs
 * @description Captures the exact shader-derived vertex stream ranges for the observed mesh contract.
 * @author Damon William
 * @date 2026-11-29
 */

using IraRationis.Graphics.Commands;
using IraRationis.Shaders.Mesh;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int MaximumMeshVertexCaptureBytes = 8 * 1024 * 1024;

    private static void WriteMeshRootVertexEvidence(TextWriter report, RecordedCommandState state, string directory,
        ulong address, uint maximumReference)
    {
        var header = new byte[MeshVertexStreams.HeaderBytes];

        if (!TryReadGuestMemory(address, header))
        {
            report.WriteLine("[graphics] IRX-MESH-R3: vertex header unreadable.");

            return;
        }

        File.WriteAllBytes(Path.Combine(directory, "mesh-root3-header.bin"), header);
        report.WriteLine($"[graphics] IRX-MESH-R3: root=0x{address:X}; maxReference={maximumReference}; " +
                         $"uvScale={MeshVertexStreams.ReadUvScale(header):R}; diagnostic snapshot only.");

        var remaining = MaximumMeshVertexCaptureBytes;
        var captured = 0;
        ulong requiredExtent = MeshVertexStreams.HeaderBytes;

        for (var index = 0; index < MeshVertexStreams.StreamCount; index++)
        {
            if (!MeshVertexStreams.TryReadStream(header, index, out var stream) ||
                !stream.TryGetExtent(maximumReference, out var end) || end > ulong.MaxValue - address)
            {
                report.WriteLine($"[graphics] IRX-MESH-R3: stream {index} invalid address calculation.");

                continue;
            }

            requiredExtent = Math.Max(requiredExtent, end);
            var length = end - stream.BaseOffset;
            report.WriteLine($"[graphics] IRX-MESH-R3 stream={index}; header=0x{stream.HeaderOffset:X}; " +
                             $"format={stream.Format}; stride={stream.Stride}; offset={stream.BaseOffset}; " +
                             $"elementBytes={stream.ElementBytes}; bytes={length}.");

            if (length > (ulong)remaining)
            {
                report.WriteLine($"[graphics] IRX-MESH-R3: stream {index} exceeds remaining capture budget.");

                continue;
            }

            // ReadProcessMemory via the existing guarded helper; readability is not ownership or coherence.
            // Do not create a resource or bind a host SRV from this diagnostic extent.
            var data = new byte[(int)length];
            remaining -= data.Length;

            if (!TryReadGuestMemory(address + stream.BaseOffset, data))
            {
                report.WriteLine($"[graphics] IRX-MESH-R3: stream {index} unreadable.");

                continue;
            }

            File.WriteAllBytes(Path.Combine(directory, $"mesh-root3-stream-{index}.bin"), data);
            captured++;
        }

        report.WriteLine($"[graphics] IRX-MESH-R3: streamsCaptured={captured}/{MeshVertexStreams.StreamCount}; " +
                         $"requiredExtent={requiredExtent}; not a proven allocation extent or GPU writer.");
        ReportRetainedBuffers(state, address, requiredExtent, report);
    }
}
