// /*
//  * @file ComputeBindingPlan.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\RootSignatures\ComputeBindingPlan.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file ComputeBindingPlan.cs
 * @description Resolves the declared compute resource routes across guest and desktop root layouts.
 * @author Damon William
 * @date 2026-12-04
 * @details Guest locations are retained when a captured signature omits their desktop bindings. Consumers establish a host layout and prove resource authority before submission.
 */

using System.Collections.Immutable;
using IraRationis.Graphics.RootSignatures.Models;
using IraRationis.Shaders.Containers;
using IraRationis.Shaders.Containers.Models;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Graphics.RootSignatures;

public static class ComputeBindingPlan
{
    private const uint GuestShaderResource = 0;

    private const uint GuestSampler = 1;

    private const uint GuestConstantBuffer = 2;

    private const uint GuestUnorderedAccess = 3;

    private const uint HostShaderResource = 0;

    private const uint HostUnorderedAccess = 1;

    private const uint HostConstantBuffer = 2;

    private const uint HostSampler = 3;

    private const uint MaximumConstantWords = 64;

    private const int MaximumUsedResources = 512;

    private const int MaximumNativeRoots = 4096;

    public static ImmutableArray<ComputeResourceRoute> Read(
        ReadOnlyMemory<byte> shader,
        ReadOnlySpan<byte> root)
    {
        var container = ShaderContainer.Parse(memory: shader);
        var programs = NativeProgramReader.Read(container: container);

        if (programs is not [var program] || program.Stage != NativeShaderStage.Compute)
        {
            throw new InvalidDataException(message: "A compute binding plan requires one native compute program.");
        }

        return Read(
            container: container,
            program: program,
            root: root);
    }

    internal static ImmutableArray<ComputeResourceRoute> Read(
        ShaderContainer container,
        NativeProgram program,
        ReadOnlySpan<byte> root)
    {
        if (program.Stage != NativeShaderStage.Compute || !RootDescriptorResolver.IsComputeRoot(blob: root))
        {
            throw new InvalidDataException(message: "Compute stage or serialized root layout is invalid.");
        }

        var resources = NativeBindingMetadata.ReadArchiveResources(table: program.UsedResources);
        var nativeRoots = NativeBindingMetadata.ReadArchiveRoots(layout: program.RootLayout);

        if (resources.Length > MaximumUsedResources || nativeRoots.Length > MaximumNativeRoots)
        {
            throw new InvalidDataException(message: "Compute binding layout exceeds the preparation budget.");
        }

        var declarations = PipelineResourceTable.Read(container: container);
        var routes = ImmutableArray.CreateBuilder<ComputeResourceRoute>(initialCapacity: resources.Length);
        var occupied = new HashSet<(uint Kind, uint Register, uint Space)>();

        foreach (var resource in resources)
        {
            var nativeRoot = FindNativeRoot(
                resource: resource,
                nativeRoots: nativeRoots);

            var route = FindRoute(
                root: root,
                declarations: declarations.AsSpan(),
                resource: resource,
                nativeRoot: nativeRoot);

            if (!occupied.Add(item: (resource.Kind, resource.Register, route.Declaration.Space)))
            {
                throw new InvalidDataException(
                    message: $"Compute resource {resource.Kind}:{resource.Register} is routed twice.");
            }

            routes.Add(item: route);
        }

        return routes.MoveToImmutable();
    }

    private static NativeRootBinding FindNativeRoot(
        NativeResourceBinding resource,
        ReadOnlySpan<NativeRootBinding> nativeRoots)
    {
        NativeRootBinding? match = null;

        foreach (var root in nativeRoots)
        {
            if (root.Kind != resource.RootKind
                || root.TableDword != resource.TableDword
                || root.Register != resource.Register
                || root.UserData != resource.UserData
                || root.Slot != resource.Slot)
            {
                continue;
            }

            if (match.HasValue)
            {
                throw new InvalidDataException(
                    message: $"Compute resource {resource.Kind}:{resource.Register} has ambiguous native roots.");
            }

            match = root;
        }

        return match
            ?? throw new InvalidDataException(
                message: $"Compute resource {resource.Kind}:{resource.Register} has no matching native root.");
    }

