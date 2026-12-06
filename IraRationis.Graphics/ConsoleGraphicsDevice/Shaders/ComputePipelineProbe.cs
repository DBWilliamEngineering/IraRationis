// /*
//  * @file ComputePipelineProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\ComputePipelineProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Security.Cryptography;
using IraRationis.Graphics.Shaders.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyComputeCaptureBlobs()
    {
        var directory = Path.Combine(
            path1: Path.GetTempPath(),
            path2: $"irx-compute-probe-{Guid.NewGuid():N}");

        Directory.CreateDirectory(path: directory);

        try
        {
            using var report = new StringWriter();
            byte[] bytes = [1, 2, 3, 4];
            var hash = Convert.ToHexString(inArray: SHA256.HashData(source: bytes));

            WriteBoundedComputeBlob(
                report: report,
                directory: directory,
                label: "shader",
                extension: ".cdxil",
                bytes: bytes);

            WriteBoundedComputeBlob(
                report: report,
                directory: directory,
                label: "root",
                extension: ".bin",
                bytes: ReadOnlySpan<byte>.Empty);

            WriteBoundedComputeBlob(
                report: report,
                directory: directory,
                label: "oversize",
                extension: ".bin",
                bytes: new byte[MaximumComputeCaptureBytes + 1]);

            if (Directory.GetFiles(path: directory)
                    .Length
                != 1
                || !File
                    .ReadAllBytes(
                        path: Path.Combine(
                            path1: directory,
                            path2: $"shader-{hash}.cdxil"))
                    .AsSpan()
                    .SequenceEqual(other: bytes))
            {
                throw new InvalidOperationException(
                    message: "Compute capture bounds or retained blob identity failed.");
            }

            Console.Error.WriteLine(
                value: "[graphics-probe] Bounded compute capture identity and rejection passed (CPU only).");
        }
        finally
        {
            Directory.Delete(
                path: directory,
                recursive: true);
        }
    }

    internal static void VerifyComputePipelineAbi(
        nint device)
    {
        VerifyComputeCaptureBlobs();

        var createRoot = (delegate* unmanaged[Stdcall]<nint, uint, byte*, nuint, Guid*, nint*, int>)Slot(
            value: device,
            index: 16);

        var create = (delegate* unmanaged[Stdcall]<nint, ComputeDescription*, Guid*, nint*, int>)Slot(
            value: device,
            index: 11);

        var createX =
            (delegate* unmanaged[Stdcall]<nint, ComputeDescription*, uint, void*, Guid*, nint*, int>)Slot(
                value: device,
                index: 62);

        var rootId = RootSignatureId;
        var pipelineId = PipelineId;
        var invalidId = Guid.Empty;
        var bytes = stackalloc byte[4] { 1, 2, 3, 4 };
        var root = (nint)0;
        var first = (nint)0;
        var second = (nint)0;
        var queried = (nint)0;

        try
        {
            if (createRoot(
                    device,
                    0,
                    bytes,
                    4,
                    &rootId,
                    &root)
                != 0
                || root == 0)
            {
                throw new InvalidOperationException(message: "Compute probe root creation failed.");
            }

            var description = new ComputeDescription { Root = root, Code = bytes, Size = 4 };

            if (create(
                    device,
                    &description,
                    &pipelineId,
                    &first)
                != 0
                || first == 0
                || createX(
                    device,
                    &description,
                    0,
                    null,
                    &pipelineId,
                    &second)
                != 0
                || second == 0
                || first == second)
            {
                throw new InvalidOperationException(message: "Compute creation ABI failed.");
            }

            bytes[0] = 99;

            lock (PipelineGate)
            {
                var firstPipeline = ComputePipelines[key: first];
                var secondPipeline = ComputePipelines[key: second];

                if (!ReferenceEquals(
                        objA: firstPipeline.Shader,
                        objB: secondPipeline.Shader)
                    || firstPipeline.Shader.Bytes[0] != 1
                    || firstPipeline.Shader.References != 2)
                {
                    throw new InvalidOperationException(message: "Compute shader ownership or deduplication failed.");
                }
            }

            for (var index = 0; index < 8; index++)
            {
                if (((uint*)(first + 0x10))[index] != 0)
                {
                    throw new InvalidOperationException(
                        message: "Console pipeline packet must remain zero until implemented.");
                }
            }

            var query = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(
                value: first,
                index: 0);

            if (query(
                    first,
                    &pipelineId,
                    &queried)
                != 0
                || queried != first
                || Drop(value: queried) != 1)
            {
                throw new InvalidOperationException(message: "Pipeline QueryInterface failed.");
            }

            queried = 0;

            var rejected = (nint)123;

            if (query(
                    first,
                    &invalidId,
                    &rejected)
                != NoInterface
                || rejected != 0
                || createX(
                    device,
                    &description,
                    1,
                    null,
                    &pipelineId,
                    &rejected)
                != InvalidArgument
                || rejected != 0)
            {
                throw new InvalidOperationException(message: "Pipeline invalid argument handling failed.");
            }

            _ = Drop(value: root);

            root = 0;

            if (!IsRootSignature(value: description.Root))
            {
                throw new InvalidOperationException(message: "Pipeline did not retain its root signature.");
            }

            _ = Drop(value: first);

            first = 0;

            _ = Drop(value: second);

            second = 0;

            if (IsRootSignature(value: description.Root))
            {
                throw new InvalidOperationException(message: "Pipeline did not release its root signature.");
            }
        }
        finally
        {
            if (queried != 0)
            {
                _ = Drop(value: queried);
            }

            if (first != 0)
            {
                _ = Drop(value: first);
            }

            if (second != 0)
            {
                _ = Drop(value: second);
            }

            if (root != 0)
            {
                _ = Drop(value: root);
            }
        }
    }
}
