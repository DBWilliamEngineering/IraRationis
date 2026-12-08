// /*
//  * @file ProgrammableRaster.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Drawing\ProgrammableRaster.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Numerics;
using System.Text;
using IraRationis.Graphics.Drawing;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Media;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Shaders.Raster;
using IraRationis.Shaders.Raster.Models;
using TerraFX.Interop.DirectX;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    internal static ResourceDescription RasterTexture(
        int width,
        int height,
        uint flags)
    {
        return new ResourceDescription
        {
            Dimension = 3,
            Width = (ulong)width,
            Height = (uint)height,
            DepthOrArraySize = 1,
            MipLevels = 1,
            Format = 28,
            SampleCount = 1,
            Flags = flags
        };
    }

    internal static byte[] ReadRasterPixels(
        nint readback,
        int width,
        int height,
        int pitch,
        int bytesPerPixel = 4)
    {
        var read = new HostRange { End = (nuint)(pitch * height) };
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
            operation: "R67 readback map");

        try
        {
            if (mapped == null)
            {
                throw new InvalidOperationException(message: "R67 null readback mapping.");
            }

            var rowBytes = checked(width * bytesPerPixel);
            var pixels = new byte[checked(rowBytes * height)];

            for (var row = 0; row < height; row++)
            {
                new ReadOnlySpan<byte>(
                        pointer: (byte*)mapped + row * pitch,
                        length: rowBytes)
                    .CopyTo(destination: pixels.AsSpan(start: row * rowBytes));
            }

            return pixels;
        }
        finally
        {
            unmap(
                readback,
                0,
                &noWrite);
        }
    }

    internal static void CreateRasterPipeline(
        ProgrammableRasterProgram program,
        out nint root,
        out nint pipeline)
    {
        root = 0;
        pipeline = 0;

        var vertexShader = CompileHostShader(
                source: program.EmitVertex(),
                profile: "vs_5_1",
                report: Console.Error)
            ?? throw new InvalidOperationException(message: "R67 vertex compilation failed.");

        var pixelShader = CompileHostShader(
                source: program.EmitPixel(),
                profile: "ps_5_1",
                report: Console.Error)
            ?? throw new InvalidOperationException(message: "R67 pixel compilation failed.");

        CreateRasterPipeline(vertexShader, pixelShader, out root, out pipeline);
    }

    // Common PSO materialization for authored HLSL and translated stage bytecode.
    internal static void CreateRasterPipeline(byte[] vertexShader, byte[] pixelShader, out nint root, out nint pipeline)
    {
        root = 0;
        pipeline = 0;
        if (vertexShader.Length == 0 || pixelShader.Length == 0)
        {
            throw new ArgumentException("Both graphics stage bytecodes are required.");
        }
        var range = new D3D12_DESCRIPTOR_RANGE1 { RangeType = 0, NumDescriptors = 1 };
        var parameter = new D3D12_ROOT_PARAMETER1 { ParameterType = 0, ShaderVisibility = (D3D12_SHADER_VISIBILITY)5 };

        parameter.Anonymous.DescriptorTable = new D3D12_ROOT_DESCRIPTOR_TABLE1
        {
            NumDescriptorRanges = 1,
            pDescriptorRanges = &range
        };

        var sampler = new D3D12_STATIC_SAMPLER_DESC
        {
            Filter = 0,
            AddressU = (D3D12_TEXTURE_ADDRESS_MODE)3,
            AddressV = (D3D12_TEXTURE_ADDRESS_MODE)3,
            AddressW = (D3D12_TEXTURE_ADDRESS_MODE)3,
            MaxAnisotropy = 1,
            ComparisonFunc = (D3D12_COMPARISON_FUNC)1,
            ShaderVisibility = (D3D12_SHADER_VISIBILITY)5
        };

        var signature = new D3D12_VERSIONED_ROOT_SIGNATURE_DESC { Version = (D3D_ROOT_SIGNATURE_VERSION)2 };

        signature.Anonymous.Desc_1_1 = new D3D12_ROOT_SIGNATURE_DESC1
        {
            NumParameters = 1,
            pParameters = &parameter,
            NumStaticSamplers = 1,
            pStaticSamplers = &sampler,
            Flags = (D3D12_ROOT_SIGNATURE_FLAGS)1
        };

        nint blob = 0, errors = 0;
        var nativeRoot = (void*)null;
        var nativePipeline = (void*)null;

        try
        {
            var resultCode = SerializeWorkbenchRoot(
                description: &signature,
                blob: &blob,
                errors: &errors);

            if (errors != 0)
            {
                Console.Error.WriteLine(
                    value: Encoding
                        .UTF8.GetString(
                            bytes: ReadShaderBlob(
                                blob: errors,
                                limit: 1024 * 1024))
                        .TrimEnd(trimChar: '\0'));
            }

            CheckHostResult(
                resultCode: resultCode,
                operation: "R67 root serialization");

            RequireHostObject(
                value: blob,
                name: "R67 root blob");

            var bytes = ReadShaderBlob(
                blob: blob,
                limit: 1024 * 1024);

            var rootId = RootSignatureId;

            fixed (byte* pointer = bytes)
            {
                CheckHostResult(
                    resultCode: CreateWorkbenchRootSignature(
                        nodes: 0,
                        data: pointer,
                        size: (nuint)bytes.Length,
                        iid: &rootId,
                        root: &nativeRoot),
                    operation: "R67 root signature");
            }

            RequireHostObject(
                value: (nint)nativeRoot,
                name: "R67 root signature");

            var elements = stackalloc D3D12_INPUT_ELEMENT_DESC[3];
            var pipelineId = PipelineId;

            fixed (byte* position = "POSITION\0"u8)
            {
                fixed (byte* color = "COLOR\0"u8)
                {
                    fixed (byte* texcoord = "TEXCOORD\0"u8)
                    {
                        fixed (byte* vertex = vertexShader)
                        {
                            fixed (byte* pixel = pixelShader)
                            {
                                elements[0] = RasterInput(
                                    name: position,
                                    offset: 0);

                                elements[1] = RasterInput(
                                    name: color,
                                    offset: 16);

                                elements[2] = RasterInput(
                                    name: texcoord,
                                    offset: 32);

                                var state = new D3D12_GRAPHICS_PIPELINE_STATE_DESC
                                {
                                    pRootSignature = (ID3D12RootSignature*)nativeRoot,
                                    VS = new D3D12_SHADER_BYTECODE
                                        { pShaderBytecode = vertex, BytecodeLength = (nuint)vertexShader.Length },
                                    PS = new D3D12_SHADER_BYTECODE
                                        { pShaderBytecode = pixel, BytecodeLength = (nuint)pixelShader.Length },
                                    InputLayout = new D3D12_INPUT_LAYOUT_DESC
                                        { pInputElementDescs = elements, NumElements = 3 },
                                    SampleMask = uint.MaxValue,
                                    PrimitiveTopologyType = (D3D12_PRIMITIVE_TOPOLOGY_TYPE)3,
                                    NumRenderTargets = 1,
                                    SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
                                    RasterizerState = new D3D12_RASTERIZER_DESC
                                    {
                                        FillMode = (D3D12_FILL_MODE)3,
                                        CullMode = (D3D12_CULL_MODE)1,
                                        DepthClipEnable = true
                                    },
                                    DepthStencilState = new D3D12_DEPTH_STENCIL_DESC
                                    {
                                        DepthFunc = (D3D12_COMPARISON_FUNC)8,
                                        FrontFace = RasterStencil(),
                                        BackFace = RasterStencil()
                                    }
                                };

                                state.RTVFormats.e0 = (DXGI_FORMAT)28;

                                state.BlendState.RenderTarget.e0 = new D3D12_RENDER_TARGET_BLEND_DESC
                                {
                                    SrcBlend = (D3D12_BLEND)2,
                                    DestBlend = (D3D12_BLEND)1,
                                    BlendOp = (D3D12_BLEND_OP)1,
                                    SrcBlendAlpha = (D3D12_BLEND)2,
                                    DestBlendAlpha = (D3D12_BLEND)1,
                                    BlendOpAlpha = (D3D12_BLEND_OP)1,
                                    LogicOp = (D3D12_LOGIC_OP)4,
                                    RenderTargetWriteMask = 15
                                };

                                CheckHostResult(
                                    resultCode: CreateWorkbenchGraphicsPipeline(
                                        description: &state,
                                        iid: &pipelineId,
                                        pipeline: &nativePipeline),
                                    operation: "R67 graphics pipeline");
                            }
                        }
                    }
                }
            }

            RequireHostObject(
                value: (nint)nativePipeline,
                name: "R67 graphics pipeline");

            root = (nint)nativeRoot;
            pipeline = (nint)nativePipeline;
            nativeRoot = null;
            nativePipeline = null;
        }
        finally
        {
            ReleaseHostObject(value: (nint)nativePipeline);
            ReleaseHostObject(value: (nint)nativeRoot);
            ReleaseHostObject(value: errors);
            ReleaseHostObject(value: blob);
        }
    }

    private static D3D12_INPUT_ELEMENT_DESC RasterInput(
        byte* name,
        uint offset)
    {
        return new D3D12_INPUT_ELEMENT_DESC
        {
            SemanticName = (sbyte*)name,
            Format = (DXGI_FORMAT)2,
            AlignedByteOffset = offset
        };
    }

    private static D3D12_DEPTH_STENCILOP_DESC RasterStencil()
    {
        return new D3D12_DEPTH_STENCILOP_DESC
        {
            StencilFailOp = (D3D12_STENCIL_OP)1,
            StencilDepthFailOp = (D3D12_STENCIL_OP)1,
            StencilPassOp = (D3D12_STENCIL_OP)1,
            StencilFunc = (D3D12_COMPARISON_FUNC)8
        };
    }

    // Optional verification of the reusable renderer, not a separate renderer.
    public static void VerifyAuthoredRaster(
        MediaGpuContext context)
    {
        var program = new ProgrammableRasterProgram(
            vertex:
            [
                new RasterNode(Operation: RasterExpression.Position), new RasterNode(Operation: RasterExpression.Color),
                new RasterNode(Operation: RasterExpression.TexCoord)
            ],
            position: 0,
            color: 1,
            textureCoordinateExpression: 2,
            pixel:
            [
                new RasterNode(Operation: RasterExpression.TexCoord),
                new RasterNode(Operation: RasterExpression.Sample),
                new RasterNode(Operation: RasterExpression.Color),
                new RasterNode(
                    Operation: RasterExpression.Multiply,
                    Left: 1,
                    Right: 2),
                new RasterNode(
                    Operation: RasterExpression.Saturate,
                    Left: 3)
            ],
            target: 4);

        using var renderer = new ProgrammableRasterPipeline(
            context: context,
            program: program);

        RasterVertex[] vertices =
        [
            new(
                position: new Vector4(
                    x: -1,
                    y: -1,
                    z: 0,
                    w: 1),
                color: Vector4.One,
                texCoord: new Vector4(
                    x: 0,
                    y: 1,
                    z: 0,
                    w: 0)),
            new(
                position: new Vector4(
                    x: -1,
                    y: 3,
                    z: 0,
                    w: 1),
                color: Vector4.One,
                texCoord: new Vector4(
                    x: 0,
                    y: -1,
                    z: 0,
                    w: 0)),
            new(
                position: new Vector4(
                    x: 3,
                    y: -1,
                    z: 0,
                    w: 1),
                color: Vector4.One,
                texCoord: new Vector4(
                    x: 2,
                    y: 1,
                    z: 0,
                    w: 0))
        ];

        byte[] texture = [255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 255];

        var first = renderer.Render(
            vertices: vertices,
            rgba: texture,
            textureWidth: 2,
            textureHeight: 2,
            width: 8,
            height: 8);

        var tint = new Vector4(
            x: 0,
            y: 1,
            z: 1,
            w: 1);

        for (var index = 0; index < vertices.Length; index++)
        {
            vertices[index] = new RasterVertex(
                position: vertices[index].Position,
                color: tint,
                texCoord: vertices[index].TexCoord);
        }

        var second = renderer.Render(
            vertices: vertices,
            rgba: texture,
            textureWidth: 2,
            textureHeight: 2,
            width: 8,
            height: 8);

        for (var coordinateY = 0; coordinateY < 8; coordinateY++)
        {
            for (var coordinateX = 0; coordinateX < 8; coordinateX++)
            {
                var expected = texture.AsSpan(
                    start: (coordinateY / 4 * 2 + coordinateX / 4) * 4,
                    length: 4);

                var offset = (coordinateY * 8 + coordinateX) * 4;

                if (!first
                        .AsSpan(
                            start: offset,
                            length: 4)
                        .SequenceEqual(other: expected)
                    || second[offset] != 0
                    || !second
                        .AsSpan(
                            start: offset + 1,
                            length: 3)
                        .SequenceEqual(other: expected[1..]))
                {
                    throw new InvalidOperationException(
                        message: $"R67 raster readback mismatch at ({coordinateX},{coordinateY}).");
                }
            }
        }

        Console.WriteLine(
            value:
            "[runtime] IRX-R67: draws=2; pixels=128; textureSampling=verified; tint=verified; pipelineReuse=verified; readback=verified.");
    }
}