    private static ComputeResourceRoute FindRoute(
        ReadOnlySpan<byte> root,
        ReadOnlySpan<PipelineResourceDeclaration> declarations,
        NativeResourceBinding resource,
        NativeRootBinding nativeRoot)
    {
        var form = (ComputeBindingForm)resource.RootKind;

        var constantWords = form == ComputeBindingForm.Constants
            ? nativeRoot.ScalarRegisterCount
            : 0;

        ComputeResourceRoute? declared = null;
        ComputeResourceRoute? routed = null;
        var ambiguousDeclaration = false;

        foreach (var declaration in declarations)
        {
            if (resource.Register < declaration.FirstRegister
                || resource.Register > declaration.LastRegister
                || ToGuestKind(type: declaration.Type) != resource.Kind
                || !IsGuestFormValid(
                    form: form,
                    resource: resource,
                    declaration: declaration,
                    constantWords: constantWords))
            {
                continue;
            }

            var route = ResolveCapturedHostBinding(
                root: root,
                declaration: declaration,
                resource: resource,
                form: form,
                constantWords: constantWords);

            ambiguousDeclaration |= declared.HasValue;
            declared = route;

            if (!route.HasCapturedHostBinding)
            {
                continue;
            }

            if (routed.HasValue)
            {
                throw new InvalidDataException(
                    message:
                    $"Compute resource {resource.Kind}:{resource.Register} has ambiguous register spaces or declarations.");
            }

            routed = route;
        }

        if (routed.HasValue)
        {
            return routed.Value;
        }

        if (!ambiguousDeclaration && declared.HasValue)
        {
            return declared.Value;
        }

        var reason = ambiguousDeclaration
            ? "an ambiguous shader declaration"
            : "no compatible shader declaration";

        throw new InvalidDataException(
            message:
            $"Compute resource {resource.Kind}:{resource.Register} in guest slot {resource.Slot} has {reason}.");
    }

    private static bool IsGuestFormValid(
        ComputeBindingForm form,
        NativeResourceBinding resource,
        PipelineResourceDeclaration declaration,
        uint constantWords)
    {
        return form switch
        {
            ComputeBindingForm.Table => resource.TryGetTableByteOffset(offset: out var _),
            ComputeBindingForm.Constants => resource.Kind == GuestConstantBuffer
                && constantWords is > 0 and <= MaximumConstantWords,
            ComputeBindingForm.RootView => CanUseRootView(declaration: declaration),
            ComputeBindingForm.StaticSampler => resource.Kind == GuestSampler,
            var _ => false
        };
    }

    private static ComputeResourceRoute ResolveCapturedHostBinding(
        ReadOnlySpan<byte> root,
        PipelineResourceDeclaration declaration,
        NativeResourceBinding resource,
        ComputeBindingForm form,
        uint constantWords)
    {
        var route = new ComputeResourceRoute(
            Form: form,
            Guest: resource,
            Declaration: declaration,
            ConstantWords: constantWords,
            HasCapturedHostBinding: false,
            HostParameter: null,
            HostDescriptorIndex: null);

        var register = resource.Register;
        var space = declaration.Space;
        var slot = resource.Slot;
        var rangeKind = ToHostKind(guestKind: resource.Kind);
        var singleRegister = declaration.FirstRegister == declaration.LastRegister;

        switch (form)
        {
            case ComputeBindingForm.Table when RootDescriptorResolver.TryResolveComputeRange(
                    blob: root,
                    kind: rangeKind,
                    register: register,
                    firstRegister: declaration.FirstRegister,
                    lastRegister: declaration.LastRegister,
                    space: space,
                    binding: out var table)
                && table.Parameter == slot:

                return route with
                {
                    HasCapturedHostBinding = true, HostParameter = slot, HostDescriptorIndex = table.DescriptorIndex
                };

            case ComputeBindingForm.Constants when singleRegister
                && RootDescriptorResolver.HasComputeConstants(
                    blob: root,
                    slot: slot,
                    register: register,
                    space: space,
                    words: constantWords):
            case ComputeBindingForm.RootView when singleRegister
                && RootDescriptorResolver.HasComputeRootView(
                    blob: root,
                    slot: slot,
                    rangeKind: rangeKind,
                    register: register,
                    space: space):

                return route with { HasCapturedHostBinding = true, HostParameter = slot };

            case ComputeBindingForm.StaticSampler when singleRegister
                && RootDescriptorResolver.HasComputeStaticSampler(
                    blob: root,
                    register: register,
                    space: space):

                return route with { HasCapturedHostBinding = true };

            default:

                return route;
        }
    }

    private static bool CanUseRootView(
        PipelineResourceDeclaration declaration)
    {
        return declaration.Type is PipelineResourceType.ConstantBuffer
            or PipelineResourceType.RawShaderResource
            or PipelineResourceType.StructuredShaderResource
            or PipelineResourceType.RawUnorderedAccess
            or PipelineResourceType.StructuredUnorderedAccess;
    }

    private static uint ToGuestKind(
        PipelineResourceType type)
    {
        return type switch
        {
            PipelineResourceType.Sampler => GuestSampler,
            PipelineResourceType.ConstantBuffer => GuestConstantBuffer,
            >= PipelineResourceType.TypedShaderResource and <= PipelineResourceType.StructuredShaderResource =>
                GuestShaderResource,
            >= PipelineResourceType.TypedUnorderedAccess
                and <= PipelineResourceType.StructuredUnorderedAccessWithCounter => GuestUnorderedAccess,
            var _ => uint.MaxValue
        };
    }

    private static uint ToHostKind(
        uint guestKind)
    {
        return guestKind switch
        {
            GuestShaderResource => HostShaderResource,
            GuestUnorderedAccess => HostUnorderedAccess,
            GuestConstantBuffer => HostConstantBuffer,
            GuestSampler => HostSampler,
            var _ => uint.MaxValue
        };
    }
}
