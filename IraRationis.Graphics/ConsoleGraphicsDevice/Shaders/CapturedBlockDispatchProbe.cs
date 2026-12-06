// /*
//  * @file CapturedBlockDispatchProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\CapturedBlockDispatchProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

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
        var shaderPath = Environment.GetEnvironmentVariable(variable: "IRX_BC7_PROBE_SHADER");

        if (string.IsNullOrWhiteSpace(value: shaderPath))
        {
            return null;
        }

        var shaderFile = new FileInfo(fileName: shaderPath);

        var rootFile = new FileInfo(
            fileName: Path.Combine(
                path1: shaderFile.DirectoryName!,
                path2: $"root-{CapturedBlockEncoderCompiler.RootHash}.bin"));

        if (!rootFile.Exists)
        {
            return null;
        }

        if (rootFile.Length is <= 0 or > MaximumRootSignatureBytes
            || !shaderFile.Exists
            || shaderFile.Length is <= 0 or > MaximumComputeShaderBytes)
        {
            throw new InvalidDataException(message: "BC7 replay fixture extent refused.");
        }

        var shader = File.ReadAllBytes(path: shaderFile.FullName);
        var root = File.ReadAllBytes(path: rootFile.FullName);

        if (Convert.ToHexString(inArray: SHA256.HashData(source: shader)) != Bc7BlockEncoderCompiler.ContainerHash
            || Convert.ToHexString(inArray: SHA256.HashData(source: root)) != CapturedBlockEncoderCompiler.RootHash)
        {
            throw new InvalidDataException(message: "BC7 replay shader or root identity refused.");
        }

        return (shader, root);
    }

    private static void RecordBlockEncoderReplay(
        nint queue,
        nint list,
        nint output,
        uint baseWidth,
        uint inputMip,
        uint inputFormat,
        byte* data,
        (byte[] Shader, byte[] Root) fixture)
    {
        var width = Math.Max(
            val1: 1U,
            val2: baseWidth >> (int)inputMip);

        var blocks = (width + 3U) / 4U;
        var groups = (blocks + 7U) / 8U;

        var description = RasterTexture(
            width: checked((int)baseWidth),
            height: checked((int)baseWidth),
            flags: 1);

        description.Format = inputFormat;
        description.MipLevels = checked((ushort)(inputMip + 1));

        nint input = 0, root = 0, pipeline = 0, renderTargets = 0;

        try
        {
            input = CreateTransferProbeResource(description: description);

            CheckHostResult(
                resultCode: MaterializeHostResource(
                    value: input,
                    host: out var hostInput),
                operation: "BC7 replay RGBA8 backing");

            RequireHostObject(
                value: hostInput,
                name: "BC7 replay RGBA8 backing");

            renderTargets = CreateEntityMaskProbeHeap(
                type: D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV,
                count: 1);

            var targetHandle = ((ID3D12DescriptorHeap*)renderTargets)->GetCPUDescriptorHandleForHeapStart();

            var targetView = new D3D12_RENDER_TARGET_VIEW_DESC
            {
                Format = (DXGI_FORMAT)inputFormat,
                ViewDimension = D3D12_RTV_DIMENSION.D3D12_RTV_DIMENSION_TEXTURE2D
            };

            targetView.Anonymous.Texture2D.MipSlice = inputMip;

            _host->CreateRenderTargetView(
                pResource: (ID3D12Resource*)hostInput,
                pDesc: &targetView,
                DestDescriptor: targetHandle);

            using (var upload = AcquireUtilityContext(
                       uploadBytes: 0,
                       descriptorCount: 0))
            {
                var color = stackalloc float[4] { 0, 1, 0, 1 };

                TransitionHostResource(
                    list: upload.List,
                    resource: hostInput,
                    before: 0,
                    after: ColorPassTargetState,
                    subresource: inputMip);

                ((ID3D12GraphicsCommandList*)upload.List)->ClearRenderTargetView(
                    RenderTargetView: targetHandle,
                    ColorRGBA: color,
                    NumRects: 0,
                    pRects: null);

                TransitionHostResource(
                    list: upload.List,
                    resource: hostInput,
                    before: ColorPassTargetState,
                    after: 0,
                    subresource: inputMip);

                upload.SubmitAndWait(queue: queue);

                PublishCompleteColorMip(
                    queue: queue,
                    resource: input,
                    mip: inputMip);
            }

            var rootId = RootSignatureId;
            var pipelineId = PipelineId;
            delegate* unmanaged[Stdcall]<nint, uint, byte*, nuint, Guid*, nint*, int> createRoot = &CreateRootSignature;

            fixed (byte* rootBytes = fixture.Root)
            {
                fixed (byte* shaderBytes = fixture.Shader)
                {
                    CheckHostResult(
                        resultCode: createRoot(
                            0,
                            0,
                            rootBytes,
                            (nuint)fixture.Root.Length,
                            &rootId,
                            &root),
                        operation: "BC7 replay guest root");

                    RequireHostObject(
                        value: root,
                        name: "BC7 replay guest root");

                    var compute = new ComputeDescription
                        { Root = root, Code = shaderBytes, Size = (nuint)fixture.Shader.Length };

                    CheckHostResult(
                        resultCode: CreateComputePipelineCore(
                            description: &compute,
                            extensionCount: 0,
                            iid: &pipelineId,
                            output: &pipeline),
                        operation: "BC7 replay guest pipeline");

                    RequireHostObject(
                        value: pipeline,
                        name: "BC7 replay guest pipeline");
                }
            }

            if (!TryGetBlockEncoderLayout(
                    hash: Bc7BlockEncoderCompiler.ContainerHash,
                    shaderBytes: fixture.Shader,
                    layout: out var layout))
            {
                throw new InvalidOperationException(message: "BC7 replay guest layout refused.");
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

            RecordDescriptor(
                kind: BlockEncoderSrvKind,
                heapKind: 0,
                handle: table + layout.InputOffset,
                resource: input,
                counter: 0,
                description: (uint*)&srv,
                words: BlockEncoderViewBytes / sizeof(uint));

            RecordDescriptor(
                kind: BlockEncoderUavKind,
                heapKind: 0,
                handle: table + layout.OutputOffset,
                resource: output,
                counter: 0,
                description: (uint*)&uav,
                words: BlockEncoderViewBytes / sizeof(uint));

            var constants = new Span<byte>(
                pointer: data + BlockEncoderProbeTableBytes,
                length: CapturedBlockEncoderCompiler.ConstantBytes);

            constants.Clear();

            BinaryPrimitives.WriteSingleLittleEndian(
                destination: constants,
                value: 1f / width);

            var address = table + BlockEncoderProbeTableBytes;

            var cbv = stackalloc uint[3]
                { (uint)address, (uint)(address >> 32), CapturedBlockEncoderCompiler.ConstantBytes };

            delegate* unmanaged[Stdcall]<nint, uint*, ulong, void> createCbv = &CreateCbv;

            createCbv(
                0,
                cbv,
                table + layout.ConstantsOffset);

            BindPipelineCore(
                self: list,
                pipeline: pipeline);

            BindRootCore(
                self: list,
                root: root,
                compute: true);

            BindTableCore(
                self: list,
                slot: 0,
                handle: table,
                compute: true);

            if (!TryRecordColorLutCompute(
                    self: list,
                    coordinateX: groups,
                    coordinateY: groups,
                    coordinateZ: 1))
            {
                throw new InvalidOperationException(message: "BC7 replay refused the guest compute dispatch.");
            }
        }
        finally
        {
            ReleaseHostObject(value: renderTargets);
            ReleaseProbe(value: ref pipeline);
            ReleaseProbe(value: ref root);
            ReleaseProbe(value: ref input);
        }
    }
}
