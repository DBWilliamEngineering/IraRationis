/*
 * @file PipelineResourceType.cs
 * @description Defines resource types recorded in DXIL pipeline validation metadata.
 * @author Damon William
 * @date 2026-12-04
 */

namespace IraRationis.Shaders.Containers.Models;

public enum PipelineResourceType : uint
{
    Sampler = 1,
    ConstantBuffer,
    TypedShaderResource,
    RawShaderResource,
    StructuredShaderResource,
    TypedUnorderedAccess,
    RawUnorderedAccess,
    StructuredUnorderedAccess,
    StructuredUnorderedAccessWithCounter
}
