/*
 * @file CapturedBlockDispatchProbe.cs
 * @description Records the captured BC7 program against authored guest descriptors and resources.
 * @author Damon William
 * @date 2026-12-03
 */

using System.Buffers.Binary;
using System.Security.Cryptography;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.Compute;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int BlockEncoderProbeTableBytes = 96;

    private static (byte[] Shader, byte[] Root)? ReadBlockEncoderReplayFixture()
    {
        var shaderPath = Environment.GetEnvironmentVariable("IRX_BC7_PROBE_SHADER");

        if (string.IsNullOrWhiteSpace(shaderPath))
        {
            return null;
        }

        var shaderFile = new FileInfo(shaderPath);
        var rootFile = new FileInfo(Path.Combine(shaderFile.DirectoryName!,
            $"root-{CapturedBlockEncoderCompiler.RootHash}.bin"));

        if (!rootFile.Exists)
        {
            return null;
        }

        if (rootFile.Length is <= 0 or > MaximumRootSignatureBytes ||
            !shaderFile.Exists || shaderFile.Length is <= 0 or > MaximumComputeShaderBytes)
        {
            throw new InvalidDataException("BC7 replay fixture extent refused.");
        }

        var shader = File.ReadAllBytes(shaderFile.FullName);
        var root = File.ReadAllBytes(rootFile.FullName);

        if (Convert.ToHexString(SHA256.HashData(shader)) != Bc7BlockEncoderCompiler.ContainerHash ||
            Convert.ToHexString(SHA256.HashData(root)) != CapturedBlockEncoderCompiler.RootHash)
        {
            throw new InvalidDataException("BC7 replay shader or root identity refused.");
        }

        return (shader, root);
    }

    private static void RecordBlockEncoderReplay(nint queue, nint list, nint output, uint baseWidth,
        uint inputMip, uint inputFormat, byte* data, (byte[] Shader, byte[] Root) fixture)
    {
        var width = Math.Max(1U, baseWidth >> (int)inputMip);
        var blocks = (width + 3U) / 4U;
        var groups = (blocks + 7U) / 8U;
        var description = RasterTexture(checked((int)baseWidth), checked((int)baseWidth), 1);
        description.Format = inputFormat;
        description.MipLevels = checked((ushort)(inputMip + 1));
        nint input = 0, root = 0, pipeline = 0, renderTargets = 0;

        try
        {
            input = CreateTransferProbeResource(description);
            CheckHostResult(MaterializeHostResource(input, out var hostInput), "BC7 replay RGBA8 backing");
            RequireHostObject(hostInput, "BC7 replay RGBA8 backing");
            renderTargets = CreateEntityMaskProbeHeap(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 1);
            var targetHandle = ((ID3D12DescriptorHeap*)renderTargets)->GetCPUDescriptorHandleForHeapStart();
            var targetView = new D3D12_RENDER_TARGET_VIEW_DESC
            {
                Format = (DXGI_FORMAT)inputFormat,
                ViewDimension = D3D12_RTV_DIMENSION.D3D12_RTV_DIMENSION_TEXTURE2D
            };
            targetView.Anonymous.Texture2D.MipSlice = inputMip;
            _host->CreateRenderTargetView((ID3D12Resource*)hostInput, &targetView, targetHandle);

            using (var upload = AcquireUtilityContext(0, 0))
            {
                var color = stackalloc float[4] { 0, 1, 0, 1 };
                TransitionHostResource(upload.List, hostInput, 0, ColorPassTargetState, inputMip);
                ((ID3D12GraphicsCommandList*)upload.List)->ClearRenderTargetView(targetHandle, color, 0, null);
                TransitionHostResource(upload.List, hostInput, ColorPassTargetState, 0, inputMip);
                upload.SubmitAndWait(queue);
                PublishCompleteColorMip(queue, input, inputMip);
            }

            var rootId = RootSignatureId;
            var pipelineId = PipelineId;
            delegate* unmanaged[Stdcall]<nint, uint, byte*, nuint, Guid*, nint*, int> createRoot = &CreateRootSignature;

            fixed (byte* rootBytes = fixture.Root)
            fixed (byte* shaderBytes = fixture.Shader)
            {
                CheckHostResult(createRoot(0, 0, rootBytes, (nuint)fixture.Root.Length, &rootId, &root),
                    "BC7 replay guest root");
                RequireHostObject(root, "BC7 replay guest root");
                var compute = new ComputeDescription
                    { Root = root, Code = shaderBytes, Size = (nuint)fixture.Shader.Length };
                CheckHostResult(CreateComputePipelineCore(&compute, 0, &pipelineId, &pipeline),
                    "BC7 replay guest pipeline");
                RequireHostObject(pipeline, "BC7 replay guest pipeline");
            }

            if (!TryGetBlockEncoderLayout(Bc7BlockEncoderCompiler.ContainerHash, fixture.Shader, out var layout))
            {
                throw new InvalidOperationException("BC7 replay guest layout refused.");
            }

            var table = (ulong)(nuint)data;
            var srv = new D3D12_SHADER_RESOURCE_VIEW_DESC
            {
                Format = (DXGI_FORMAT)inputFormat,
                ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
                Shader4ComponentMapping = BlockEncoderDefaultMapping
            };
            srv.Anonymous.Texture2D.MostDetailedMip = inputMip;
            srv.Anonymous.Texture2D.MipLevels = 1;
            var uav = new D3D12_UNORDERED_ACCESS_VIEW_DESC
            {
                Format = (DXGI_FORMAT)WideBlockOutputFormat,
                ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_TEXTURE2D
            };

            RecordDescriptor(BlockEncoderSrvKind, 0, table + layout.InputOffset, input, 0,
                (uint*)&srv, BlockEncoderViewBytes / sizeof(uint));
            RecordDescriptor(BlockEncoderUavKind, 0, table + layout.OutputOffset, output, 0,
                (uint*)&uav, BlockEncoderViewBytes / sizeof(uint));

            var constants = new Span<byte>(data + BlockEncoderProbeTableBytes,
                CapturedBlockEncoderCompiler.ConstantBytes);
            constants.Clear();
            BinaryPrimitives.WriteSingleLittleEndian(constants, 1f / width);
            var address = table + BlockEncoderProbeTableBytes;
            var cbv = stackalloc uint[3]
                { (uint)address, (uint)(address >> 32), CapturedBlockEncoderCompiler.ConstantBytes };
            delegate* unmanaged[Stdcall]<nint, uint*, ulong, void> createCbv = &CreateCbv;
            createCbv(0, cbv, table + layout.ConstantsOffset);

            BindPipelineCore(list, pipeline);
            BindRootCore(list, root, true);
            BindTableCore(list, 0, table, true);

            if (!TryRecordColorLutCompute(list, groups, groups, 1))
            {
                throw new InvalidOperationException("BC7 replay refused the guest compute dispatch.");
            }
        }
        finally
        {
            ReleaseHostObject(renderTargets);
            ReleaseProbe(ref pipeline);
            ReleaseProbe(ref root);
            ReleaseProbe(ref input);
        }
    }
}
