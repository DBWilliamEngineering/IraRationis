/*
 * @file NativeBufferStoreProbe.cs
 * @description Replays captured buffer stores against bounded, authored resources.
 * @author Damon William
 * @date 2026-12-04
 * @details Checks the whole buffer before and after normal guest command submission, including words outside the UAV view.
 */

using System.Runtime.InteropServices;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.RootSignatures;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Compute.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const string ScalarStoreProbeRoot = "6D7FD31D026631AB5C796B657D85159D02FA2ECB33A912BA8B2C1C88A1AD6159.root.bin";
    private const string IndexedStoreProbeRoot = "16A3165714A35EEA5D1771E8F422D254FE331DD9B8A262FAF6D70C5B1134849D.root.bin";
    private const string ScalarStoreProbeShader = "DAD88F4FE4DBD9D62C55DACFDEC03EB1030B46801492DDB6EA7639967C90930A.cdxil";
    private const string IndexedStoreProbeShader = "A483B272C6437729BC7A21586282A756697DB28A7AA17819A23CAC1749ED99DD.cdxil";
    private const string ZeroArgsProbeShader = "B9E54B4503810B68EC14AF53EA0E523129F24951EB26055C660209CA21AD601C.cdxil";
    private const string DispatchArgsProbeShader = "CBCAC8D4E1C0E11B7542C66A3D51E4B3287F09AEA031BFE6DB9360D2C6ECACB4.cdxil";
    private const uint BufferStoreProbeCanary = 0xA5B6C7D8;
    private const int BufferStoreProbeWords = 128;
    private const int BufferStoreProbeFirstElement = 3;
    private const uint BufferStoreProbeElementCount = 77;
    private const uint BufferStoreProbeGroups = 2;

    private static void VerifyNativeBufferStoreReplay(nint queue, nint allocator)
    {
        var fixtureDirectory = Environment.GetEnvironmentVariable("IRX_BUFFER_STORE_PROBE_DIR");

        if (string.IsNullOrWhiteSpace(fixtureDirectory))
        {
            return;
        }

        var scalarRoot =
            ReadBufferStoreProbeFile(fixtureDirectory, ScalarStoreProbeRoot, MaximumRootSignatureBytes);

        var indexedRoot =
            ReadBufferStoreProbeFile(fixtureDirectory, IndexedStoreProbeRoot, MaximumRootSignatureBytes);

        var scalar = ReadBufferStoreProbeFile(fixtureDirectory, ScalarStoreProbeShader,
            NativeBufferStoreCompiler.MaximumContainerBytes);

        var indexed = ReadBufferStoreProbeFile(fixtureDirectory, IndexedStoreProbeShader,
            NativeBufferStoreCompiler.MaximumContainerBytes);

        var zeroArgs = ReadBufferStoreProbeFile(fixtureDirectory, ZeroArgsProbeShader,
            NativeBufferStoreCompiler.MaximumContainerBytes);

        var dispatchArgs = ReadBufferStoreProbeFile(fixtureDirectory, DispatchArgsProbeShader,
            NativeBufferStoreCompiler.MaximumContainerBytes);

        var alternateRoot = SerializeBufferStoreProbeRoot(1);
        var ambiguousRange = SerializeBufferStoreProbeRoot(2);

        if (!RootDescriptorResolver.HasSingleComputeUavTable(alternateRoot, 0, null) ||
            RootDescriptorResolver.HasSingleComputeUavTable(ambiguousRange, 0, null) ||
            RootDescriptorResolver.HasSingleComputeUavTable(scalarRoot, 0, NativeBufferStorePlan.CountRootSlot) ||
            RootDescriptorResolver.HasSingleComputeUavTable(indexedRoot, 0, null))
        {
            throw new InvalidOperationException("Native buffer store root layout regression failed.");
        }

        VerifyNativeBufferStoreFixture(queue, allocator, scalarRoot, scalar, DXGI_FORMAT.DXGI_FORMAT_R32_UINT,
            1, null, [0]);
        VerifyNativeBufferStoreFixture(queue, allocator, alternateRoot, scalar, DXGI_FORMAT.DXGI_FORMAT_R32_UINT,
            1, null, [0]);
        VerifyNativeBufferStoreFixture(queue, allocator, indexedRoot, indexed, DXGI_FORMAT.DXGI_FORMAT_R32_UINT,
            BufferStoreProbeGroups, BufferStoreProbeElementCount, []);
        VerifyNativeBufferStoreFixture(queue, allocator, scalarRoot, zeroArgs, DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS,
            1, null, [0, 0, 0, 0]);
        VerifyNativeBufferStoreFixture(queue, allocator, scalarRoot, dispatchArgs, DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS,
            1, null, [0, 1, 1]);

        Console.WriteLine("[graphics-probe] Native buffer stores: two captured meshlet clears, two argument seeds, alternate root layout, and exact submission output passed (CPU-backed).");
    }

    private static byte[] ReadBufferStoreProbeFile(string directory, string name, int maximumBytes)
    {
        var file = new FileInfo(Path.Combine(directory, name));

        if (!file.Exists || file.Length is <= 0 || file.Length > maximumBytes)
        {
            throw new InvalidDataException($"Native buffer store fixture missing or too large: {file.FullName}");
        }

        return File.ReadAllBytes(file.FullName);
    }

    private static byte[] SerializeBufferStoreProbeRoot(uint descriptors)
    {
        var range = new D3D12_DESCRIPTOR_RANGE1
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_UAV,
            NumDescriptors = descriptors,
            BaseShaderRegister = 7,
            RegisterSpace = 2,
            OffsetInDescriptorsFromTableStart = 3
        };

        var parameter = new D3D12_ROOT_PARAMETER1
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE
        };

        parameter.Anonymous.DescriptorTable = new D3D12_ROOT_DESCRIPTOR_TABLE1
        {
            NumDescriptorRanges = 1,
            pDescriptorRanges = &range
        };

        var description = new D3D12_VERSIONED_ROOT_SIGNATURE_DESC
        {
            Version = D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1_1
        };

        description.Anonymous.Desc_1_1 = new D3D12_ROOT_SIGNATURE_DESC1
        {
            NumParameters = 1,
            pParameters = &parameter
        };

        nint blob = 0, errors = 0;

        try
        {
            CheckHostResult(SerializeWorkbenchRoot(&description, &blob, &errors), "buffer store probe root serialization");
            RequireHostObject(blob, "buffer store probe root blob");

            return ReadShaderBlob(blob, MaximumRootSignatureBytes);
        }
        finally
        {
            ReleaseHostObject(errors);
            ReleaseHostObject(blob);
        }
    }

    private static void VerifyNativeBufferStoreFixture(nint queue, nint allocator, byte[] rootBytes, byte[] shader,
        DXGI_FORMAT format, uint groups, uint? count, ReadOnlySpan<uint> literalWords)
    {
        nint resource = 0, root = 0, pipeline = 0, list = 0;

        try
        {
            var resourceDescription = HostBufferDescription(BufferStoreProbeWords * sizeof(uint));

            resourceDescription.Flags = (uint)D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
            resource = CreateTransferProbeResource(resourceDescription);

            var address = ((ResourceObject*)resource)->Address;

            Span<uint> expected = stackalloc uint[BufferStoreProbeWords];

            expected.Fill(BufferStoreProbeCanary);

            WriteGuestBufferWords(address, expected);

            var rootId = RootSignatureId;
            var pipelineId = PipelineId;

            delegate* unmanaged[Stdcall]<nint, uint, byte*, nuint, Guid*, nint*, int> createRoot = &CreateRootSignature;

            fixed (byte* signature = rootBytes)
            fixed (byte* code = shader)
            {
                CheckHostResult(createRoot(0, 0, signature, (nuint)rootBytes.Length, &rootId, &root),
                    "buffer store probe guest root");
                RequireHostObject(root, "buffer store probe guest root");
                var description = new ComputeDescription { Root = root, Code = code, Size = (nuint)shader.Length };
                CheckHostResult(CreateComputePipelineCore(&description, 0, &pipelineId, &pipeline),
                    "buffer store probe guest pipeline");
                RequireHostObject(pipeline, "buffer store probe guest pipeline");
            }

            var tableStorage = stackalloc byte[RawCoalescingViewBytes];
            var table = (ulong)(nuint)tableStorage;

            var view = new D3D12_UNORDERED_ACCESS_VIEW_DESC
            {
                Format = format,
                ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_BUFFER
            };

            view.Anonymous.Buffer.FirstElement = BufferStoreProbeFirstElement;
            view.Anonymous.Buffer.NumElements = count.HasValue
                ? BufferStoreProbeElementCount + 1
                : (uint)literalWords.Length;

            view.Anonymous.Buffer.Flags = format == DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS
                ? D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_RAW
                : D3D12_BUFFER_UAV_FLAGS.D3D12_BUFFER_UAV_FLAG_NONE;

            RecordDescriptor(RawCoalescingUavToken, 0, table, resource, 0, (uint*)&view,
                RawCoalescingViewBytes / sizeof(uint));

            var listId = HostListId;

            CheckHostResult(NewList(0, (uint)D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT,
                allocator, 0, &listId, &list), "buffer store probe command list");

            RequireHostObject(list, "buffer store probe command list");
            BindPipelineCore(list, pipeline);
            BindRootCore(list, root, true);
            BindTableCore(list, 0, table, true);

            if (count is { } elements)
            {
                BindConstantsCore(list, NativeBufferStorePlan.CountRootSlot, 1, &elements, 1, true);

                if (TryReadBufferStoreCount(StateFor(list).Compute, true, out _))
                {
                    throw new InvalidOperationException("Native buffer store accepted an unwritten count word.");
                }

                BindConstantsCore(list, NativeBufferStorePlan.CountRootSlot, 1, &elements, 0, true);
            }

            if (!TryRecordColorLutCompute(list, groups, 1, 1))
            {
                throw new InvalidOperationException("Native buffer store fixture was refused while recording.");
            }

            RequireBufferStoreProbeOutput(address, expected, "before submission");

            if (count.HasValue)
            {
                var laterCount = 1U;

                BindConstantsCore(list, NativeBufferStorePlan.CountRootSlot, 1, &laterCount, 0, true);

                expected.Slice(BufferStoreProbeFirstElement, (int)count.Value).Clear();
            }
            else
            {
                literalWords.CopyTo(expected[BufferStoreProbeFirstElement..]);
            }

            delegate* unmanaged[Stdcall]<nint, int> close = &CloseList;

            CheckHostResult(close(list), "buffer store probe close");
            SubmitWithCommandMemory(queue, list, Host(list));
            RequireBufferStoreProbeOutput(address, expected, "after submission");
        }
        finally
        {
            ReleaseProbe(ref list);
            ReleaseProbe(ref pipeline);
            ReleaseProbe(ref root);
            ReleaseProbe(ref resource);
        }
    }

    private static void RequireBufferStoreProbeOutput(ulong address, ReadOnlySpan<uint> expected, string phase)
    {
        Span<uint> actual = stackalloc uint[BufferStoreProbeWords];

        if (!TryReadGuestMemory(address, MemoryMarshal.AsBytes(actual)) || !actual.SequenceEqual(expected))
        {
            throw new InvalidOperationException($"Native buffer store probe found incorrect words {phase}.");
        }
    }
}
