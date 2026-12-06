// /*
//  * @file LogicalVccExecutionProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\LogicalVccExecutionProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file LogicalVccExecutionProbe.cs
 * @description Runs authored Wave32 and Wave64 mask fixtures on D3D12 and compares every output word.
 * @author Damon William
 * @date 2026-12-04
 * SPDX-License-Identifier: GPL-3.0-or-later
 */

using System.Runtime.InteropServices;
using IraRationis.Graphics.Descriptors;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Shaders.Native;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyLogicalVccGpu(
        nint queue)
    {
        foreach (var wave64 in new[] { false, true })
        {
            var source = WaveRegisterCompiler.Lower(
                code: LogicalVccProbe.Code(wave64: wave64),
                wave64: wave64,
                vgprs: LogicalVccProbe.VectorRegisters);

            nint root = 0, pipeline = 0;

            try
            {
                try
                {
                    CreateDescriptorComputePipeline(
                        root: out root,
                        pipeline: out pipeline,
                        source: source);
                }
                catch (Exception exception)
                {
                    // These are small authored fixtures, not guest shader source.
                    // Keep the exact failed compiler input in the validation log.
                    Console.Error.WriteLine(
                        value:
                        $"[graphics-probe] DGTE wave{(wave64 ? 64 : 32)} HLSL/PSO creation failed: {exception.Message}");

                    var lines = source.Split(separator: '\n');

                    for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
                    {
                        Console.Error.WriteLine(value: $"[wave-hlsl] {lineIndex + 1:D4}: {lines[lineIndex]}");
                    }

                    throw;
                }

                foreach (var equality in new[] { false, true })
                {
                    var input = LogicalVccProbe.Input(
                        wave64: wave64,
                        equality: equality);

                    var expected = LogicalVccProbe.Expected(
                        wave64: wave64,
                        input: input);

                    VerifyLogicalVccDispatch(
                        queue: queue,
                        root: root,
                        pipeline: pipeline,
                        input: input,
                        expected: expected);
                }
            }
            finally
            {
                ReleaseHostObject(value: pipeline);
                ReleaseHostObject(value: root);
            }

            Console.WriteLine(
                value:
                $"[graphics-probe] DGTE logical wave{(wave64 ? 64 : 32)} mask/branch/select readback verified; fixtures=2; guest execution=False.");
        }
    }

    private static void VerifyLogicalVccDispatch(
        nint queue,
        nint root,
        nint pipeline,
        ReadOnlySpan<uint> input,
        ReadOnlySpan<uint> expected)
    {
        const int inputOffset = 256;
        var inputBytes = checked(input.Length * sizeof(uint));
        var outputBytes = checked(expected.Length * sizeof(uint));
        var resetOffset = checked(inputOffset + inputBytes);
        var data = new byte[checked(resetOffset + outputBytes)];

        MemoryMarshal
            .AsBytes(span: input)
            .CopyTo(
                destination: data.AsSpan(
                    start: inputOffset,
                    length: inputBytes));

        // Nonzero poison detects skipped dispatches and incomplete output writes.
        data
            .AsSpan(
                start: resetOffset,
                length: outputBytes)
            .Fill(value: 0xcd);

        nint output = 0, readback = 0;
        var submitted = false;
        var completed = false;

        try
        {
            var description = HostBufferDescription(bytes: (ulong)outputBytes);
            description.Flags = 4;

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: description,
                    heapKind: 1,
                    state: 0,
                    output: &output),
                operation: "Logical mask output");

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: (ulong)outputBytes),
                    heapKind: 3,
                    state: CopyDestination,
                    output: &readback),
                operation: "Logical mask readback");

            RequireHostObject(
                value: output,
                name: "Logical mask output");

            RequireHostObject(
                value: readback,
                name: "Logical mask readback");

            using var utility = AcquireUtilityContext(
                uploadBytes: (ulong)data.Length,
                descriptorCount: DescriptorTableCache.DescriptorsPerTable,
                versioned: true);

            utility.PrepareVersionedUpload(data: data);
            var catalog = new DescriptorBindingCatalog(capacity: 2);

            var uploadIdentity = catalog.Register(
                id: 1,
                length: (ulong)data.Length,
                writable: false);

            var outputIdentity = catalog.Register(
                id: 2,
                length: (ulong)outputBytes,
                writable: true);

            var table = new ComputeBufferTable(
                Constant: new BufferDescriptor(
                    Resource: uploadIdentity,
                    Kind: BufferViewKind.Constant,
                    Offset: 0,
                    Length: 256),
                Input: new BufferDescriptor(
                    Resource: uploadIdentity,
                    Kind: BufferViewKind.ShaderResource,
                    Offset: inputOffset,
                    Length: (ulong)inputBytes),
                Output: new BufferDescriptor(
                    Resource: outputIdentity,
                    Kind: BufferViewKind.UnorderedAccess,
                    Offset: 0,
                    Length: (ulong)outputBytes));

            catalog.Validate(table: table);

            var heap = (ID3D12DescriptorHeap*)utility.Heap;
            var cpu = heap->GetCPUDescriptorHandleForHeapStart();
            var gpu = heap->GetGPUDescriptorHandleForHeapStart();
            var increment = _host->GetDescriptorHandleIncrementSize(DescriptorHeapType: 0);

            if (cpu.ptr == 0 || gpu.ptr == 0 || increment == 0)
            {
                throw new InvalidOperationException(message: "Logical mask descriptor handles unavailable.");
            }

            MaterializeTable(
                cpu: cpu,
                increment: increment,
                upload: utility.Upload,
                output: output,
                table: table);

            var list = (ID3D12GraphicsCommandList*)utility.List;

            TransitionHostResource(
                list: utility.List,
                resource: output,
                before: 0,
                after: CopyDestination);

            list->CopyBufferRegion(
                pDstBuffer: (ID3D12Resource*)output,
                DstOffset: 0,
                pSrcBuffer: (ID3D12Resource*)utility.Upload,
                SrcOffset: (ulong)resetOffset,
                NumBytes: (ulong)outputBytes);

            TransitionHostResource(
                list: utility.List,
                resource: output,
                before: CopyDestination,
                after: 8);

            list->SetDescriptorHeaps(
                NumDescriptorHeaps: 1,
                ppDescriptorHeaps: &heap);

            list->SetPipelineState(pPipelineState: (ID3D12PipelineState*)pipeline);
            list->SetComputeRootSignature(pRootSignature: (ID3D12RootSignature*)root);

            list->SetComputeRootDescriptorTable(
                RootParameterIndex: 0,
                BaseDescriptor: gpu);

            list->Dispatch(
                ThreadGroupCountX: 1,
                ThreadGroupCountY: 1,
                ThreadGroupCountZ: 1);

            TransitionHostResource(
                list: utility.List,
                resource: output,
                before: 8,
                after: CopySource);

            list->CopyBufferRegion(
                pDstBuffer: (ID3D12Resource*)readback,
                DstOffset: 0,
                pSrcBuffer: (ID3D12Resource*)output,
                SrcOffset: 0,
                NumBytes: (ulong)outputBytes);

            submitted = true;

            try
            {
                utility.SubmitAndWait(queue: queue);
                completed = true;
            }
            catch (Exception exception)
            {
                // Retain resources and descriptors if completion cannot be established.
                Environment.FailFast(
                    message: "Logical mask GPU completion is unproven.",
                    exception: exception);
            }

            if (!completed)
            {
                throw new InvalidOperationException(message: "Logical mask GPU completion is unproven.");
            }

            var range = new HostRange { End = (nuint)outputBytes };
            var noWrite = default(HostRange);
            void* mapped = null;

            var map = (delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void**, int>)Slot(
                value: readback,
                index: 8);

            var unmap = (delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void>)Slot(
                value: readback,
                index: 9);

            CheckHostResult(
                resultCode: map(
                    readback,
                    0,
                    &range,
                    &mapped),
                operation: "Logical mask readback map");

            try
            {
                if (mapped == null
                    || !new ReadOnlySpan<uint>(
                        pointer: mapped,
                        length: expected.Length).SequenceEqual(other: expected))
                {
                    throw new InvalidOperationException(
                        message: "Logical mask GPU output differs from authored CPU reference.");
                }
            }
            finally
            {
                unmap(
                    readback,
                    0,
                    &noWrite);
            }
        }
        finally
        {
            if (submitted && !completed)
            {
                Environment.FailFast(message: "Logical mask GPU completion is unproven; refusing resource release.");
            }

            ReleaseHostObject(value: readback);
            ReleaseHostObject(value: output);
        }
    }
}
