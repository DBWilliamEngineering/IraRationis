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
    private static void VerifyLogicalVccGpu(nint queue)
    {
        foreach (var wave64 in new[] { false, true })
        {
            var source = WaveRegisterCompiler.Lower(LogicalVccProbe.Code(wave64), wave64,
                LogicalVccProbe.VectorRegisters);
            nint root = 0, pipeline = 0;

            try
            {
                try
                {
                    CreateDescriptorComputePipeline(out root, out pipeline, source);
                }
                catch (Exception exception)
                {
                    // These are small authored fixtures, not guest shader source.
                    // Keep the exact failed compiler input in the validation log.
                    Console.Error.WriteLine($"[graphics-probe] DGTE wave{(wave64 ? 64 : 32)} HLSL/PSO creation failed: {exception.Message}");
                    var lines = source.Split('\n');

                    for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
                    {
                        Console.Error.WriteLine($"[wave-hlsl] {lineIndex + 1:D4}: {lines[lineIndex]}");
                    }

                    throw;
                }

                foreach (var equality in new[] { false, true })
                {
                    var input = LogicalVccProbe.Input(wave64, equality);
                    var expected = LogicalVccProbe.Expected(wave64, input);
                    VerifyLogicalVccDispatch(queue, root, pipeline, input, expected);
                }
            }
            finally
            {
                ReleaseHostObject(pipeline);
                ReleaseHostObject(root);
            }

            Console.WriteLine($"[graphics-probe] DGTE logical wave{(wave64 ? 64 : 32)} mask/branch/select readback verified; fixtures=2; guest execution=False.");
        }
    }

    private static void VerifyLogicalVccDispatch(nint queue, nint root, nint pipeline,
        ReadOnlySpan<uint> input, ReadOnlySpan<uint> expected)
    {
        const int inputOffset = 256;
        var inputBytes = checked(input.Length * sizeof(uint));
        var outputBytes = checked(expected.Length * sizeof(uint));
        var resetOffset = checked(inputOffset + inputBytes);
        var data = new byte[checked(resetOffset + outputBytes)];
        MemoryMarshal.AsBytes(input).CopyTo(data.AsSpan(inputOffset, inputBytes));
        // Nonzero poison detects skipped dispatches and incomplete output writes.
        data.AsSpan(resetOffset, outputBytes).Fill(0xcd);
        nint output = 0, readback = 0;
        var submitted = false;
        var completed = false;

        try
        {
            var description = HostBufferDescription((ulong)outputBytes);
            description.Flags = 4;
            CheckHostResult(CreateHostResource(description, 1, 0, &output), "Logical mask output");
            CheckHostResult(CreateHostResource(HostBufferDescription((ulong)outputBytes), 3, CopyDestination, &readback),
                "Logical mask readback");
            RequireHostObject(output, "Logical mask output");
            RequireHostObject(readback, "Logical mask readback");

            using var utility = AcquireUtilityContext((ulong)data.Length, DescriptorTableCache.DescriptorsPerTable, true);
            utility.PrepareVersionedUpload(data);
            var catalog = new DescriptorBindingCatalog(2);
            var uploadIdentity = catalog.Register(1, (ulong)data.Length, false);
            var outputIdentity = catalog.Register(2, (ulong)outputBytes, true);
            var table = new ComputeBufferTable(
                new BufferDescriptor(uploadIdentity, BufferViewKind.Constant, 0, 256),
                new BufferDescriptor(uploadIdentity, BufferViewKind.ShaderResource, inputOffset, (ulong)inputBytes),
                new BufferDescriptor(outputIdentity, BufferViewKind.UnorderedAccess, 0, (ulong)outputBytes));
            catalog.Validate(table);

            var heap = (ID3D12DescriptorHeap*)utility.Heap;
            var cpu = heap->GetCPUDescriptorHandleForHeapStart();
            var gpu = heap->GetGPUDescriptorHandleForHeapStart();
            var increment = _host->GetDescriptorHandleIncrementSize(0);

            if (cpu.ptr == 0 || gpu.ptr == 0 || increment == 0)
            {
                throw new InvalidOperationException("Logical mask descriptor handles unavailable.");
            }

            MaterializeTable(cpu, increment, utility.Upload, output, table);
            var list = (ID3D12GraphicsCommandList*)utility.List;
            TransitionHostResource(utility.List, output, 0, CopyDestination);
            list->CopyBufferRegion((ID3D12Resource*)output, 0, (ID3D12Resource*)utility.Upload,
                (ulong)resetOffset, (ulong)outputBytes);
            TransitionHostResource(utility.List, output, CopyDestination, 8);
            list->SetDescriptorHeaps(1, &heap);
            list->SetPipelineState((ID3D12PipelineState*)pipeline);
            list->SetComputeRootSignature((ID3D12RootSignature*)root);
            list->SetComputeRootDescriptorTable(0, gpu);
            list->Dispatch(1, 1, 1);
            TransitionHostResource(utility.List, output, 8, CopySource);
            list->CopyBufferRegion((ID3D12Resource*)readback, 0, (ID3D12Resource*)output, 0, (ulong)outputBytes);
            submitted = true;

            try
            {
                utility.SubmitAndWait(queue);
                completed = true;
            }
            catch (Exception exception)
            {
                // Retain resources and descriptors if completion cannot be established.
                Environment.FailFast("Logical mask GPU completion is unproven.", exception);
            }

            if (!completed)
            {
                throw new InvalidOperationException("Logical mask GPU completion is unproven.");
            }

            var range = new HostRange { End = (nuint)outputBytes };
            var noWrite = default(HostRange);
            void* mapped = null;
            var map = (delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void**, int>)Slot(readback, 8);
            var unmap = (delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void>)Slot(readback, 9);
            CheckHostResult(map(readback, 0, &range, &mapped), "Logical mask readback map");

            try
            {
                if (mapped == null || !new ReadOnlySpan<uint>(mapped, expected.Length).SequenceEqual(expected))
                {
                    throw new InvalidOperationException("Logical mask GPU output differs from authored CPU reference.");
                }
            }
            finally
            {
                unmap(readback, 0, &noWrite);
            }
        }
        finally
        {
            if (submitted && !completed)
            {
                Environment.FailFast("Logical mask GPU completion is unproven; refusing resource release.");
            }

            ReleaseHostObject(readback);
            ReleaseHostObject(output);
        }
    }
}
