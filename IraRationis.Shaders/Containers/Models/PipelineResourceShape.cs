/*
 * @file PipelineResourceShape.cs
 * @description Describes the storage shape declared for a shader resource.
 * @author Damon William
 * @date 2026-12-04
 */

namespace IraRationis.Shaders.Containers.Models;

public enum PipelineResourceShape : uint
{
    Unspecified,
    Texture1D,
    Texture2D,
    Texture2DMultisampled,
    Texture3D,
    TextureCube,
    Texture1DArray,
    Texture2DArray,
    Texture2DMultisampledArray,
    TextureCubeArray,
    TypedBuffer,
    RawBuffer,
    StructuredBuffer,
    ConstantBuffer,
    Sampler,
    TextureBuffer,
    AccelerationStructure,
    FeedbackTexture2D,
    FeedbackTexture2DArray
}
