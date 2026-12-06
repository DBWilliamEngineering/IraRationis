// /*
//  * @file MeshDispatchEvidence.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Diagnostics\MeshDispatchEvidence.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

/*
 * @file MeshDispatchEvidence.cs
 * @description Captures bounded recording-time inputs for the verified stencil mesh shader pair.
 * @author Damon William
 * @date 2026-11-29
 */

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Mesh;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const string CapturedMeshHash = "FBCE8120D713A7C1B1F8D44184858048BE0FACE395463C3C44A3C5FEAB46F64B";

    private const string CapturedMeshPixelHash = "E29D166BBC3AE3B0A2707C00BFB37F0A65EE118998ECCE2A1304795D399938CE";

    private const int MaximumMeshEvidenceBytes = 64 * 1024;

    private const int MaximumMeshGeometryEvidenceBytes = MeshInputLimit;

    private const int MeshGeometryBufferIndex = 1;

    private static void WriteMeshDispatchInputs(
        TextWriter report,
        RecordedCommandState state,
        string? directory)
    {
        GraphicsPipelineMetadata? pipeline;

        lock (PipelineGate)
        {
            _ = GraphicsPipelines.TryGetValue(
                key: state.Pipeline,
                value: out pipeline);
        }

        if (pipeline == null
            || pipeline.Root != state.Graphics.Signature
            || pipeline.Shaders.Count != 2
            || !pipeline.Shaders.Any(predicate: static shader => shader.Stage == 24 && shader.Hash == CapturedMeshHash)
            || !pipeline.Shaders.Any(
                predicate: static shader => shader.Stage == 2 && shader.Hash == CapturedMeshPixelHash))
        {
            return;
        }

        report.WriteLine(
            value: $"[graphics] Mesh contract recognized (not executable): stencilRef={state.Stencil}; "
            + "recording-time input snapshots are not proof of submission-time contents.");

        foreach ((var slot, var constants) in state.Graphics.Constants.OrderBy(keySelector: static item => item.Key))
        {
            report.WriteLine(
                value: $"[graphics] Mesh root constants slot={slot}; writtenMask=0x{constants.WrittenMask:X16}: "
                + string.Join(
                    separator: ",",
                    values: constants.Words.Select(selector: static value => $"0x{value:X8}")));
        }

        if (state.Viewports is { } viewports)
        {
            foreach (var view in viewports.Take(count: 16))
            {
                report.WriteLine(
                    value:
                    $"[graphics] Mesh viewport: {view.TopLeftX:R},{view.TopLeftY:R} {view.Width:R}x{view.Height:R} depth={view.MinDepth:R}..{view.MaxDepth:R}.");
            }
        }

        if (state.Scissors is { } scissors)
        {
            foreach (var scissor in scissors.Take(count: 16))
            {
                report.WriteLine(
                    value: $"[graphics] Mesh scissor: {scissor.left},{scissor.top}..{scissor.right},{scissor.bottom}.");
            }
        }

        if (directory == null
            || !state.Graphics.Tables.TryGetValue(
                key: 1,
                value: out var table)
            || table == 0
            || table > ulong.MaxValue - 96)
        {
            return;
        }

        // Slot 1: two placed buffers, one placed texture, then a 144-byte CBV.
        // Snapshot only bounded buffer storage, never assume texture tiling or GPU coherence.
        WriteMeshPlacedBufferEvidence(
            report: report,
            directory: directory,
            handle: table,
            index: 0);

        var meshlets = WriteMeshPlacedBufferEvidence(
            report: report,
            directory: directory,
            handle: table + 32,
            index: 1);

        if (TryReadMappingRecord(
                address: table + 96,
                result: out ConstantDescriptor constant)
            && constant.Tag == ConstantTag
            && constant.Size == 144)
        {
            WriteMeshSnapshot(
                report: report,
                directory: directory,
                name: "mesh-table1-cbv",
                address: constant.Address,
                bytes: 144);
        }
        else
        {
            report.WriteLine(value: "[graphics] Mesh CBV snapshot refused: unexpected descriptor.");
        }

        if (meshlets != null
            && MeshletBuffer.TrySummarize(
                data: meshlets,
                statistics: out var geometry)
            && state.Graphics.Views.TryGetValue(
                key: 3,
                value: out var rootView)
            && rootView.Kind == 1)
        {
            WriteMeshRootVertexEvidence(
                report: report,
                state: state,
                directory: directory,
                address: rootView.Address,
                maximumReference: geometry.MaximumVertexReference);
        }
        else
        {
            report.WriteLine(value: "[graphics] IRX-MESH-R3: root vertex stream refused: missing geometry or SRV.");
        }
    }

    private static byte[]? WriteMeshPlacedBufferEvidence(
        TextWriter report,
        string directory,
        ulong handle,
        int index)
    {
        if (!TryReadMappingRecord(
                address: handle,
                result: out DescriptorToken token)
            || token.Tag != DescriptorTag
            || token.Kind != 70)
        {
            report.WriteLine(value: $"[graphics] Mesh placed buffer {index}: descriptor refused.");

            return null;
        }

        DescriptorMetadata? metadata;

        lock (DescriptorGate)
        {
            _ = DescriptorRecords.TryGetValue(
                key: token.Id,
                value: out metadata);
        }

        if (metadata == null
            || metadata.Kind != 70
            || metadata.Extra is not { Length: 56 } resourceBytes
            || metadata.Description is not { Length: 64 } viewBytes
            || sizeof(ResourceDescription) != 56)
        {
            report.WriteLine(value: $"[graphics] Mesh placed buffer {index}: metadata refused.");

            return null;
        }

        var resource = MemoryMarshal.Read<ResourceDescription>(source: resourceBytes);
        var address = BinaryPrimitives.ReadUInt64LittleEndian(source: viewBytes.AsSpan(start: 40));
        var width = resource.Width;

        if (resource.Dimension != 1 || width == 0 || address == 0 || width > ulong.MaxValue - address)
        {
            report.WriteLine(value: $"[graphics] Mesh placed buffer {index}: invalid buffer storage.");

            return null;
        }

        // Capture the full geometry accepted by the execution path. Other
        // buffers keep the smaller budget; a truncated capture is never executable.
        var limit = index == MeshGeometryBufferIndex
            ? MaximumMeshGeometryEvidenceBytes
            : MaximumMeshEvidenceBytes;

        var length = (int)Math.Min(
            val1: width,
            val2: (ulong)limit);

        report.WriteLine(
            value:
            $"[graphics] Mesh placed buffer {index}: width={width}; snapshotBytes={length}; truncated={(ulong)length != width}.");

        var snapshot = WriteMeshSnapshot(
            report: report,
            directory: directory,
            name: $"mesh-table1-buffer{index}",
            address: address,
            bytes: length);

        if (index == MeshGeometryBufferIndex
            && snapshot != null
            && width <= int.MaxValue
            && MeshletBuffer.TryGetRequiredExtent(
                data: snapshot,
                storageLength: (int)width,
                requiredBytes: out var requiredBytes))
        {
            report.WriteLine(
                value: $"[graphics] IRX-MESH-R2: header-derived extent={requiredBytes}; "
                + $"descriptorBytes={width}; complete={snapshot.Length >= requiredBytes}.");
        }

        return (ulong)length == width
            ? snapshot
            : null;
    }

    private static byte[]? WriteMeshSnapshot(
        TextWriter report,
        string directory,
        string name,
        ulong address,
        int bytes)
    {
        if (address == 0
            || bytes is < 1 or > MaximumMeshGeometryEvidenceBytes
            || (ulong)bytes > ulong.MaxValue - address)
        {
            return null;
        }

        var snapshot = new byte[bytes];

        if (!TryReadGuestMemory(
                address: address,
                destination: snapshot))
        {
            report.WriteLine(value: $"[graphics] Mesh snapshot {name}: unreadable guest memory.");

            return null;
        }

        if (name == "mesh-table1-buffer1")
        {
            if (MeshletBuffer.TrySummarize(
                    data: snapshot,
                    statistics: out var geometry))
            {
                report.WriteLine(
                    value: $"[graphics] IRX-MESH-R2: groups={geometry.Groups}; "
                    + $"vertexReferences={geometry.VertexReferences}; primitives={geometry.Primitives}; "
                    + $"culled={geometry.CulledPrimitives}; maximumVertexReference={geometry.MaximumVertexReference}.");
            }
            else
            {
                report.WriteLine(value: "[graphics] IRX-MESH-R2: meshlet stream refused or truncated.");
            }
        }

        File.WriteAllBytes(
            path: Path.Combine(
                path1: directory,
                path2: name + ".bin"),
            bytes: snapshot);

        report.WriteLine(value: $"[graphics] Mesh snapshot {name}: address=0x{address:X}; bytes={bytes}.");

        return snapshot;
    }
}
