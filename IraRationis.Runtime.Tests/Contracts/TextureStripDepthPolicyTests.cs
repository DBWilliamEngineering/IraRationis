// /*
//  * @file TextureStripDepthPolicyTests.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Contracts\TextureStripDepthPolicyTests.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Graphics.Textures;

namespace IraRationis.Runtime.Tests.Contracts;

internal static class TextureStripDepthPolicyTests
{
    internal static void Run()
    {
        var depth = new byte[64];
        var format = new byte[8];

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: depth,
            value: 21);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: format,
            value: 16);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: format.AsSpan(start: 4),
            value: 20);

        var metadata = new GraphicsPipelineMetadata(
            Root: 0,
            Shaders: [],
            State:
            [
                new PipelineStateRecord(
                    Kind: 21,
                    Bytes: depth),
                new PipelineStateRecord(
                    Kind: 16,
                    Bytes: format)
            ],
            IsStream: true,
            CompleteStream: true);

        if (!TextureStripDepthPolicy.TryNormalize(
                metadata: metadata,
                normalized: out var normalized)
            || BinaryPrimitives.ReadUInt32LittleEndian(
                source: normalized
                    .State[index: 1]
                    .Bytes.AsSpan(start: 4))
            != 0
            || BinaryPrimitives.ReadUInt32LittleEndian(source: format.AsSpan(start: 4)) != 20
            || ReferenceEquals(
                objA: metadata.State,
                objB: normalized.State))
        {
            throw new InvalidOperationException(
                message: "Inactive typed DSV normalization failed or mutated the guest PSO.");
        }

        foreach (var offset in new[] { 4, 8, 16, 56 })
        {
            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: depth.AsSpan(start: offset),
                value: 1);

            if (TextureStripDepthPolicy.TryNormalize(
                    metadata: metadata,
                    normalized: out var _))
            {
                throw new InvalidOperationException(message: $"Active depth/stencil state at {offset} accepted.");
            }

            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: depth.AsSpan(start: offset),
                value: 0);
        }

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: format.AsSpan(start: 4),
            value: 45);

        if (TextureStripDepthPolicy.TryNormalize(
                metadata: metadata,
                normalized: out var _)
            || TextureStripDepthPolicy.TryNormalize(
                metadata: metadata with
                {
                    State =
                    [
                        new PipelineStateRecord(
                            Kind: 21,
                            Bytes: depth)
                    ]
                },
                normalized: out var _)
            || TextureStripDepthPolicy.TryNormalize(
                metadata: metadata with
                {
                    State =
                    [
                        new PipelineStateRecord(
                            Kind: 21,
                            Bytes: depth),
                        new PipelineStateRecord(
                            Kind: 16,
                            Bytes: new byte[4])
                    ]
                },
                normalized: out var _))
        {
            throw new InvalidOperationException(message: "Unsupported DSV format or malformed depth state accepted.");
        }

        Console.WriteLine(
            value: "sRGB texture-strip inactive DSV normalization and active-depth rejection passed (CPU only).");
    }
}
