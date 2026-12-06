// /*
//  * @file PipelineResourceDeclaration.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Containers\Models\PipelineResourceDeclaration.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file PipelineResourceDeclaration.cs
 * @description Records a declared shader view and its register range.
 * @author Damon William
 * @date 2026-12-04
 */

namespace IraRationis.Shaders.Containers.Models;

public readonly record struct PipelineResourceDeclaration(
    PipelineResourceType Type,
    uint Space,
    uint FirstRegister,
    uint LastRegister,
    PipelineResourceShape Shape,
    uint Flags);
