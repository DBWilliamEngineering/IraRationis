// /*
//  * @file PipelineResourceType.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Containers\Models\PipelineResourceType.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-04-2026::17:12:20
//  */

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
