// /*
//  * @file ProgrammableRasterPipeline.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Drawing\ProgrammableRasterPipeline.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Runtime.InteropServices;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Media;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Raster;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using GraphicsDevice = IraRationis.Graphics.ConsoleGraphicsDevice.ConsoleGraphicsDevice;

namespace IraRationis.Graphics.Drawing;

/// <summary>
///     Reusable, thread-affine host graphics pipeline for explicitly supplied geometry
///     and RGBA8 textures. Owns the root signature and PSO across render calls.
///     Render returns tightly packed RGBA8 after confirmed GPU completion.
///     Does not infer guest memory ownership or modify guest render targets.
/// </summary>
public sealed unsafe class ProgrammableRasterPipeline : IDisposable
{
    private const int MaximumDimension = 1024;

    private const int MaximumVertices = 3072;

    private readonly int _owner = Environment.CurrentManagedThreadId;

    private nint _device, _queue, _root, _pipeline;

    private bool _disposed;

    public ProgrammableRasterPipeline(
        MediaGpuContext context,
        ProgrammableRasterProgram program)
    {
        ArgumentNullException.ThrowIfNull(argument: context);
        ArgumentNullException.ThrowIfNull(argument: program);
        Initialize(context, program, null, null);
    }

    internal ProgrammableRasterPipeline(MediaGpuContext context, byte[] vertex, byte[] pixel)
    {
        ArgumentNullException.ThrowIfNull(argument: context);
        ArgumentNullException.ThrowIfNull(argument: vertex);
        ArgumentNullException.ThrowIfNull(argument: pixel);
        Initialize(context, null, vertex, pixel);
    }

    private void Initialize(MediaGpuContext context, ProgrammableRasterProgram? program, byte[]? vertex, byte[]? pixel)
    {
        context.AcquireDeviceQueue(
            device: out _device,
            queue: out _queue);

        try
        {
            if (_device != (nint)GraphicsDevice._host || _queue == 0 || sizeof(RasterVertex) != 48)
            {
                throw new InvalidOperationException(
                    message: "Raster pipeline requires the runtime D3D12 device and a valid vertex ABI.");
            }

            if (program is not null)
            {
                GraphicsDevice.CreateRasterPipeline(program: program, root: out _root, pipeline: out _pipeline);
            }
            else if (vertex is not null && pixel is not null)
            {
                GraphicsDevice.CreateRasterPipeline(vertex, pixel, out _root, out _pipeline);
            }
            else
            {
                throw new ArgumentException("A complete graphics stage pair is required.");
            }
        }
        catch
        {
            Dispose();

            throw;
        }
    }

    public void Dispose()
    {
        CheckThread();

        if (_disposed)
        {
            return;
        }

        _disposed = true;

        GraphicsDevice.ReleaseHostObject(value: _pipeline);
        GraphicsDevice.ReleaseHostObject(value: _root);
        GraphicsDevice.ReleaseHostObject(value: _queue);
        GraphicsDevice.ReleaseHostObject(value: _device);

        _pipeline = 0;
        _root = 0;
        _queue = 0;
        _device = 0;
    }

    private void CheckThread()
    {
        if (Environment.CurrentManagedThreadId != _owner)
        {
            throw new InvalidOperationException(message: "Raster pipeline is thread-affine.");
        }
    }

