/*
 * @file ComputeResourceRoute.cs
 * @description Connects guest user data, a declared shader view, and its host root location.
 * @author Damon William
 * @date 2026-12-04
 */

using IraRationis.Shaders.Containers.Models;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Graphics.RootSignatures.Models;

public readonly record struct ComputeResourceRoute(ComputeBindingForm Form, NativeResourceBinding Guest,
    PipelineResourceDeclaration Declaration, uint ConstantWords, bool HasCapturedHostBinding,
    uint? HostParameter, uint? HostDescriptorIndex);
