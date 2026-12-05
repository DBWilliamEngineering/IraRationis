/*
 * @file PipelineResourceDeclaration.cs
 * @description Records a declared shader view and its register range.
 * @author Damon William
 * @date 2026-12-04
 */

namespace IraRationis.Shaders.Containers.Models;

public readonly record struct PipelineResourceDeclaration(PipelineResourceType Type, uint Space,
    uint FirstRegister, uint LastRegister, PipelineResourceShape Shape, uint Flags);
