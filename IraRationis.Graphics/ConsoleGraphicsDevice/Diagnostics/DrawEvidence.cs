// /*
//  * @file DrawEvidence.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Diagnostics\DrawEvidence.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Mesh;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Scalar;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    // Command lists retain the pipeline and root signatures during capture.
    private static void CaptureBlockedDraw(
        nint self,
        bool indexed,
        uint count,
        uint instances,
        uint first,
        int baseVertex,
        uint firstInstance)
    {
        var draw = new VertexFetchDrawRange(
            Indexed: indexed,
            Count: count,
            Instances: instances,
            First: first,
            BaseVertex: baseVertex,
            FirstInstance: firstInstance);

        CaptureBlockedGraphics(
            self: self,
            family: indexed
                ? "draw-indexed"
                : "draw-direct",
            draw: draw);
    }

    private static void CaptureBlockedMeshDispatch(
        nint self,
        uint groupCountX,
        uint groupCountY,
        uint groupCountZ)
    {
        CaptureBlockedGraphics(
            self: self,
            family: "mesh",
            draw: null,
            meshGroups: (groupCountX, groupCountY, groupCountZ));
    }

    private static void CaptureBlockedGraphics(
        nint self,
        string family,
        VertexFetchDrawRange? draw,
        (uint X, uint Y, uint Z) meshGroups = default)
    {
        var captureState = StateFor(self: self);

        if (!TryClaimGraphicsEvidence(
                state: captureState,
                family: family,
                root: captureState.Graphics.Signature))
        {
            return;
        }

        try
        {
            using var report = new StringWriter(formatProvider: CultureInfo.InvariantCulture);

            var state = StateFor(self: self);

            if (draw is { } range)
            {
                report.WriteLine(value: "[graphics] IRX-GFX-DRAW-R9: blocked draw (not executed).");

                report.WriteLine(
                    value: $"draw indexed={range.Indexed} count={range.Count} instances={range.Instances} "
                    + $"first={range.First} baseVertex={range.BaseVertex} firstInstance={range.FirstInstance}");
            }
            else
            {
                report.WriteLine(value: "[graphics] Blocked DispatchMesh (not executed).");

                report.WriteLine(
                    value: $"DispatchMesh groupCountX={meshGroups.X} groupCountY={meshGroups.Y} "
                    + $"groupCountZ={meshGroups.Z}");
            }

            report.WriteLine(
                value: $"list=0x{(nuint)self:X} type={*(uint*)(self + 0x10)} hostAllocated={Host(value: self) != 0}");

            string? directory = null;

            var requestedDirectory = Environment.GetEnvironmentVariable(variable: "IRX_DRAW_CAPTURE_DIR");

            if (!string.IsNullOrWhiteSpace(value: requestedDirectory))
            {
                try
                {
                    directory = Path.Combine(
                        path1: Path.GetFullPath(path: requestedDirectory),
                        path2: $"draw-{Guid.NewGuid():N}");

                    Directory.CreateDirectory(path: directory);
                }
                catch (Exception exception) when (exception is IOException
                                                      or UnauthorizedAccessException
                                                      or ArgumentException
                                                      or NotSupportedException)
                {
                    directory = null;

                    report.WriteLine(value: $"capture directory unavailable: {exception.Message}");
                }
            }

            WriteDrawEvidence(
                report: report,
                state: state,
                directory: directory,
                draw: draw,
                includeVertexFetchProbe: draw.HasValue);

            if (!draw.HasValue)
            {
                WriteMeshDispatchInputs(
                    report: report,
                    state: state,
                    directory: directory);
            }

            var evidence = report.ToString();

            Console.Error.Write(value: evidence);

            Console.Error.Flush();

            if (directory == null)
            {
                return;
            }

            File.WriteAllText(
                path: Path.Combine(
                    path1: directory,
                    path2: "draw.txt"),
                contents: evidence);

            Console.Error.WriteLine(value: $"[graphics] R9 local capture: {directory}");
        }
        catch (Exception exception) when (exception is IOException
                                              or InvalidDataException
                                              or UnauthorizedAccessException
                                              or ArgumentException
                                              or NotSupportedException
                                              or OutOfMemoryException
                                              or OverflowException)
        {
            Console.Error.WriteLine(
                value: $"[graphics] R9 draw capture incomplete: {exception.GetType().Name}: {exception.Message}");
        }
    }

    private static void WriteDrawEvidence(
        TextWriter report,
        RecordedCommandState state,
        string? directory,
        VertexFetchDrawRange? draw = null,
        bool includeVertexFetchProbe = true)
    {
        report.WriteLine(
            value: $"pipeline=0x{(nuint)state.Pipeline:X} topology={state.Topology} "
            + $"viewports={state.Viewports?.Length ?? 0} scissors={state.Scissors?.Length ?? 0} "
            + $"targets={state.Targets.Length} depth={state.Depth.HasValue}");

        report.WriteLine(
            value: $"root=0x{(nuint)state.Graphics.Signature:X} tables={state.Graphics.Tables.Count} "
            + $"constants={state.Graphics.Constants.Count} views={state.Graphics.Views.Count} "
            + $"heaps={state.Heaps.Length} vertexViews={state.Vertices.Count} index={state.Index.HasValue}");

        // Only read binding metadata here. The optional R12 source probe is
        // separate, bounded and restricted to a recognized shader contract.
        foreach ((var slot, var handle) in state.Graphics.Tables.OrderBy(keySelector: static item => item.Key))
        {
            report.WriteLine(value: $"root table slot={slot} handle=0x{handle:X}");
        }

        foreach ((var slot, var view) in state.Graphics.Views.OrderBy(keySelector: static item => item.Key))
        {
            report.WriteLine(value: $"root view slot={slot} kind={view.Kind} address=0x{view.Address:X}");
        }

        foreach ((var slot, var view) in state.Vertices.OrderBy(keySelector: static item => item.Key))
        {
            report.WriteLine(
                value: $"vertex slot={slot} address=0x{view.Address:X} bytes={view.Size} stride={view.FormatOrStride}");
        }

        if (state.Index is { } index)
        {
            report.WriteLine(
                value: $"index address=0x{index.Address:X} bytes={index.Size} format={index.FormatOrStride}");
        }

        for (var slot = 0; slot < state.Targets.Length; slot++)
        {
            WriteTargetEvidence(
                report: report,
                state: state,
                handle: state.Targets[slot],
                kind: 20,
                label: $"RTV[{slot}]");
        }

        if (state.Depth is { } depth)
        {
            WriteTargetEvidence(
                report: report,
                state: state,
                handle: depth,
                kind: 21,
                label: "DSV");
        }

        GraphicsPipelineMetadata? pipeline;

        lock (PipelineGate)
        {
            _ = GraphicsPipelines.TryGetValue(
                key: state.Pipeline,
                value: out pipeline);
        }

        // The state owns a reference to the bound pipeline. Its immutable
        // metadata and the root it retains remain alive after this lock ends.
        if (pipeline == null)
        {
            report.WriteLine(value: "graphics PSO unavailable: no retained graphics pipeline on the command list.");

            return;
        }

        report.WriteLine(
            value: $"PSO stream={pipeline.IsStream} complete={pipeline.CompleteStream} "
            + $"stages={pipeline.Shaders.Count} stateRecords={pipeline.State.Count} "
            + $"rootMatchesBound={pipeline.Root == state.Graphics.Signature}");

        if (!pipeline.CompleteStream)
        {
            report.WriteLine(
                value: $"PSO incomplete reason: {pipeline.IncompleteReason ?? "legacy description or unknown state"}.");
        }

        WriteRootEvidence(
            report: report,
            root: pipeline.Root,
            label: "pipeline",
            directory: directory);

        if (pipeline.Root != state.Graphics.Signature)
        {
            WriteRootEvidence(
                report: report,
                root: state.Graphics.Signature,
                label: "bound",
                directory: directory);
        }

        foreach (var record in pipeline.State)
        {
            var hash = Convert.ToHexString(inArray: SHA256.HashData(source: record.Bytes));

            report.WriteLine(value: $"PSO record kind={record.Kind} bytes={record.Bytes.Length} sha256={hash}");

            WriteFixedStateEvidence(
                report: report,
                record: record);

            if (directory != null)
            {
                File.WriteAllBytes(
                    path: Path.Combine(
                        path1: directory,
                        path2: $"pso-{record.Kind}-{hash}.bin"),
                    bytes: record.Bytes);
            }
        }

        foreach (var shader in pipeline.Shaders)
        {
            WriteShaderEvidence(
                report: report,
                shader: shader,
                directory: directory,
                root: state.Graphics);
        }

        WriteDecorationBlendEvidence(
            report: report,
            state: state,
            pipeline: pipeline,
            directory: directory);

        if (pipeline.InputLayout is { } layout)
        {
            foreach (var element in layout)
            {
                report.WriteLine(
                    value: $"R14 input: {element.Name}{element.Index}, format={element.Format}, "
                    + $"slot={element.Slot}, offset={element.Offset}, class={element.Class}, step={element.Step}.");
            }
        }

        if (!includeVertexFetchProbe)
        {
            return;
        }

        switch (state.Topology)
        {
            case RectangleRectangleTopology:

            {
                if (state.Graphics.Tables.TryGetValue(
                        key: 0,
                        value: out var descriptorTable))
                {
                    WriteTextureTableEvidence(
                        report: report,
                        table: descriptorTable);
                }

                report.WriteLine(value: "[graphics] Rectangle execution refused; inspect preceding R14/R16 reasons.");

                return;
            }

            case TriangleStripTopology:

            {
                report.WriteLine(
                    value:
                    "[graphics] Triangle-strip shader contract unsupported; R10 vertex-fetch probe is not applicable.");

                if (directory == null)
                {
                    report.WriteLine(
                        value:
                        "[graphics] Set IRX_DRAW_CAPTURE_DIR to retain the blocked shaders, root and PSO records.");
                }

                return;
            }

            default:

                PrepareVertexFetchTranslation(
                    report: report,
                    state: state,
                    pipeline: pipeline,
                    directory: directory,
                    draw: draw);

                break;
        }
    }

    private static void WriteTargetEvidence(
        TextWriter report,
        RecordedCommandState state,
        ulong handle,
        uint kind,
        string label)
    {
        var token = default(DescriptorToken);

        nuint transferred = 0;

        if (handle == 0
            || ReadProcessMemory(
                process: -1,
                address: (void*)(nuint)handle,
                buffer: &token,
                size: (nuint)sizeof(DescriptorToken),
                transferred: &transferred)
            == 0
            || transferred != (nuint)sizeof(DescriptorToken)
            || token.Tag != DescriptorTag
            || token.Kind != kind)
        {
            report.WriteLine(value: $"{label}: handle=0x{handle:X} unresolved token");

            return;
        }

        DescriptorMetadata? metadata;

        lock (DescriptorGate)
        {
            _ = DescriptorRecords.TryGetValue(
                key: token.Id,
                value: out metadata);
        }

        if (metadata == null || !state.Owned.Contains(item: metadata.Resource) || !IsResource(value: metadata.Resource))
        {
            report.WriteLine(value: $"{label}: handle=0x{handle:X} descriptor={token.Id} no retained resource");

            return;
        }

        var resource = (ResourceObject*)metadata.Resource;

        if (resource->Generation != metadata.ResourceGeneration)
        {
            report.WriteLine(value: $"{label}: handle=0x{handle:X} stale resource generation");

            return;
        }

        var desc = resource->Description;

        var viewFormat = metadata.Description is { Length: >= 4 } bytes
            ? BinaryPrimitives.ReadUInt32LittleEndian(source: bytes)
            : desc.Format;

        report.WriteLine(
            value: $"{label}: handle=0x{handle:X} descriptor={token.Id} resource=0x{(nuint)metadata.Resource:X} "
            + $"dimension={desc.Dimension} size={desc.Width}x{desc.Height}x{desc.DepthOrArraySize} "
            + $"mips={desc.MipLevels} samples={desc.SampleCount} format={desc.Format} viewFormat={viewFormat} "
            + $"layout={desc.Layout} flags=0x{desc.Flags:X} hostAllocated={resource->HostResource != 0}");

        if (kind == 20
            && HostTextureViewFormats.TryResolveRenderTargetClear(
                guest: desc,
                descriptor: metadata.Description,
                format: out var _,
                view: out var colorView))
        {
            var subresource = colorView.Mip + colorView.FirstSlice * desc.MipLevels;

            var writer = GetColorSubresourceWriter(
                value: metadata.Resource,
                subresource: subresource);

            report.WriteLine(
                value: $"{label} view: mip={colorView.Mip}, firstSlice={colorView.FirstSlice}, "
                + $"sliceCount={colorView.SliceCount}, firstSubresourceWriter=0x{writer:X}.");
        }
    }

    private static void WriteRootEvidence(
        TextWriter report,
        nint root,
        string label,
        string? directory)
    {
        if (!IsRootSignature(value: root))
        {
            report.WriteLine(value: $"{label} root: absent or invalid");

            return;
        }

        var blob = RootSignatureBlob(value: root);
        var hash = Convert.ToHexString(inArray: SHA256.HashData(source: blob));

        report.WriteLine(
            value: $"{label} root: bytes={blob.Length} sha256={hash} DXBC={blob.StartsWith(value: "DXBC"u8)}");

        if (directory != null)
        {
            File.WriteAllBytes(
                path: Path.Combine(
                    path1: directory,
                    path2: $"root-{hash}.bin"),
                bytes: blob.ToArray());
        }
    }

    private static void WriteShaderEvidence(
        TextWriter report,
        PipelineShader shader,
        string? directory,
        RecordedRootState? root = null)
    {
        var bytes = shader.Container.Bytes;

        report.WriteLine(value: $"shader stage={shader.Stage} bytes={bytes.Length} sha256={shader.Hash}");

        if (directory != null)
        {
            File.WriteAllBytes(
                path: Path.Combine(
                    path1: directory,
                    path2: $"shader-{shader.Hash}.cdxil"),
                bytes: bytes);
        }

        try
        {
            var container = ShaderContainer.Parse(memory: bytes);

            report.WriteLine(
                value:
                $"  parts={string.Join(separator: ",", values: container.Parts.Select(selector: static part => part.FourCc))}");

            foreach (var part in container.Parts.Where(
                         predicate: static part => part.FourCc is "ISG1" or "OSG1" or "PSG1"))
            {
                WriteExtendedSignatureEvidence(
                    report: report,
                    part: part);
            }

            var dxil = container.Part(fourCc: "DXIL");

            if (dxil != null)
            {
                try
                {
                    var program = DxilProgram.Parse(memory: dxil.Data);

                    report.WriteLine(
                        value: $"  DXIL kind={program.Kind} model={program.Major}.{program.Minor} "
                        + $"bitcode={program.Bitcode.Length} standardLayout={program.IsStandardLayout} "
                        + $"XDAT={program.HasXdat} XBOP={program.HasXbop} (not host-validated)");
                }
                catch (Exception exception) when (exception is InvalidDataException
                                                      or ArgumentException
                                                      or OverflowException)
                {
                    report.WriteLine(value: $"  DXIL bitcode parse refused: {exception.Message}");
                }
            }

            // Decode only the bound shaders, outside PipelineGate. Native program
            // extraction is budgeted by NativeProgramReader; no GPU calls occur.
            var programs = NativeProgramReader.Read(container: container);

            report.WriteLine(value: $"  native programs={programs.Count}");

            foreach (var program in programs)
            {
                report.WriteLine(
                    value: $"  native stage={program.Stage} wave={(program.Wave64 ? 64 : 32)} "
                    + $"VGPR={program.VectorRegisters} SGPR={program.ScalarRegisters} "
                    + $"local={program.LocalBytes} rootLayout={program.RootLayout.Length} "
                    + $"usedResources={program.UsedResources.Length} code={program.Code.Length}");

                if (root != null)
                {
                    WriteResourceLayout(
                        report: report,
                        root: root,
                        program: program,
                        routes: [],
                        includeDescriptorBytes: directory != null);
                }

                if (directory != null && shader.Stage is 24 or 2 && program.Code.Length <= 1024 * 1024)
                {
                    File.WriteAllBytes(
                        path: Path.Combine(
                            path1: directory,
                            path2: $"native-{shader.Hash}-{program.Stage}.bin"),
                        bytes: program.Code);
                }

                if (directory != null && program.StageMetadata.Length <= 16384)
                {
                    File.WriteAllBytes(
                        path: Path.Combine(
                            path1: directory,
                            path2: $"stage-{shader.Hash}-{program.Stage}.bin"),
                        bytes: program.StageMetadata);
                }

                try
                {
                    var instructions = Rdna2ScalarCompiler.Decode(code: program.Code);

                    report.WriteLine(
                        value:
                        $"    scalar diagnostic subset accepted {instructions.Count} instructions; not a host shader");
                }
                catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
                {
                    report.WriteLine(value: $"    scalar diagnostic boundary: {exception.Message}");
                }
            }
        }
        catch (Exception exception) when (exception is InvalidDataException
                                              or IOException
                                              or ArgumentException
                                              or NotSupportedException
                                              or OverflowException)
        {
            report.WriteLine(value: $"  shader inspection refused: {exception.Message}");
        }
    }

    // Standard extended DXBC signatures. This is diagnostic parsing, not a
    // declaration that an arbitrary signature can be translated or bound.
    private static void WriteExtendedSignatureEvidence(
        TextWriter report,
        ShaderPart part)
    {
        const int recordSize = 32;
        const int maximumElements = 128;
        var data = part.Data.Span;

        if (data.Length < 8)
        {
            report.WriteLine(value: $"  {part.FourCc}: truncated signature header.");

            return;
        }

        var count = BinaryPrimitives.ReadUInt32LittleEndian(source: data);
        var start = BinaryPrimitives.ReadUInt32LittleEndian(source: data[4..]);

        if (count > maximumElements || start != 8 || 8L + count * (long)recordSize > data.Length)
        {
            report.WriteLine(value: $"  {part.FourCc}: unsupported signature table (count={count}, start={start}).");

            return;
        }

        var tableEnd = 8 + (int)count * recordSize;

        report.WriteLine(value: $"  {part.FourCc}: elements={count}.");

        for (var index = 0; index < count; index++)
        {
            var entry = data.Slice(
                start: 8 + index * recordSize,
                length: recordSize);

            var nameOffset = BinaryPrimitives.ReadUInt32LittleEndian(source: entry[4..]);

            if (nameOffset < tableEnd || nameOffset >= data.Length)
            {
                report.WriteLine(value: $"    element[{index}]: invalid semantic offset.");

                continue;
            }

            var nameBytes = data[(int)nameOffset..];
            var end = nameBytes.IndexOf(value: (byte)0);

            if (end is < 1 or > 128)
            {
                report.WriteLine(value: $"    element[{index}]: invalid semantic name extent.");

                continue;
            }

            var name = Encoding.ASCII.GetString(bytes: nameBytes[..end]);

            if (name.Any(predicate: static character => !char.IsAsciiLetterOrDigit(c: character) && character != '_'))
            {
                report.WriteLine(value: $"    element[{index}]: invalid semantic name characters.");

                continue;
            }

            report.WriteLine(
                value: $"    element[{index}]: {name}{BinaryPrimitives.ReadUInt32LittleEndian(source: entry[8..])}; "
                + $"stream={BinaryPrimitives.ReadUInt32LittleEndian(source: entry)}; system={BinaryPrimitives.ReadUInt32LittleEndian(source: entry[12..])}; "
                + $"component={BinaryPrimitives.ReadUInt32LittleEndian(source: entry[16..])}; register={BinaryPrimitives.ReadUInt32LittleEndian(source: entry[20..])}; "
                + $"mask=0x{entry[index: 24]:X2}; used=0x{entry[index: 25]:X2}; precision={BinaryPrimitives.ReadUInt32LittleEndian(source: entry[28..])}.");
        }
    }

    private static void WriteFixedStateEvidence(
        TextWriter report,
        PipelineStateRecord record)
    {
        var bytes = record.Bytes.AsSpan();

        switch (record.Kind)
        {
            case 16 when bytes.Length == 8:

                report.WriteLine(
                    value: $"  DSV pipeline format={BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[4..])}.");

                break;

            case 21 when bytes.Length == 64:

                report.WriteLine(
                    value: $"  depthEnable={BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[4..])}; "
                    + $"depthWriteMask={BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[8..])}; "
                    + $"depthFunc={BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[12..])}; "
                    + $"stencilEnable={BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[16..])}; "
                    + $"depthBoundsEnable={BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[56..])}.");

                report.WriteLine(
                    value: $"  stencilReadMask=0x{bytes[index: 20]:X2}; stencilWriteMask=0x{bytes[index: 21]:X2}; "
                    + $"frontFail={BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[24..])}; "
                    + $"frontDepthFail={BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[28..])}; "
                    + $"frontPass={BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[32..])}; "
                    + $"frontFunc={BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[36..])}; "
                    + $"backFail={BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[40..])}; "
                    + $"backDepthFail={BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[44..])}; "
                    + $"backPass={BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[48..])}; "
                    + $"backFunc={BinaryPrimitives.ReadUInt32LittleEndian(source: bytes[52..])}.");

                break;
        }
    }

    private static void VerifyDrawEvidence()
    {
        MeshPrimitivePacking.VerifyContract();

        using var report = new StringWriter(formatProvider: CultureInfo.InvariantCulture);

        var state = new RecordedCommandState { Topology = 4 };

        WriteDrawEvidence(
            report: report,
            state: state,
            directory: null);

        var output = report.ToString();

        if (!output.Contains(
                value: "topology=4",
                comparisonType: StringComparison.Ordinal)
            || !output.Contains(
                value: "no retained graphics pipeline",
                comparisonType: StringComparison.Ordinal))
        {
            throw new InvalidOperationException(message: "First-draw evidence regression failed.");
        }

        report
            .GetStringBuilder()
            .Clear();

        // Minimal valid, empty DXBC container. It must not be treated as executable.
        var bytes = new byte[32];

        "DXBC"u8.CopyTo(destination: bytes);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: bytes.AsSpan(start: 24),
            value: 32);

        var hash = Convert.ToHexString(inArray: SHA256.HashData(source: bytes));

        WriteShaderEvidence(
            report: report,
            shader: new PipelineShader(
                Stage: 1,
                Hash: hash,
                Container: new ComputeShaderContainer(bytes: bytes)),
            directory: null);

        if (!report
                .ToString()
                .Contains(
                    value: "native programs=0",
                    comparisonType: StringComparison.Ordinal))
        {
            throw new InvalidOperationException(message: "First-draw shader evidence regression failed.");
        }

        report
            .GetStringBuilder()
            .Clear();

        var signature = new byte[49];

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: signature,
            value: 1);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: signature.AsSpan(start: 4),
            value: 8);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: signature.AsSpan(start: 12),
            value: 40);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: signature.AsSpan(start: 24),
            value: 3);

        signature[32] = 7;
        signature[33] = 7;

        "POSITION"u8.CopyTo(destination: signature.AsSpan(start: 40));

        WriteExtendedSignatureEvidence(
            report: report,
            part: new ShaderPart(
                FourCc: "ISG1",
                Offset: 0,
                Data: signature));

        if (!report
                .ToString()
                .Contains(
                    value: "POSITION0;",
                    comparisonType: StringComparison.Ordinal))
        {
            throw new InvalidOperationException(message: "Extended shader signature evidence regression failed.");
        }

        report
            .GetStringBuilder()
            .Clear();

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: signature.AsSpan(start: 12),
            value: uint.MaxValue);

        WriteExtendedSignatureEvidence(
            report: report,
            part: new ShaderPart(
                FourCc: "ISG1",
                Offset: 0,
                Data: signature));

        if (!report
                .ToString()
                .Contains(
                    value: "invalid semantic offset",
                    comparisonType: StringComparison.Ordinal))
        {
            throw new InvalidOperationException(message: "Extended shader signature bounds regression failed.");
        }

        Console.WriteLine(value: "[graphics-probe] R9 extended signature evidence and bounds passed (CPU only).");

        Console.WriteLine(
            value: "[graphics-probe] R9 blocked-draw metadata and shader classification passed (CPU only).");

        VerifyVertexFetchExtent();
        VerifySourcePlanning();
        VerifyVertexInputLayout();
    }
}
