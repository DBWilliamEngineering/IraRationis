/*
 * @file MeshStencilDispatch.cs
 * @description Experimental native mesh execution for the captured stencil-position contract.
 * @author Damon William
 * @date 2026-11-29
 * @details Diagnostic only: does not translate material pixel effects or establish allocation coherence.
 */

using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Descriptors.Models;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Mesh;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int MeshInputLimit = 1024 * 1024;
    private static readonly Guid MeshList6Id = new("c3827890-e548-4cfa-96cf-5689a9370f80");
    private static readonly bool EnableMeshStencilProbe =
        Environment.GetEnvironmentVariable("IRX_PROBE_MESH_STENCIL") == "1";
    private static readonly Lazy<(nint Root, nint Pipeline)> MeshStencilPipeline = new(CreateMeshStencilPipeline);

    private static bool TryRecordMeshStencil(nint self, uint x, uint y, uint z)
    {
        var state = StateFor(self);
        GraphicsPipelineMetadata? metadata;
        lock (PipelineGate)
        {
            _ = GraphicsPipelines.TryGetValue(state.Pipeline, out metadata);
        }

        if (metadata == null || metadata.Root != state.Graphics.Signature || !metadata.CompleteStream ||
            metadata.Shaders.Count != 2 ||
            !metadata.Shaders.Any(static s => s.Stage == 24 && s.Hash == CapturedMeshHash) ||
            !metadata.Shaders.Any(static s => s.Stage == 2 && s.Hash == CapturedMeshPixelHash))
        {
            return false;
        }

        if (!EnableMeshStencilProbe)
        {
            return RejectMeshStencil("set IRX_PROBE_MESH_STENCIL=1 to enable the diagnostic stencil-only renderer");
        }

        if (_host == null || Host(self) == 0 || *(uint*)(self + 0x10) != 0 || x is 0 or > 65535 ||
            y != 1 || z != 1 || state.Targets.Length != 0 || state.Depth is not { } depth ||
            state.Viewports is not [var viewport] || state.Scissors is not [var scissor] ||
            state.Stencil is not { } stencil || stencil > byte.MaxValue ||
            state.MemoryBoundaries.Count >= MaximumMemoryOperations - 1 ||
            state.HostViews.Count > MaximumCommandHostViews - 4 || !IsMeshStencilState(metadata))
        {
            return RejectMeshStencil("unsupported dispatch, fixed state, attachments or command budget");
        }

        if (!state.Graphics.Tables.TryGetValue(1, out var table) ||
            !state.Graphics.Views.TryGetValue(3, out var rootView) || rootView.Kind != 1 ||
            !TryPlanMeshStencilUpload(table, rootView.Address, (int)x, out var layout))
        {
            return RejectMeshStencil("recording-time input contract");
        }

        if (!TryResolveClear(self, depth, 21, out var targetHost, out var targetView, out var targetFormat,
                out var targetResource, true) || targetFormat != 20 ||
            !IsFullEntityMaskDraw(((ResourceObject*)targetResource)->Description, viewport, scissor))
        {
            return RejectMeshStencil("depth-stencil attachment or viewport");
        }

        var generation = ((ResourceObject*)targetResource)->Generation;
        var pipeline = MeshStencilPipeline.Value;
        if (pipeline.Root == 0 || pipeline.Pipeline == 0)
        {
            return RejectMeshStencil("host mesh PSO unavailable");
        }

        var capacity = layout.Capacity;
        if ((ulong)capacity > UploadBudget || state.UploadBytes > UploadBudget - (ulong)capacity)
        {
            return RejectMeshStencil("command upload budget");
        }
        nint upload = 0, heap = 0;
        void* list6 = null;

        try
        {
            if (!CreateIndexedUiHeap(0, 2, out heap) ||
                CreateHostResource(HostBufferDescription((ulong)capacity), 2, GenericRead, &upload) < 0 || upload == 0)
            {
                return RejectMeshStencil("upload allocation or descriptor heap");
            }

            var resource = (ID3D12Resource*)upload;
            var nativeHeap = (ID3D12DescriptorHeap*)heap;
            var cpu = nativeHeap->GetCPUDescriptorHandleForHeapStart();
            var gpu = nativeHeap->GetGPUDescriptorHandleForHeapStart();
            var address = resource->GetGPUVirtualAddress();
            var increment = _host->GetDescriptorHandleIncrementSize(0);
            if (cpu.ptr == 0 || gpu.ptr == 0 || address == 0 || (address & 255) != 0 || increment == 0)
            {
                return RejectMeshStencil("invalid host descriptor or GPU address");
            }

            WriteMeshRawSrv(resource, cpu, MeshStencilUploadLayout.ConstantsAllocation, layout.GeometryBytes);
            cpu.ptr += increment;
            WriteMeshRawSrv(resource, cpu, layout.UvOffset, layout.UvBytes);

            // The command list owns both allocations until its normal reset/fence lifecycle.
            var ownedUpload = upload;
            state.HostViews.Add(upload);
            state.HostViews.Add(heap);
            state.UploadBytes += (ulong)capacity;
            upload = heap = 0;

            // Re-read and validate after the preceding segment has completed. Refuse changed lengths;
            // descriptors were sized at recording, and no snapshot is reused across submissions.
            var preparation = new MeshStencilPreparation(targetResource, generation, targetHost, ownedUpload,
                table, rootView.Address, x, layout);

            SealMemoryBoundary(self, state, null, null, meshPreparation: preparation);

            var list = Host(self);
            var commands = (ID3D12GraphicsCommandList*)list;
            var iid = MeshList6Id;
            var hr = (int)commands->QueryInterface(&iid, &list6);
            if (hr < 0 || list6 == null)
            {
                Environment.FailFast($"[graphics] Mesh stencil list6 query failed: 0x{hr:X8}.");
            }

            var dsv = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = targetView };
            TransitionHostResource(list, targetHost, 0, 0x10);
            commands->SetDescriptorHeaps(1, &nativeHeap);
            commands->SetPipelineState((ID3D12PipelineState*)pipeline.Pipeline);
            commands->SetGraphicsRootSignature((ID3D12RootSignature*)pipeline.Root);
            commands->SetGraphicsRootDescriptorTable(0, gpu);
            commands->SetGraphicsRootConstantBufferView(1, address);
            commands->RSSetViewports(1, &viewport);
            commands->RSSetScissorRects(1, &scissor);
            commands->OMSetStencilRef(stencil);
            commands->OMSetRenderTargets(0, null, false, &dsv);
            RecordHostGpuCommand(self, "Mesh stencil diagnostic DispatchMesh");
            ((ID3D12GraphicsCommandList6*)list6)->DispatchMesh(x, y, z);
            commands->OMSetRenderTargets(0, null, false, null);
            TransitionHostResource(list, targetHost, 0x10, 0);
            // Do not publish a resource-wide writer for this incomplete stencil-only translation.
            SealMemoryBoundary(self, state, null, null, meshComplete: true);
            Console.Error.WriteLine($"[graphics] Mesh stencil DispatchMesh recorded (groups={x}, stencil-only diagnostic).");
            return true;
        }
        finally
        {
            ReleaseHostObject((nint)list6);
            ReleaseHostObject(upload);
            ReleaseHostObject(heap);
        }
    }

    private static void PrepareMeshStencil(nint queue, MeshStencilPreparation preparation)
    {
        if (!IsResource(preparation.TargetResource) ||
            ((ResourceObject*)preparation.TargetResource)->Generation != preparation.TargetGeneration ||
            ((ResourceObject*)preparation.TargetResource)->HostResource != preparation.TargetHost)
        {
            Environment.FailFast("[graphics] Mesh stencil target generation or host backing changed.");
        }

        var writer = GetResourceWriterQueue(preparation.TargetResource);

        if (writer != 0 && writer != queue)
        {
            Environment.FailFast("[graphics] Mesh stencil target has an unresolved cross-queue writer.");
        }

        if (!TryReadMeshStencilBindings(preparation.Table, out var bindings) ||
            bindings.Geometry.Length != preparation.Layout.GeometryLength)
        {
            Environment.FailFast("[graphics] Mesh stencil submission input contract changed or was refused.");
        }

        var layout = preparation.Layout;
        var rented = ArrayPool<byte>.Shared.Rent(layout.Capacity + bindings.Materials.Length);

        try
        {
            var snapshot = rented.AsSpan(0, layout.Capacity);
            var materials = rented.AsSpan(layout.Capacity, bindings.Materials.Length);

            if (!TryFillMeshStencilUpload(preparation, bindings, snapshot, materials))
            {
                Environment.FailFast("[graphics] Mesh stencil submission data no longer satisfies the verified layout.");
            }

            MapPlanarColorUpload(preparation.Upload, snapshot);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }

        TraceGraphicsSuccess($"[graphics] Mesh stencil upload prepared (groups={preparation.Groups}, bytes={layout.Capacity}).");
    }

    private static bool TryPlanMeshStencilUpload(ulong table, ulong root, int groups, out MeshStencilUploadLayout layout)
    {
        layout = default;

        if (!TryReadMeshStencilBindings(table, out var bindings))
        {
            return false;
        }

        Span<byte> constants = stackalloc byte[MeshStencilProjection.ConstantBytes];
        Span<byte> header = stackalloc byte[MeshVertexStreams.HeaderBytes];

        if (!TryReadGuestMemory(bindings.ConstantsAddress, constants) || !TryReadGuestMemory(root, header) ||
            !MeshUvSelection.TryRead(constants, out var selection) ||
            !MeshVertexStreams.TryReadUvStream(header, selection.ProjectedStream, out var stream))
        {
            return false;
        }

        var rented = ArrayPool<byte>.Shared.Rent(bindings.Geometry.Length);

        try
        {
            var meshlets = rented.AsSpan(0, bindings.Geometry.Length);

            if (!TryReadGuestMemory(bindings.Geometry.Address, meshlets) ||
                !MeshletBuffer.TryGetMaximumVertexReference(meshlets, groups, out var maximumReference) ||
                !stream.TryGetExtent(maximumReference, out var extent) || extent > MeshInputLimit ||
                extent <= stream.BaseOffset || root > ulong.MaxValue - extent)
            {
                return false;
            }

            layout = new MeshStencilUploadLayout(bindings.Geometry.Length, (int)(extent - stream.BaseOffset));

            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static bool TryFillMeshStencilUpload(MeshStencilPreparation preparation, in MeshStencilBindings bindings,
        Span<byte> snapshot, Span<byte> materials)
    {
        var layout = preparation.Layout;
        var root = preparation.RootAddress;
        Span<byte> constants = stackalloc byte[MeshStencilProjection.ConstantBytes];
        Span<byte> header = stackalloc byte[MeshVertexStreams.HeaderBytes];
        var geometry = snapshot.Slice(MeshStencilUploadLayout.ConstantsAllocation, layout.GeometryLength);
        var uv = snapshot.Slice(layout.UvOffset, layout.UvLength);

        if (!TryReadGuestMemory(bindings.ConstantsAddress, constants) || !TryReadGuestMemory(root, header) ||
            !TryReadGuestMemory(bindings.Materials.Address, materials) ||
            !MeshStencilProjection.TryCreate(constants, materials, header, out var projection) ||
            !MeshVertexStreams.TryReadUvStream(header, (int)projection.UvSelector + 2, out var stream) ||
            (ulong)stream.BaseOffset + (uint)layout.UvLength > MeshInputLimit ||
            root > ulong.MaxValue - stream.BaseOffset - (uint)layout.UvLength ||
            !TryReadGuestMemory(bindings.Geometry.Address, geometry) ||
            !TryReadGuestMemory(root + stream.BaseOffset, uv) ||
            !projection.TryValidateVertices(geometry, uv, stream, (int)preparation.Groups) ||
            !projection.TryWriteHostConstants(stream, (int)preparation.Groups, snapshot))
        {
            return false;
        }

        snapshot[MeshStencilProjection.HostConstantBytes..MeshStencilUploadLayout.ConstantsAllocation].Clear();
        snapshot.Slice(MeshStencilUploadLayout.ConstantsAllocation + layout.GeometryLength,
            layout.GeometryBytes - layout.GeometryLength).Clear();
        snapshot.Slice(layout.UvOffset + layout.UvLength, layout.UvBytes - layout.UvLength).Clear();

        return true;
    }

    private static bool TryReadMeshStencilBindings(ulong table, out MeshStencilBindings bindings)
    {
        const ulong meshletDescriptorOffset = 32;
        const ulong constantsDescriptorOffset = 96;
        const ulong lastDescriptorExtent = constantsDescriptorOffset + 16;
        bindings = default;

        if (table == 0 || table > ulong.MaxValue - lastDescriptorExtent ||
            !TryDescribeMeshPlacedBuffer(table, false, out var materials) ||
            !TryDescribeMeshPlacedBuffer(table + meshletDescriptorOffset, true, out var geometry) ||
            !TryReadMappingRecord(table + constantsDescriptorOffset, out ConstantDescriptor constant) ||
            constant.Tag != ConstantTag || constant.Size != MeshStencilProjection.ConstantBytes)
        {
            return false;
        }

        bindings = new MeshStencilBindings(materials, geometry, constant.Address);

        return true;
    }

    private static bool TryDescribeMeshPlacedBuffer(ulong handle, bool raw, out MeshGuestBuffer buffer)
    {
        buffer = default;
        if (!TryReadMappingRecord(handle, out DescriptorToken token) || token.Tag != DescriptorTag || token.Kind != 70)
        {
            return false;
        }
        DescriptorMetadata? metadata;
        lock (DescriptorGate)
        {
            _ = DescriptorRecords.TryGetValue(token.Id, out metadata);
        }
        if (metadata == null || metadata.Kind != 70 || metadata.Extra is not { Length: 56 } extra ||
            metadata.Description is not { Length: 64 } view || sizeof(ResourceDescription) != 56)
        {
            return false;
        }
        var desc = MemoryMarshal.Read<ResourceDescription>(extra);
        var address = BinaryPrimitives.ReadUInt64LittleEndian(view.AsSpan(40));
        var stride = raw ? 4UL : 304UL;
        if (desc.Dimension != 1 || desc.Width is 0 or > MeshInputLimit || address == 0 ||
            ReadMeshWord(view, 0) != (raw ? 39U : 0U) || ReadMeshWord(view, 4) != 1 ||
            BinaryPrimitives.ReadUInt64LittleEndian(view.AsSpan(16)) != 0 ||
            ReadMeshWord(view, 28) != (raw ? 0U : 304U) || ReadMeshWord(view, 32) != (raw ? 1U : 0U) ||
            ReadMeshWord(view, 24) * stride != desc.Width)
        {
            return false;
        }
        buffer = new MeshGuestBuffer(address, (int)desc.Width);

        return true;
    }

    private static uint ReadMeshWord(ReadOnlySpan<byte> bytes, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
    }

    private static bool RejectMeshStencil(string reason)
    {
        Console.Error.WriteLine($"[graphics] IRX-MESH-R5 refused: {reason}.");
        return false;
    }

    private static bool IsMeshStencilState(GraphicsPipelineMetadata metadata)
    {
        if (metadata.State.Count != 8)
        {
            return false;
        }
        foreach (var record in metadata.State)
        {
            var expected = record.Kind switch
            {
                8 => "6DA3C4D2A5465CD61543B7482D6ACC510536DBCE13D3220917ABD74EC29B3B07",
                9 => "608F0C3B9C90916263BD2827439494A8C48BACBA1976961298B3D9F547DC6BC0",
                10 => "242741128D92190FF943DE3B7CC6D1B8A40A761681431832F9B7516CB59FB10A",
                14 => "97A41570C2C86ACE150DAC6053CF44A586205034B583B2A39B3BDF8C4414C579",
                15 => "AB65B20171BBC1CEA0CB66ACA6044382B44285EBFAED35FB07E9896F02D5C218",
                16 => "BE0FDBADF6D54B8BA0FCA4F43574B8F5B74526107AA1DCC58706B32066F9A8E7",
                17 => "22840BC055753E10B21378EB09502903DAD67937C6A17364D32966E82AF65671",
                _ => null
            };
            if (record.Kind == 21)
            {
                var b = record.Bytes;
                if (b.Length != 64 || ReadMeshWord(b, 0) != 21 || ReadMeshWord(b, 4) != 0 ||
                    ReadMeshWord(b, 8) != 0 || ReadMeshWord(b, 12) != 8 || ReadMeshWord(b, 16) != 1 ||
                    b[20] != 255 || b[21] != 2 || ReadMeshWord(b, 56) != 0)
                {
                    return false;
                }
                for (var face = 24; face <= 40; face += 16)
                {
                    if (ReadMeshWord(b, face) != 1 || ReadMeshWord(b, face + 4) != 1 ||
                        ReadMeshWord(b, face + 8) != 3 || ReadMeshWord(b, face + 12) != 8)
                    {
                        return false;
                    }
                }
            }
            else if (expected == null || Convert.ToHexString(SHA256.HashData(record.Bytes)) != expected)
            {
                return false;
            }
        }
        return metadata.State.Select(static r => r.Kind).Distinct().Count() == 8;
    }

    private static void WriteMeshRawSrv(ID3D12Resource* resource, D3D12_CPU_DESCRIPTOR_HANDLE cpu, int offset, int bytes)
    {
        const uint shaderComponentMapping = 5768;
        var view = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS,
            ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_BUFFER,
            Shader4ComponentMapping = shaderComponentMapping
        };

        view.Anonymous.Buffer = new D3D12_BUFFER_SRV
        {
            FirstElement = (ulong)offset / sizeof(uint),
            NumElements = (uint)bytes / sizeof(uint),
            Flags = D3D12_BUFFER_SRV_FLAGS.D3D12_BUFFER_SRV_FLAG_RAW
        };

        _host->CreateShaderResourceView(resource, &view, cpu);
    }

    private static (nint Root, nint Pipeline) CreateMeshStencilPipeline()
    {
        var path = Environment.GetEnvironmentVariable("IRX_MESH_STENCIL_DXIL");
        if (_host == null || string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            RejectMeshStencil("IRX_MESH_STENCIL_DXIL must identify the locally compiled R4 shader");
            return default;
        }
        var options = new D3D12_FEATURE_DATA_D3D12_OPTIONS7();
        var capability = (int)_host->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_D3D12_OPTIONS7, &options, (uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS7));
        if (capability < 0 || (uint)options.MeshShaderTier == 0)
        {
            RejectMeshStencil($"mesh shader tier unsupported: 0x{capability:X8}");
            return default;
        }
        Console.Error.WriteLine($"[graphics] IRX-MESH-R5 mesh shader tier={(uint)options.MeshShaderTier}.");
        byte[] shader;
        try
        {
            var info = new FileInfo(path);
            if (info.Length is < 32 or > MeshInputLimit)
            {
                return default;
            }
            shader = File.ReadAllBytes(path);
        }
        catch (IOException exception)
        {
            RejectMeshStencil(exception.Message);
            return default;
        }
        catch (UnauthorizedAccessException exception)
        {
            RejectMeshStencil(exception.Message);
            return default;
        }
        if (shader.Length is < 32 or > MeshInputLimit || !shader.AsSpan(0, 4).SequenceEqual("DXBC"u8))
        {
            return default;
        }

        var range = new D3D12_DESCRIPTOR_RANGE1 { RangeType = 0, NumDescriptors = 2, Flags = (D3D12_DESCRIPTOR_RANGE_FLAGS)2 };
        var parameters = stackalloc D3D12_ROOT_PARAMETER1[2];
        parameters[0] = new D3D12_ROOT_PARAMETER1 { ParameterType = 0 };
        parameters[0].Anonymous.DescriptorTable = new D3D12_ROOT_DESCRIPTOR_TABLE1
        {
            NumDescriptorRanges = 1, pDescriptorRanges = &range
        };
        parameters[1] = new D3D12_ROOT_PARAMETER1 { ParameterType = (D3D12_ROOT_PARAMETER_TYPE)2 };
        parameters[1].Anonymous.Descriptor = new D3D12_ROOT_DESCRIPTOR1 { ShaderRegister = 0, Flags = (D3D12_ROOT_DESCRIPTOR_FLAGS)2 };
        var signature = new D3D12_VERSIONED_ROOT_SIGNATURE_DESC { Version = (D3D_ROOT_SIGNATURE_VERSION)2 };
        signature.Anonymous.Desc_1_1 = new D3D12_ROOT_SIGNATURE_DESC1 { NumParameters = 2, pParameters = parameters };
        nint blob = 0, errors = 0;
        void* root = null;
        void* device2 = null;
        void* pipeline = null;
        try
        {
            var hr = SerializeRootNative(&signature, &blob, &errors);
            if (hr < 0 || blob == 0)
            {
                RejectMeshStencil($"root serialization 0x{hr:X8}");
                return default;
            }
            var rootBytes = ReadShaderBlob(blob, MaximumRootSignatureBytes);
            var rootId = RootSignatureId;
            fixed (byte* p = rootBytes)
            {
                hr = _host->CreateRootSignature(0, p, (nuint)rootBytes.Length, &rootId, &root);
            }
            if (hr < 0 || root == null)
            {
                RejectMeshStencil($"root creation 0x{hr:X8}");
                return default;
            }
            var device2Id = new Guid("30baa41e-b15b-475c-a0bb-1af5c5b64328");
            hr = (int)_host->QueryInterface(&device2Id, &device2);
            if (hr < 0 || device2 == null)
            {
                RejectMeshStencil($"ID3D12Device2 0x{hr:X8}");
                return default;
            }

            var streamWords = stackalloc ulong[64];
            var stream = (byte*)streamWords;
            new Span<byte>(stream, 512).Clear();
            var length = 0;
            var face = new D3D12_DEPTH_STENCILOP_DESC
            {
                StencilFailOp = (D3D12_STENCIL_OP)1, StencilDepthFailOp = (D3D12_STENCIL_OP)1,
                StencilPassOp = (D3D12_STENCIL_OP)3, StencilFunc = (D3D12_COMPARISON_FUNC)8
            };
            var depth = new D3D12_DEPTH_STENCIL_DESC1
            {
                DepthFunc = (D3D12_COMPARISON_FUNC)8, StencilEnable = true, StencilReadMask = 255,
                StencilWriteMask = 2, FrontFace = face, BackFace = face
            };
            var raster = new D3D12_RASTERIZER_DESC
            {
                FillMode = (D3D12_FILL_MODE)3, CullMode = (D3D12_CULL_MODE)1,
                FrontCounterClockwise = true, DepthClipEnable = true
            };
            fixed (byte* code = shader)
            {
                // D3D12 stream subobjects begin at pointer alignment; pointer-bearing payloads
                // start at +8, fixed-function payloads at +4. No IA layout or pixel shader.
                AppendMeshPso(stream, ref length, 0, (nint)root, 8);
                AppendMeshPso(stream, ref length, 25, new D3D12_SHADER_BYTECODE
                {
                    pShaderBytecode = code, BytecodeLength = (nuint)shader.Length
                }, 8);
                AppendMeshPso(stream, ref length, 9, uint.MaxValue);
                AppendMeshPso(stream, ref length, 10, raster);
                AppendMeshPso(stream, ref length, 14, 3U);
                AppendMeshPso(stream, ref length, 15, default(D3D12_RT_FORMAT_ARRAY));
                AppendMeshPso(stream, ref length, 16, 20U);
                AppendMeshPso(stream, ref length, 17, new DXGI_SAMPLE_DESC { Count = 1 });
                AppendMeshPso(stream, ref length, 21, depth);
                var desc = new D3D12_PIPELINE_STATE_STREAM_DESC
                {
                    SizeInBytes = (nuint)length, pPipelineStateSubobjectStream = stream
                };
                var id = PipelineId;
                hr = ((ID3D12Device2*)device2)->CreatePipelineState(&desc, &id, &pipeline);
            }
            Console.Error.WriteLine($"[graphics] IRX-MESH-R5 host PSO: HRESULT=0x{hr:X8}; created={pipeline != null}.");
            if (hr < 0 || pipeline == null)
            {
                return default;
            }
            var result = ((nint)root, (nint)pipeline);
            root = pipeline = null;
            return result;
        }
        finally
        {
            ReleaseHostObject((nint)pipeline);
            ReleaseHostObject((nint)device2);
            ReleaseHostObject((nint)root);
            ReleaseHostObject(errors);
            ReleaseHostObject(blob);
        }
    }

    private static void AppendMeshPso<T>(byte* stream, ref int length, uint kind, T payload, int offset = 4)
        where T : unmanaged
    {
        var bytes = (offset + sizeof(T) + 7) & ~7;
        if (length > 512 - bytes)
        {
            Environment.FailFast("[graphics] Mesh pipeline stream budget exceeded.");
        }
        Unsafe.WriteUnaligned(stream + length, kind);
        Unsafe.WriteUnaligned(stream + length + offset, payload);
        length += bytes;
    }
}