    public byte[] Render(
        ReadOnlySpan<RasterVertex> vertices,
        ReadOnlySpan<byte> rgba,
        int textureWidth,
        int textureHeight,
        int width,
        int height)
    {
        CheckThread();

        ObjectDisposedException.ThrowIf(
            condition: _disposed,
            instance: this);

        if (_device != (nint)GraphicsDevice._host
            || vertices.IsEmpty
            || vertices.Length > MaximumVertices
            || vertices.Length % 3 != 0
            || textureWidth is < 1 or > MaximumDimension
            || textureHeight is < 1 or > MaximumDimension
            || width is < 1 or > MaximumDimension
            || height is < 1 or > MaximumDimension
            || rgba.Length != checked(textureWidth * textureHeight * 4))
        {
            throw new ArgumentException(message: "Invalid raster draw dimensions, texture or triangle list.");
        }

        foreach (var vertex in vertices)
        {
            if (!ProgrammableRasterProgram.Finite(value: vertex.Position)
                || !ProgrammableRasterProgram.Finite(value: vertex.Color)
                || !ProgrammableRasterProgram.Finite(value: vertex.TexCoord))
            {
                throw new ArgumentException(
                    message: "Raster vertices must be finite.",
                    paramName: nameof(vertices));
            }
        }

        var vertexBytes = MemoryMarshal.AsBytes(span: vertices);
        var textureOffset = (vertexBytes.Length + 511) & ~511;
        var texturePitch = (textureWidth * 4 + 255) & ~255;
        var outputPitch = (width * 4 + 255) & ~255;
        var uploadBytes = checked(textureOffset + texturePitch * textureHeight);
        var readbackBytes = checked(outputPitch * height);
        var data = new byte[uploadBytes];

        vertexBytes.CopyTo(destination: data);

        for (var row = 0; row < textureHeight; row++)
        {
            rgba
                .Slice(
                    start: row * textureWidth * 4,
                    length: textureWidth * 4)
                .CopyTo(destination: data.AsSpan(start: textureOffset + row * texturePitch));
        }

        nint texture = 0, target = 0, readback = 0, rtvHeap = 0;

        try
        {
            GraphicsDevice.CheckHostResult(
                resultCode: GraphicsDevice.CreateHostResource(
                    description: GraphicsDevice.RasterTexture(
                        width: textureWidth,
                        height: textureHeight,
                        flags: 0),
                    heapKind: 1,
                    state: 0,
                    output: &texture),
                operation: "R67 texture");

            GraphicsDevice.CheckHostResult(
                resultCode: GraphicsDevice.CreateHostResource(
                    description: GraphicsDevice.RasterTexture(
                        width: width,
                        height: height,
                        flags: 1),
                    heapKind: 1,
                    state: 0,
                    output: &target),
                operation: "R67 target");

            GraphicsDevice.CheckHostResult(
                resultCode: GraphicsDevice.CreateHostResource(
                    description: GraphicsDevice.HostBufferDescription(bytes: (ulong)readbackBytes),
                    heapKind: 3,
                    state: GraphicsDevice.CopyDestination,
                    output: &readback),
                operation: "R67 readback");

            GraphicsDevice.RequireHostObject(
                value: texture,
                name: "R67 texture");

            GraphicsDevice.RequireHostObject(
                value: target,
                name: "R67 target");

            GraphicsDevice.RequireHostObject(
                value: readback,
                name: "R67 readback");

            rtvHeap = GraphicsDevice.CreateShaderViewHeap(
                device: _device,
                kind: 2);

            using var utility = GraphicsDevice.AcquireUtilityContext(
                uploadBytes: (ulong)uploadBytes,
                descriptorCount: 1,
                versioned: true);

            utility.PrepareVersionedUpload(data: data);

            var commands = (ID3D12GraphicsCommandList*)utility.List;
            var heap = (ID3D12DescriptorHeap*)utility.Heap;
            var rtv = ((ID3D12DescriptorHeap*)rtvHeap)->GetCPUDescriptorHandleForHeapStart();
            var srv = heap->GetCPUDescriptorHandleForHeapStart();
            var table = heap->GetGPUDescriptorHandleForHeapStart();

            if (rtv.ptr == 0 || srv.ptr == 0 || table.ptr == 0)
            {
                throw new InvalidOperationException(message: "R67 invalid native descriptor handles.");
            }

            GraphicsDevice._host->CreateRenderTargetView(
                pResource: (ID3D12Resource*)target,
                pDesc: null,
                DestDescriptor: rtv);

            GraphicsDevice._host->CreateShaderResourceView(
                pResource: (ID3D12Resource*)texture,
                pDesc: null,
                DestDescriptor: srv);

            GraphicsDevice.TransitionHostResource(
                list: utility.List,
                resource: texture,
                before: 0,
                after: GraphicsDevice.CopyDestination);

            GraphicsDevice.RecordHostTextureTransfer(
                list: utility.List,
                texture: texture,
                buffer: utility.Upload,
                bufferBytes: (ulong)uploadBytes,
                footprint: new HostTextureTransferFootprint(
                    Subresource: 0,
                    Format: 28,
                    Width: (uint)textureWidth,
                    Height: (uint)textureHeight,
                    RowPitch: (uint)texturePitch,
                    Offset: (ulong)textureOffset),
                upload: true);

            GraphicsDevice.TransitionHostResource(
                list: utility.List,
                resource: texture,
                before: GraphicsDevice.CopyDestination,
                after: 0x80);

            GraphicsDevice.TransitionHostResource(
                list: utility.List,
                resource: target,
                before: 0,
                after: 4);

            var clear = stackalloc float[4] { 0, 0, 0, 0 };
            var viewport = new D3D12_VIEWPORT { Width = width, Height = height, MaxDepth = 1.0f };
            var scissor = new RECT { right = width, bottom = height };

            var vertexView = new D3D12_VERTEX_BUFFER_VIEW
            {
                BufferLocation = ((ID3D12Resource*)utility.Upload)->GetGPUVirtualAddress(),
                SizeInBytes = (uint)vertexBytes.Length,
                StrideInBytes = (uint)sizeof(RasterVertex)
            };

            if (vertexView.BufferLocation == 0)
            {
                throw new InvalidOperationException(message: "R67 invalid vertex GPU address.");
            }

            commands->ClearRenderTargetView(
                RenderTargetView: rtv,
                ColorRGBA: clear,
                NumRects: 0,
                pRects: null);

            commands->SetPipelineState(pPipelineState: (ID3D12PipelineState*)_pipeline);
            commands->SetGraphicsRootSignature(pRootSignature: (ID3D12RootSignature*)_root);

            commands->SetDescriptorHeaps(
                NumDescriptorHeaps: 1,
                ppDescriptorHeaps: &heap);

            commands->SetGraphicsRootDescriptorTable(
                RootParameterIndex: 0,
                BaseDescriptor: table);

            commands->IASetPrimitiveTopology(PrimitiveTopology: (D3D_PRIMITIVE_TOPOLOGY)4);

            commands->IASetVertexBuffers(
                StartSlot: 0,
                NumViews: 1,
                pViews: &vertexView);

            commands->RSSetViewports(
                NumViewports: 1,
                pViewports: &viewport);

            commands->RSSetScissorRects(
                NumRects: 1,
                pRects: &scissor);

            commands->OMSetRenderTargets(
                NumRenderTargetDescriptors: 1,
                pRenderTargetDescriptors: &rtv,
                RTsSingleHandleToDescriptorRange: false,
                pDepthStencilDescriptor: null);

            commands->DrawInstanced(
                VertexCountPerInstance: (uint)vertices.Length,
                InstanceCount: 1,
                StartVertexLocation: 0,
                StartInstanceLocation: 0);

            commands->OMSetRenderTargets(
                NumRenderTargetDescriptors: 0,
                pRenderTargetDescriptors: null,
                RTsSingleHandleToDescriptorRange: false,
                pDepthStencilDescriptor: null);

            GraphicsDevice.TransitionHostResource(
                list: utility.List,
                resource: target,
                before: 4,
                after: GraphicsDevice.CopySource);

            GraphicsDevice.RecordHostTextureTransfer(
                list: utility.List,
                texture: target,
                buffer: readback,
                bufferBytes: (ulong)readbackBytes,
                footprint: new HostTextureTransferFootprint(
                    Subresource: 0,
                    Format: 28,
                    Width: (uint)width,
                    Height: (uint)height,
                    RowPitch: (uint)outputPitch,
                    Offset: 0),
                upload: false);

            GraphicsDevice.TransitionHostResource(
                list: utility.List,
                resource: target,
                before: GraphicsDevice.CopySource,
                after: 0);

            GraphicsDevice.TransitionHostResource(
                list: utility.List,
                resource: texture,
                before: 0x80,
                after: 0);

            utility.SubmitAndWait(queue: _queue);

            return GraphicsDevice.ReadRasterPixels(
                readback: readback,
                width: width,
                height: height,
                pitch: outputPitch);
        }
        finally
        {
            GraphicsDevice.ReleaseHostObject(value: rtvHeap);
            GraphicsDevice.ReleaseHostObject(value: readback);
            GraphicsDevice.ReleaseHostObject(value: target);
            GraphicsDevice.ReleaseHostObject(value: texture);
        }
    }
}
