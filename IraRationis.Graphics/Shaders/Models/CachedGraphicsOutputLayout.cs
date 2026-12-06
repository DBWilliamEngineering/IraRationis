// /*
//  * @file CachedGraphicsOutputLayout.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Shaders\Models\CachedGraphicsOutputLayout.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 11-28-2026::21:11:36
//  */

/*
 * @file CachedGraphicsOutputLayout.cs
 * @description Holds the decoded render-target and vertex input layout of a cached graphics pipeline.
 * @author Damon William
 * @date 2026-11-28
 */

using IraRationis.Graphics.Drawing.Models;

namespace IraRationis.Graphics.Shaders.Models;

public sealed class CachedGraphicsOutputLayout
{
    internal CachedGraphicsOutputLayout(
        byte[] renderTargets,
        byte depthFormat,
        byte topology,
        byte topologyModifiers,
        uint sampleMask,
        byte sampleCount,
        VertexInputElement[] vertexInputs)
    {
        RenderTargetFormats = renderTargets;
        DepthFormat = depthFormat;
        Topology = topology;
        TopologyModifiers = topologyModifiers;
        SampleMask = sampleMask;
        SampleCount = sampleCount;
        VertexInputs = vertexInputs;
    }

    public ReadOnlyMemory<byte> RenderTargetFormats
    {
        get;
    }

    public byte DepthFormat
    {
        get;
    }

    public byte Topology
    {
        get;
    }

    public byte TopologyModifiers
    {
        get;
    }

    public uint SampleMask
    {
        get;
    }

    public byte SampleCount
    {
        get;
    }

    internal IReadOnlyList<VertexInputElement> VertexInputs
    {
        get;
    }

    public int VertexInputCount
    {
        get
        {
            return VertexInputs.Count;
        }
    }
}
