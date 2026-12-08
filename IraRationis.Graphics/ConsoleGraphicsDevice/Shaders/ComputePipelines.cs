// /*
//  * @file ComputePipelines.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\ComputePipelines.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using IraRationis.Graphics.Shaders.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int MaximumComputeShaderBytes = 64 * 1024 * 1024;

    private const long MaximumRetainedComputeBytes = 512L * 1024 * 1024;

    private static readonly Guid PipelineId = new(g: "765a30f3-f624-4c6f-a828-ace948622445");

    private static readonly Lock PipelineGate = new();

    private static readonly Dictionary<string, ComputeShaderContainer> ComputeShaders = new();

    private static readonly Dictionary<nint, ComputePipelineState> ComputePipelines = new();

    private static long _retainedComputeBytes;

    private static long _computeCreated;

    private static nint _pipelineTable;

    private static bool IsPipeline(
        nint value)
    {
        lock (PipelineGate)
        {
            return value != 0
                && LiveObjects.TryGetValue(
                    key: value,
                    value: out var table)
                && table == _pipelineTable;
        }
    }

    private static void RegisterComputePipelineMethods(
        nint* device)
    {
        if (sizeof(ComputeDescription) != 24 || sizeof(PipelineObject) != 48)
        {
            throw new InvalidOperationException(message: "Unexpected compute pipeline ABI layout.");
        }

        _pipelineTable = (nint)ChildTable(size: 24);

        device[11] =
            (nint)(delegate* unmanaged[Stdcall]<nint, ComputeDescription*, Guid*, nint*, int>)&CreateComputePipeline;

        device[62] =
            (nint)(delegate* unmanaged[Stdcall]<nint, ComputeDescription*, uint, void*, Guid*, nint*, int>)
            &CreateComputePipelineX;
    }

    private static void ValidateComputePipelineRegistration(
        nint* device)
    {
        if (device[11]
            != (nint)(delegate* unmanaged[Stdcall]<nint, ComputeDescription*, Guid*, nint*, int>)&CreateComputePipeline
            || device[62]
            != (nint)(delegate* unmanaged[Stdcall]<nint, ComputeDescription*, uint, void*, Guid*, nint*, int>)
            &CreateComputePipelineX)
        {
            throw new InvalidOperationException(
                message: "ABI compute pipeline creation slots 0x58/0x1F0 are not registered correctly.");
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int CreateComputePipeline(
        nint self,
        ComputeDescription* description,
        Guid* iid,
        nint* output)
    {
        return CreateComputePipelineCore(
            description: description,
            extensionCount: 0,
            iid: iid,
            output: output);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int CreateComputePipelineX(
        nint self,
        ComputeDescription* description,
        uint extensionCount,
        void* extensions,
        Guid* iid,
        nint* output)
    {
        if (extensionCount == 0 || extensions != null)
        {
            return CreateComputePipelineCore(
                description: description,
                extensionCount: extensionCount,
                iid: iid,
                output: output);
        }

        if (output != null)
        {
            *output = 0;
        }

        return InvalidArgument;

        // As upstream, console shader extensions are not interpreted yet.
    }

    private static int CreateComputePipelineCore(
        ComputeDescription* description,
        uint extensionCount,
        Guid* iid,
        nint* output)
    {
        if (output != null)
        {
            *output = 0;
        }

        if (description == null
            || description->Code == null
            || description->Size == 0
            || description->Size > MaximumComputeShaderBytes)
        {
            return InvalidArgument;
        }

        if (iid == null
            || (*iid != PipelineId
                && *iid != UnknownId
                && *iid != ObjectId
                && *iid != ChildId
                && *iid != PageableId))
        {
            return NoInterface;
        }

        var root = description->Root;

        if (root != 0 && !IsRootSignature(value: root))
        {
            return InvalidArgument;
        }

        if (output == null)
        {
            return 1; // Validation only; no GPU compilation performed.
        }

        PipelineObject* pipeline = null;

        ComputeShaderContainer? shader = null;

        string? hash = null;

        var shaderRetained = false;
        var rootRetained = false;
        var published = false;

        try
        {
            var bytes = new ReadOnlySpan<byte>(
                pointer: description->Code,
                length: (int)description->Size);

            Span<byte> digest = stackalloc byte[32];

            _ = SHA256.HashData(
                source: bytes,
                destination: digest);

            hash = Convert.ToHexString(bytes: digest);

            pipeline = (PipelineObject*)NativeMemory.AllocZeroed(byteCount: (nuint)sizeof(PipelineObject));

            pipeline->Header.Table = _pipelineTable;

            pipeline->Header.References = 1;

            lock (PipelineGate)
            {
                if (!ComputeShaders.TryGetValue(
                        key: hash,
                        value: out shader))
                {
                    if (_retainedComputeBytes + bytes.Length > MaximumRetainedComputeBytes)
                    {
                        return OutOfMemory;
                    }

                    shader = new ComputeShaderContainer(bytes: bytes.ToArray());

                    ComputeShaders.Add(
                        key: hash,
                        value: shader);

                    _retainedComputeBytes += shader.Bytes.Length;
                }
                else if (!bytes.SequenceEqual(other: shader.Bytes))
                {
                    return InvalidArgument;
                }

                shader.References++;

                shaderRetained = true;

                if (root != 0)
                {
                    _ = Retain(value: root);

                    rootRetained = true;
                }

                ComputePipelines.Add(
                    key: (nint)pipeline,
                    value: new ComputePipelineState(
                        Root: root,
                        Hash: hash,
                        Shader: shader,
                        Extensions: extensionCount));

                LiveObjects[key: (nint)pipeline] = _pipelineTable;

                published = true;
            }

            *output = (nint)pipeline;

            InventoryPipelineShader(
                kind: "compute",
                hash: hash,
                bytes: shader.Bytes,
                root: root);

            CaptureGuestComputeDefinition(
                root: root,
                shader: hash,
                extensions: extensionCount);

            var created = Interlocked.Increment(location: ref _computeCreated);

            if (created <= 8 || (created & (created - 1)) == 0)
            {
                Console.WriteLine(
                    value:
                    $"[graphics] Compute pipeline #{created}: bytes={description->Size}, SHA256={hash[..16]}, extensions={extensionCount} (CPU container only; no host pipeline).");
            }

            return 0;
        }
        catch (OutOfMemoryException) when (!published)
        {
            return OutOfMemory;
        }
        finally
        {
            if (!published)
            {
                lock (PipelineGate)
                {
                    if (pipeline != null)
                    {
                        _ = ComputePipelines.Remove(key: (nint)pipeline);

                        _ = LiveObjects.TryRemove(
                            key: (nint)pipeline,
                            value: out var _);
                    }

                    if (shaderRetained && shader != null && hash != null)
                    {
                        DropShader(
                            hash: hash,
                            shader: shader);
                    }
                }

                if (rootRetained)
                {
                    _ = Drop(value: root);
                }

                if (pipeline != null)
                {
                    NativeMemory.Free(ptr: pipeline);
                }
            }
        }
    }

    // Caller holds PipelineGate.
    private static void DropShader(
        string hash,
        ComputeShaderContainer shader)
    {
        shader.References--;

        if (shader.References != 0)
        {
            return;
        }

        _ = ComputeShaders.Remove(key: hash);

        _retainedComputeBytes -= shader.Bytes.Length;
    }

    private static void ReleasePipeline(
        nint value)
    {
        ComputePipelineState? state;

        GraphicsPipelineMetadata? graphics;

        lock (PipelineGate)
        {
            _ = LiveObjects.TryRemove(
                key: value,
                value: out var _);

            if (ComputePipelines.Remove(
                    key: value,
                    value: out state))
            {
                DropShader(
                    hash: state.Hash,
                    shader: state.Shader);
            }

            if (GraphicsPipelines.Remove(
                    key: value,
                    value: out graphics))
            {
                foreach (var reference in graphics.Shaders)
                {
                    DropShader(
                        hash: reference.Hash,
                        shader: reference.Container);
                }
            }
        }

        foreach (var key in ResourcePrivateData.Keys
                     .Where(predicate: key => key.Item1 == value))
        {
            _ = ResourcePrivateData.TryRemove(
                key: key,
                value: out var _);
        }

        NativeMemory.Free(ptr: (void*)value);

        var root = state?.Root ?? graphics?.Root ?? 0;

        if (root != 0)
        {
            _ = Drop(value: root);
        }
    }
}
