// /*
//  * @file CurveLutProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\CurveLutProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Compute;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    // Authored fixture: a cubic x=t^3 segment and a quadratic x=1+3t^2
    // segment. Expected values are independent closed-form evaluations.
    // No guest executable, descriptors, or captured coefficients are required.
    private static void VerifyCurveLutGpu(
        nint queue)
    {
        VerifyCurveLutGpu(
            queue: queue,
            segments: 2);

        VerifyCurveLutGpu(
            queue: queue,
            segments: 3);
    }

    private static void VerifyCurveLutGpu(
        nint queue,
        int segments)
    {
        var width = segments == 2
            ? 17U
            : 29U;

        const uint bytes = 256;
        const double maximumAllowedTexelAbsoluteError = 0.0002;
        nint root = 0, pipeline = 0, texture = 0, readback = 0;

        try
        {
            var code = CompileHostShader(
                    source: CurveLutCompiler.CreateHostSource(
                        format: 41,
                        segments: segments),
                    profile: "cs_5_1",
                    report: Console.Out)
                ?? throw new InvalidOperationException(message: "Curve LUT probe shader failed.");

            var rootBytes = SerializeColorLutRoot()
                ?? throw new InvalidOperationException(message: "Curve LUT probe root failed.");

            var rootId = RootSignatureId;
            var pipelineId = PipelineId;
            void* native = null;

            fixed (byte* rootData = rootBytes)
            {
                var result = CreateWorkbenchRootSignature(
                    nodes: 0,
                    data: rootData,
                    size: (nuint)rootBytes.Length,
                    iid: &rootId,
                    root: &native);

                root = (nint)native;

                CheckHostResult(
                    resultCode: result,
                    operation: "Curve LUT probe root creation");

                RequireHostObject(
                    value: root,
                    name: "Curve LUT probe root");
            }

            native = null;

            fixed (byte* shader = code)
            {
                var description = new D3D12_COMPUTE_PIPELINE_STATE_DESC
                {
                    pRootSignature = (ID3D12RootSignature*)root,
                    CS = new D3D12_SHADER_BYTECODE { pShaderBytecode = shader, BytecodeLength = (nuint)code.Length }
                };

                var result = CreateWorkbenchComputePipeline(
                    description: &description,
                    iid: &pipelineId,
                    pipeline: &native);

                pipeline = (nint)native;

                CheckHostResult(
                    resultCode: result,
                    operation: "Curve LUT probe pipeline creation");

                RequireHostObject(
                    value: pipeline,
                    name: "Curve LUT probe pipeline");
            }

            var output = new ResourceDescription
            {
                Dimension = 2, Width = width, Height = 1, DepthOrArraySize = 1,
                MipLevels = 1, Format = 41, SampleCount = 1, Flags = 4
            };

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: output,
                    heapKind: 1,
                    state: 0,
                    output: &texture),
                operation: "Curve LUT probe Texture1D");

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: bytes),
                    heapKind: 3,
                    state: CopyDestination,
                    output: &readback),
                operation: "Curve LUT probe readback");

            RequireHostObject(
                value: texture,
                name: "Curve LUT probe Texture1D");

            RequireHostObject(
                value: readback,
                name: "Curve LUT probe readback");

            using var utility = AcquireUtilityContext(
                uploadBytes: CurveUploadBytes,
                descriptorCount: 2,
                versioned: true);

            var data = new byte[CurveUploadBytes];

            var parameters = MemoryMarshal.Cast<byte, uint>(
                span: data.AsSpan(
                    start: 0,
                    length: 16));

            parameters[index: 0] = BitConverter.SingleToUInt32Bits(value: 0.25f);
            parameters[index: 1] = width;
            parameters[index: 2] = BitConverter.SingleToUInt32Bits(value: 1.0f);

            ReadOnlySpan<float> curves = segments == 2
                ? [0, 0, 0, 1, 0, 1, 2, 3, 1, 1, 2, 4, 2, 3, 4, 5]
                : [0, 0, 0, 1, 0, 1, 2, 3, 1, 1, 2, 4, 2, 3, 4, 5, 4, 5, 6, 7, 5, 6, 7, 8];

            MemoryMarshal
                .AsBytes(span: curves)
                .CopyTo(destination: data.AsSpan(start: CurveDataOffset));

            utility.PrepareVersionedUpload(data: data);

            RecordCurveLutDispatch(
                utility: utility,
                outputHost: texture,
                root: root,
                pipeline: pipeline,
                format: 41,
                groupsX: 1);

            if (segments == 3)
            {
                using var ordered = new OrderedTextureUploads(queue: queue);

                using var consumer = AcquireUtilityContext(
                    uploadBytes: 0,
                    descriptorCount: 0);

                RecordCurveLutReadback(
                    list: consumer.List,
                    texture: texture,
                    readback: readback,
                    width: width,
                    rowPitch: bytes);

                var previousReuse = Interlocked.Read(location: ref _lutSegmentFencesReused);

                ordered.SubmitLutDispatch(
                    context: utility,
                    completionMessage: "[graphics-probe] Ordered curve LUT dispatch completed.");

                consumer.SubmitAndWait(queue: queue);
                ordered.CompleteAfterFence();

                if (ordered.HasPendingLutDispatch
                    || Interlocked.Read(location: ref _lutSegmentFencesReused) != previousReuse + 1)
                {
                    throw new InvalidOperationException(
                        message: "Curve LUT dispatch did not retire with its consumer fence.");
                }
            }
            else
            {
                RecordCurveLutReadback(
                    list: utility.List,
                    texture: texture,
                    readback: readback,
                    width: width,
                    rowPitch: bytes);

                utility.SubmitAndWait(queue: queue);
            }

            var read = new HostRange { End = bytes };
            var noWrite = default(HostRange);
            var mapped = (void*)null;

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
                    &read,
                    &mapped),
                operation: "Curve LUT probe map");

            var maximumObservedTexelAbsoluteError = 0.0;

            try
            {
                if (mapped == null)
                {
                    throw new InvalidOperationException(message: "Curve LUT probe readback is null.");
                }

                var result = new ReadOnlySpan<float>(
                    pointer: mapped,
                    length: (int)width);

                for (var index = 0; index < result.Length; index++)
                {
                    var x = index * 0.25;

                    var expected = x < 1.0
                        ? 3.0 * Math.Cbrt(d: x)
                        : segments == 3 && x >= 4.0
                            ? x + 1.0
                            : 2.0 + 3.0 * Math.Sqrt(d: (x - 1.0) / 3.0);

                    var actual = result[index: index];
                    var absoluteError = Math.Abs(value: actual - expected);

                    if (!float.IsFinite(f: actual) || absoluteError > maximumAllowedTexelAbsoluteError)
                    {
                        throw new InvalidOperationException(
                            message:
                            $"Curve LUT probe ({segments} segments) texel {index} expected {expected:R} and read {actual:R}. "
                            + $"Absolute error {absoluteError:R} has a limit of {maximumAllowedTexelAbsoluteError:R}.");
                    }

                    maximumObservedTexelAbsoluteError = Math.Max(
                        val1: maximumObservedTexelAbsoluteError,
                        val2: absoluteError);
                }
            }
            finally
            {
                unmap(
                    readback,
                    0,
                    &noWrite);
            }

            Console.WriteLine(
                value: $"[graphics-probe] Curve LUT GPU readback passed: {segments} segments, {width} texels. "
                + $"Maximum texel absolute error {maximumObservedTexelAbsoluteError:R} with limit {maximumAllowedTexelAbsoluteError:R}.");
        }
        finally
        {
            foreach (var value in new[] { readback, texture, pipeline, root })
            {
                if (value != 0)
                {
                    _ = HostRelease(value: value);
                }
            }
        }
    }

    private static void RecordCurveLutReadback(
        nint list,
        nint texture,
        nint readback,
        uint width,
        uint rowPitch)
    {
        TransitionHostResource(
            list: list,
            resource: texture,
            before: 0,
            after: CopySource);

        RecordHostTextureTransfer(
            list: list,
            texture: texture,
            buffer: readback,
            bufferBytes: rowPitch,
            footprint: new HostTextureTransferFootprint(
                Subresource: 0,
                Format: 41,
                Width: width,
                Height: 1,
                RowPitch: rowPitch,
                Offset: 0),
            upload: false);

        TransitionHostResource(
            list: list,
            resource: texture,
            before: CopySource,
            after: 0);
    }
}
