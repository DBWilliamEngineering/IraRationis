// /*
//  * @file RecordedCommandState.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Commands\RecordedCommandState.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using IraRationis.Graphics.Commands.Models;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using GraphicsDevice = IraRationis.Graphics.ConsoleGraphicsDevice.ConsoleGraphicsDevice;

namespace IraRationis.Graphics.Commands;

internal sealed class RecordedCommandState
{
    public readonly RecordedRootState Compute = new();

    public readonly RecordedRootState Graphics = new();

    public readonly List<nint> HostViews = new();

    internal Dictionary<nint, NativeQueryRecording>? NativeQueries;

    internal uint NativeQueryCapacity;

    internal uint OpenNativeQueries;

    internal ulong NativeQueryReadbackBytes;

    public readonly List<MemoryBoundary> MemoryBoundaries = new();

    public readonly HashSet<nint> Owned = new();

    public readonly List<nint> Uploads = new();

    public readonly Dictionary<uint, RecordedBufferView> Vertices = new();

    public float[]? Blend;

    public bool BlendSet;

    public ulong? Depth;

    public (float Min, float Max)? DepthBounds;

    public bool HasHostGpuWork = true;

    public nint[] Heaps = [];

    public int HostCommandCount;

    public RecordedBufferView? Index;

    public RecordedUploadPage? LargeRectangleUploadPage;

    public string? LastHostCommand;

    public Dictionary<DXGI_FORMAT, nuint>? NullColorTargetViews;

    public nint Pipeline;

    public Dictionary<nint, RectangleUploadBuffer>? RectangleUploadBuffers;

    public RecordedUploadPage? RectangleUploadPage;

    public int RectangleUploadSliceCount;

    public RECT[]? Scissors;

    public uint? Stencil;

    public Dictionary<(uint Kind, ulong DescriptorId), RecordedTargetView>? TargetViews;

    public ulong[] Targets = [];

    public uint? Topology;

    public ulong UploadBytes;

    public D3D12_VIEWPORT[]? Viewports;

    internal List<AttachmentWrite>? AttachmentWrites
    {
        get;

        private set;
    }

    internal void RecordAttachmentWrite(
        nint resource)
    {
        (AttachmentWrites ??= []).Add(
            item: new AttachmentWrite(
                SegmentIndex: MemoryBoundaries.Count,
                Resource: resource));
    }

    internal void RecordAttachmentSubresourceWrite(
        nint resource,
        uint firstSubresource,
        uint count,
        uint stride)
    {
        (AttachmentWrites ??= []).Add(
            item: new AttachmentWrite(
                SegmentIndex: MemoryBoundaries.Count,
                Resource: resource,
                FirstSubresource: firstSubresource,
                SubresourceCount: count,
                SubresourceStride: stride));
    }

    internal void RecordDepthStencilWrite(
        nint resource,
        uint planes,
        bool completeCoverage)
    {
        (AttachmentWrites ??= []).Add(
            item: new AttachmentWrite(
                SegmentIndex: MemoryBoundaries.Count,
                Resource: resource,
                DepthStencilPlanes: planes,
                CompleteCoverage: completeCoverage));
    }

    public void RetainObject(
        nint value)
    {
        if (value != 0 && Owned.Add(item: value))
        {
            _ = GraphicsDevice.Retain(value: value);
        }
    }
}
