/*
 * @file ComputeEvidence.cs
 * @description Captures the shader, root entries, and live bindings from a blocked compute dispatch.
 * @author Damon William
 * @date 2026-12-02
 *
 * SPDX-License-Identifier: GPL-3.0-or-later
 * Native table fields cross-checked against VIctory victory-shader/src/native.rs.
 */

using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.RootSignatures;
using IraRationis.Graphics.RootSignatures.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Containers.Models;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int MaximumComputeEvidenceTableEntries = 128;
    private const int MaximumComputeEvidenceCodeBytes = 16384;
    private const int MaximumComputeCaptureBytes = 8 * 1024 * 1024;
    private const int MaximumComputeDescriptorEvidenceBytes = 128;
    private const int MaximumComputeOverlapReports = 64;
    private const uint BufferSrvDescriptorKind = 18;
    private const uint BufferUavDescriptorKind = 19;
    private const uint PlacedComputeSrvDescriptorKind = 70;
    private const uint PlacedComputeUavDescriptorKind = 71;
    private const int PlacedComputeViewBytes = 64;
    private const int PlacedComputeAddressOffset = 40;
    private static readonly bool CompactComputeEvidence =
        Environment.GetEnvironmentVariable("IRX_COMPACT_COMPUTE_EVIDENCE") == "1";
    // Capture bounded distinct unsupported dispatches. No guest buffer contents
    // are read; captures contain retained shader/root blobs and descriptor metadata.
    private static void CaptureCompute(nint self, uint? coordinateX, uint? coordinateY, uint? coordinateZ,
        uint? flags = null)
    {
        var captureState = StateFor(self);
        var family = coordinateX.HasValue ? "compute-direct" : "compute-indirect";

        if (!TryClaimGraphicsEvidence(captureState, family, captureState.Compute.Signature))
        {
            return;
        }

        // The expensive resource-layout dump is opt-in. Retain compact identity
        // evidence and all existing refusals, including unknown/indirect dispatches.
        if (CompactComputeEvidence &&
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("IRX_COMPUTE_CAPTURE_DIR")) &&
            Environment.GetEnvironmentVariable("IRX_COMPUTE_INSTRUCTION_TRACE") != "1")
        {
            ComputePipelineState? pipeline;
            lock (PipelineGate)
            {
                _ = ComputePipelines.TryGetValue(captureState.Pipeline, out pipeline);
            }

            Console.Error.WriteLine($"[graphics] IRX-COMPUTE-UNEXECUTED: family={family}; shader={pipeline?.Hash ?? "unbound"}; " +
                $"groups={coordinateX},{coordinateY},{coordinateZ}; rootMatches={pipeline != null && pipeline.Root == captureState.Compute.Signature}.");
            return;
        }

        using var report = new StringWriter(CultureInfo.InvariantCulture);
        string? captureDirectory = null;

        try
        {
            var state = StateFor(self);
            var groups = coordinateX.HasValue ? $"{coordinateX},{coordinateY},{coordinateZ}" : "indirect";

            report.WriteLine(
                $"[graphics] IRX-GFX-COMPUTE-R16.1: "
                + $"groups={groups}; flags={flags?.ToString("X") ?? "none"}; "
                + $"listType={*(uint*)(self + 0x10)}; priorBoundaries={state.MemoryBoundaries.Count}.");

            ComputePipelineState? pipeline;

            lock (PipelineGate)
            {
                _ = ComputePipelines.TryGetValue(state.Pipeline, out pipeline);
            }

            if (pipeline == null)
            {
                report.WriteLine("[graphics] R16.1: no bound retained compute pipeline.");

                return;
            }

            report.WriteLine(
                $"[graphics] R16.1 compute SHA256={pipeline.Hash}; "
                + $"bytes={pipeline.Shader.Bytes.Length}; "
                + $"rootMatches={pipeline.Root == state.Compute.Signature}; "
                + $"tables={state.Compute.Tables.Count}; "
                + $"constants={state.Compute.Constants.Count}; "
                + $"views={state.Compute.Views.Count}; heaps={state.Heaps.Length}.");

            var capturePath = Environment.GetEnvironmentVariable("IRX_COMPUTE_CAPTURE_DIR");
            var rootBlob = IsRootSignature(pipeline.Root) ? RootSignatureBlob(pipeline.Root) : ReadOnlySpan<byte>.Empty;

            if (!rootBlob.IsEmpty)
            {
                report.WriteLine(
                    $"[graphics] R16.1 pipeline root bytes={rootBlob.Length}; sha256={Convert.ToHexString(SHA256.HashData(rootBlob))}.");
            }

            if (!string.IsNullOrWhiteSpace(capturePath))
            {
                try
                {
                    captureDirectory = Path.Combine(Path.GetFullPath(capturePath), $"compute-{Guid.NewGuid():N}");
                    Directory.CreateDirectory(captureDirectory);
                    WriteBoundedComputeBlob(report, captureDirectory, "shader", ".cdxil", pipeline.Shader.Bytes);
                    WriteBoundedComputeBlob(report, captureDirectory, "root", ".bin", rootBlob);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                                      ArgumentException or NotSupportedException)
                {
                    report.WriteLine($"[graphics] compute capture unavailable: {exception.Message}");
                }
            }

            foreach (var (slot, address) in state.Compute.Tables.OrderBy(static entry => entry.Key)
                         .Take(MaximumComputeEvidenceTableEntries))
            {
                report.WriteLine($"[graphics] R16.1 table slot={slot}, address=0x{address:X}.");
            }

            foreach (var (slot, view) in state.Compute.Views.OrderBy(static entry => entry.Key)
                         .Take(MaximumComputeEvidenceTableEntries))
            {
                report.WriteLine(
                    $"[graphics] R16.1 root view slot={slot}, kind={view.Kind}, address=0x{view.Address:X}.");
            }

            foreach (var (slot, constants) in state.Compute.Constants.OrderBy(static entry => entry.Key)
                         .Take(MaximumComputeEvidenceTableEntries))
            {
                report.WriteLine($"[graphics] R16.1 constants slot={slot}, writtenMask=0x{constants.WrittenMask:X16}.");
            }

            var container = ShaderContainer.Parse(pipeline.Shader.Bytes);
            var programs = NativeProgramReader.Read(container);

            report.WriteLine($"[graphics] R16.1 native programs={programs.Count}.");

            foreach (var program in programs.Where(static program => program.Stage == NativeShaderStage.Compute)
                         .Take(4))
            {
                var threads = program.Threads;

                report.WriteLine(
                    $"[graphics] R16.1 native compute: "
                    + $"wave={(program.Wave64 ? 64 : 32)}, "
                    + $"VGPR={program.VectorRegisters}, "
                    + $"SGPR={program.ScalarRegisters}, "
                    + $"local={program.LocalBytes}, "
                    + $"threads={(threads == null ? "unknown" : string.Join(",", threads))}, codeBytes={program.Code.Length}.");

                var routes = WriteComputeBindingPlan(report, container, program, rootBlob, state.Compute,
                    state.Compute.Signature == pipeline.Root);

                WriteResourceLayout(report, state.Compute, program, routes, captureDirectory != null);

                // The instruction dump is opt-in and bounded. The default report
                // contains only the dispatch and resource ABI metadata.
                if (Environment.GetEnvironmentVariable("IRX_COMPUTE_INSTRUCTION_TRACE") != "1")
                {
                    continue;
                }

                var length = Math.Min(program.Code.Length, MaximumComputeEvidenceCodeBytes);

                for (var offset = 0; offset < length; offset += 32)
                {
                    var count = Math.Min(32, length - offset);

                    report.WriteLine(
                        $"[graphics] R16.1 native code {offset:X4}: {Convert.ToHexString(program.Code.AsSpan(offset, count))}");
                }

                if (length != program.Code.Length)
                {
                    report.WriteLine($"[graphics] R16.1 native instruction trace truncated at {length} bytes.");
                }
            }
        }
        catch (Exception exception)
        {
            report.WriteLine(
                $"[graphics] R16.1 compute evidence incomplete: {exception.GetType().Name}: {exception.Message}");
        }
        finally
        {
            report.WriteLine("[graphics] IRX-GFX-COMPUTE-R16.1: END (diagnostic only; dispatch not executed).");

            var evidence = report.ToString();
            Console.Error.Write(evidence);
            Console.Error.Flush();

            if (captureDirectory != null)
            {
                try
                {
                    File.WriteAllText(Path.Combine(captureDirectory, "compute.txt"), evidence);
                    Console.Error.WriteLine($"[graphics] compute local capture: {captureDirectory}");
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                                      ArgumentException or NotSupportedException)
                {
                    Console.Error.WriteLine($"[graphics] compute report unavailable: {exception.Message}");
                }
            }
        }
    }

    private static ImmutableArray<ComputeResourceRoute> WriteComputeBindingPlan(TextWriter report,
        ShaderContainer container, NativeProgram program,
        ReadOnlySpan<byte> root, RecordedRootState recorded, bool signatureMatches)
    {
        try
        {
            var routes = ComputeBindingPlan.Read(container, program, root);

            report.WriteLine($"[graphics] DGTE compute binding layout: routes={routes.Length}; " +
                             $"capturedHostBindings={routes.Count(static route => route.HasCapturedHostBinding)}; " +
                             $"rootMatches={signatureMatches}.");

            foreach (var route in routes)
            {
                var guest = route.Guest;
                var declaration = route.Declaration;
                var guestBytes = guest.TryGetTableByteOffset(out var offset) ? offset.ToString() : "-";
                var constantStatus = route.Form == ComputeBindingForm.Constants && signatureMatches
                    ? recorded.TryGetConstants(guest.Slot, 0, (int)route.ConstantWords, out _) ? "complete" : "partial-or-unset"
                    : "-";

                report.WriteLine(
                    $"[graphics] DGTE compute route: form={route.Form}; type={declaration.Type}; shape={declaration.Shape}; " +
                    $"register={guest.Register}; space={declaration.Space}; guestSlot={guest.Slot}; guestByteOffset={guestBytes}; " +
                    $"hostBinding={route.HasCapturedHostBinding}; hostParameter={route.HostParameter}; hostIndex={route.HostDescriptorIndex}; " +
                    $"constantWords={route.ConstantWords}; recordedConstants={constantStatus}.");
            }

            return routes;
        }
        catch (InvalidDataException exception)
        {
            report.WriteLine($"[graphics] DGTE compute binding layout refused: {exception.Message}");

            return [];
        }
    }

    private static void WriteBoundedComputeBlob(TextWriter report, string directory, string label, string extension,
        ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty || bytes.Length > MaximumComputeCaptureBytes)
        {
            report.WriteLine(
                $"[graphics] compute capture omitted {label}: bytes={bytes.Length}; limit={MaximumComputeCaptureBytes}.");

            return;
        }

        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        File.WriteAllBytes(Path.Combine(directory, $"{label}-{hash}{extension}"), bytes.ToArray());
        report.WriteLine($"[graphics] compute capture {label}: bytes={bytes.Length}; sha256={hash}.");
    }

    private static void WriteResourceLayout(TextWriter report, RecordedRootState root, NativeProgram program,
        ImmutableArray<ComputeResourceRoute> routes, bool includeDescriptorBytes)
    {
        const int entrySize = 20;

        var resources = program.UsedResources.AsSpan();
        NativeRootBinding[] roots;

        try
        {
            roots = NativeBindingMetadata.ReadArchiveRoots(program.RootLayout);
        }
        catch (InvalidDataException exception)
        {
            report.WriteLine($"[graphics] Native root layout refused: {exception.Message}");
            roots = [];
        }

        report.WriteLine(
            $"[graphics] R16.1 root entries={roots.Length}, used resources={resources.Length / entrySize}.");

        for (var index = 0; index < Math.Min(roots.Length, MaximumComputeEvidenceTableEntries); index++)
        {
            var entry = roots[index];

            report.WriteLine(
                $"[graphics] R16.1 root[{index}]: kind={entry.Kind}, tableDword={entry.TableDword}, "
                + $"sgprs={entry.ScalarRegisterCount}, register={entry.Register}, "
                + $"userData={entry.UserData}, slot={entry.Slot}.");
        }

        var resourceCount = Math.Min(resources.Length / entrySize, MaximumComputeEvidenceTableEntries);
        var includeBufferLayout = includeDescriptorBytes && program.Stage == NativeShaderStage.Compute;
        var bufferViews = includeBufferLayout ? new ComputeBufferView?[resourceCount] : [];

        for (var index = 0; index < resourceCount; index++)
        {
            var entry = resources.Slice(index * entrySize, entrySize);
            var offset = ReadComputeEvidenceUInt32(entry, 4);
            var slot = entry[18];

            report.WriteLine(
                $"[graphics] R16.1 used[{index}]: "
                + $"kind={entry[0]}, "
                + $"rootKind={entry[1]}, "
                + $"tableDword={offset}, "
                + $"register={ReadComputeEvidenceUInt32(entry, 8)}, "
                + $"stride={ReadComputeEvidenceUInt32(entry, 12)}, "
                + $"descriptorDwords={entry[16]}, "
                + $"userData={entry[17]}, slot={slot}.");

            if (entry[1] != 3 || !root.Tables.TryGetValue(slot, out var table) || table == 0
                || (ulong)offset * 4 > ulong.MaxValue - table)
            {
                continue;
            }

            var handle = table + (ulong)offset * 4;

            if (TryReadMappingRecord(handle, out DescriptorToken token))
            {
                switch (token.Tag)
                {
                    case DescriptorTag:
                        report.WriteLine(
                            $"[graphics] R16.1 descriptor[{index}]: token kind={token.Kind}, id={token.Id}.");

                        if (includeDescriptorBytes)
                        {
                            var bufferView = WriteComputeDescriptorEvidence(report, index, token);

                            if (includeBufferLayout)
                            {
                                bufferViews[index] = bufferView;
                            }
                        }

                        break;

                    case ConstantTag when TryReadMappingRecord(handle, out ConstantDescriptor constant):
                        report.WriteLine(
                            $"[graphics] R16.1 descriptor[{index}]: CBV bytes={constant.Size}, address=0x{constant.Address:X}.");

                        break;

                    default:
                        report.WriteLine(
                            $"[graphics] R16.1 descriptor[{index}]: unrecognized token tag=0x{token.Tag:X8}.");

                        break;
                }
            }
            else
            {
                report.WriteLine($"[graphics] R16.1 descriptor[{index}]: unreadable at recording time.");
            }
        }

        WriteComputeBufferRelations(report, bufferViews, routes);
    }

    private static ComputeBufferView? WriteComputeDescriptorEvidence(TextWriter report, int index, DescriptorToken token)
    {
        DescriptorMetadata? metadata;

        lock (DescriptorGate)
        {
            _ = DescriptorRecords.TryGetValue(token.Id, out metadata);
        }

        if (metadata == null || metadata.Kind != token.Kind)
        {
            report.WriteLine($"[graphics] R16.1 descriptor[{index}]: retained metadata unavailable.");

            return null;
        }

        var backing = default(ResourceDescription);
        var address = 0UL;

        report.WriteLine(
            $"[graphics] R16.1 descriptor[{index}]: resource=0x{(nuint)metadata.Resource:X}; generation={metadata.ResourceGeneration}; counter=0x{(nuint)metadata.Counter:X}.");

        if (metadata.Resource != 0)
        {
            if (IsResource(metadata.Resource) &&
                TryReadMappingRecord((nuint)metadata.Resource, out ResourceObject snapshot) &&
                snapshot.Header.Table == _resourceTable && snapshot.Generation == metadata.ResourceGeneration)
            {
                var description = snapshot.Description;
                backing = description;
                address = snapshot.Address;

                report.WriteLine($"[graphics] R16.1 descriptor[{index}] resource: format={description.Format}; " +
                                 $"dimension={description.Dimension}; extent={description.Width}x{description.Height}x{description.DepthOrArraySize}; "
                                 +
                                 $"mips={description.MipLevels}; samples={description.SampleCount}; quality={description.SampleQuality}; "
                                 +
                                 $"layout=0x{description.Layout:X}; flags=0x{description.Flags:X}.");
                report.WriteLine($"[graphics] R19 descriptor[{index}] backing: address=0x{snapshot.Address:X}; " +
                                 $"owningHeap=0x{snapshot.OwningHeap:X}; owned=0x{snapshot.OwnedMemory:X}; " +
                                 $"freeHook=0x{snapshot.FreeHook:X}; host=0x{snapshot.HostResource:X}; " +
                                 $"mip0Writer=0x{GetColorSubresourceWriter(metadata.Resource, 0):X}.");
            }
            else
            {
                report.WriteLine($"[graphics] R16.1 descriptor[{index}]: resource snapshot unavailable or stale.");
            }
        }

        if (metadata is
            {
                Kind: PlacedComputeSrvDescriptorKind or PlacedComputeUavDescriptorKind,
                Resource: 0, ResourceGeneration: 0,
                Description: { Length: PlacedComputeViewBytes } placed,
                Extra: { } resource
            } && resource.Length == sizeof(ResourceDescription))
        {
            backing = MemoryMarshal.Read<ResourceDescription>(resource);
            address = BinaryPrimitives.ReadUInt64LittleEndian(placed.AsSpan(PlacedComputeAddressOffset));
        }

        WriteComputeDescriptorBytes(report, index, "view", metadata.Description);
        WriteComputeDescriptorBytes(report, index, "extra", metadata.Extra);

        return ReadComputeBufferView(metadata, backing, address);
    }

    private static ComputeBufferView? ReadComputeBufferView(DescriptorMetadata metadata, in ResourceDescription backing,
        ulong address)
    {
        if (address == 0 || metadata.Description is not { } bytes || metadata.Counter != 0)
        {
            return null;
        }

        switch (metadata.Kind)
        {
            case BufferSrvDescriptorKind or PlacedComputeSrvDescriptorKind when bytes.Length >= sizeof(D3D12_SHADER_RESOURCE_VIEW_DESC):
                var srv = MemoryMarshal.Read<D3D12_SHADER_RESOURCE_VIEW_DESC>(bytes);

                return ComputeBufferViewLayout.TryRead(backing, address, srv, out var read) ? read : null;
            case BufferUavDescriptorKind or PlacedComputeUavDescriptorKind when bytes.Length >= sizeof(D3D12_UNORDERED_ACCESS_VIEW_DESC):
                var uav = MemoryMarshal.Read<D3D12_UNORDERED_ACCESS_VIEW_DESC>(bytes);

                return ComputeBufferViewLayout.TryRead(backing, address, uav, out var write) ? write : null;
            default:
                return null;
        }
    }

    private static void WriteComputeBufferRelations(TextWriter report, ReadOnlySpan<ComputeBufferView?> views,
        ImmutableArray<ComputeResourceRoute> routes)
    {
        for (var index = 0; index < views.Length; index++)
        {
            if (views[index] is not { } view)
            {
                continue;
            }

            var declared = index < routes.Length ? routes[index].Declaration.Shape : PipelineResourceShape.Unspecified;

            report.WriteLine($"[graphics] DGTE compute buffer[{index}]: descriptorShape={view.Shape}; declaredShape={declared}; " +
                             $"address=0x{view.Range.Start:X}; bytes={view.Range.Bytes}; elementBytes={view.ElementBytes}; write={view.Writable}.");
        }

        // O(n²) over at most 128 captured descriptors, on the first refusal for each dispatch form.
        var reports = 0;

        for (var first = 0; first < views.Length; first++)
        {
            if (views[first] is not { } left)
            {
                continue;
            }

            for (var second = first + 1; second < views.Length; second++)
            {
                if (views[second] is not { } right || !(left.Writable || right.Writable) || !left.Range.Overlaps(right.Range))
                {
                    continue;
                }

                report.WriteLine($"[graphics] DGTE compute virtual overlap: descriptors={first},{second}; " +
                                 $"identicalRange={left.Range == right.Range}; requires backing and queue validation.");

                if (++reports == MaximumComputeOverlapReports)
                {
                    report.WriteLine("[graphics] DGTE compute overlap report budget reached.");

                    return;
                }
            }
        }
    }

    private static void WriteComputeDescriptorBytes(TextWriter report, int index, string label, byte[]? bytes)
    {
        if (bytes == null)
        {
            report.WriteLine($"[graphics] R16.1 descriptor[{index}] {label}: default.");

            return;
        }

        var count = Math.Min(bytes.Length, MaximumComputeDescriptorEvidenceBytes);
        report.WriteLine(
            $"[graphics] R16.1 descriptor[{index}] {label}: bytes={bytes.Length}; hex={Convert.ToHexString(bytes.AsSpan(0, count))}; truncated={count != bytes.Length}.");
    }

    private static uint ReadComputeEvidenceUInt32(ReadOnlySpan<byte> entry, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(entry[offset..]);
    }
}
