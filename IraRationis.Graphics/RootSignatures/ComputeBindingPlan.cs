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

    public static ImmutableArray<ComputeResourceRoute> Read(ReadOnlyMemory<byte> shader, ReadOnlySpan<byte> root)
    {
        var container = ShaderContainer.Parse(shader);
        var programs = NativeProgramReader.Read(container);

        if (programs is not [var program] || program.Stage != NativeShaderStage.Compute)
        {
            throw new InvalidDataException("A compute binding plan requires one native compute program.");
        }

        return Read(container, program, root);
    }

    internal static ImmutableArray<ComputeResourceRoute> Read(ShaderContainer container, NativeProgram program,
        ReadOnlySpan<byte> root)
    {
        if (program.Stage != NativeShaderStage.Compute || !RootDescriptorResolver.IsComputeRoot(root))
        {
            throw new InvalidDataException("Compute stage or serialized root layout is invalid.");
        }

        var resources = NativeBindingMetadata.ReadArchiveResources(program.UsedResources);
        var nativeRoots = NativeBindingMetadata.ReadArchiveRoots(program.RootLayout);

        if (resources.Length > MaximumUsedResources || nativeRoots.Length > MaximumNativeRoots)
        {
            throw new InvalidDataException("Compute binding layout exceeds the preparation budget.");
        }

        var declarations = PipelineResourceTable.Read(container);
        var routes = ImmutableArray.CreateBuilder<ComputeResourceRoute>(resources.Length);
        var occupied = new HashSet<(uint Kind, uint Register, uint Space)>();

        foreach (var resource in resources)
        {
            var nativeRoot = FindNativeRoot(resource, nativeRoots);
            var route = FindRoute(root, declarations.AsSpan(), resource, nativeRoot);

            if (!occupied.Add((resource.Kind, resource.Register, route.Declaration.Space)))
            {
                throw new InvalidDataException($"Compute resource {resource.Kind}:{resource.Register} is routed twice.");
            }

            routes.Add(route);
        }

        return routes.MoveToImmutable();
    }

    private static NativeRootBinding FindNativeRoot(NativeResourceBinding resource,
        ReadOnlySpan<NativeRootBinding> nativeRoots)
    {
        NativeRootBinding? match = null;

        foreach (var root in nativeRoots)
        {
            if (root.Kind != resource.RootKind || root.TableDword != resource.TableDword ||
                root.Register != resource.Register || root.UserData != resource.UserData || root.Slot != resource.Slot)
            {
                continue;
            }

            if (match.HasValue)
            {
                throw new InvalidDataException($"Compute resource {resource.Kind}:{resource.Register} has ambiguous native roots.");
            }

            match = root;
        }

        return match ?? throw new InvalidDataException(
            $"Compute resource {resource.Kind}:{resource.Register} has no matching native root.");
    }

    private static ComputeResourceRoute FindRoute(ReadOnlySpan<byte> root,
        ReadOnlySpan<PipelineResourceDeclaration> declarations, NativeResourceBinding resource,
        NativeRootBinding nativeRoot)
    {
        var form = (ComputeBindingForm)resource.RootKind;
        var constantWords = form == ComputeBindingForm.Constants ? nativeRoot.ScalarRegisterCount : 0;
        ComputeResourceRoute? declared = null;
        ComputeResourceRoute? routed = null;
        var ambiguousDeclaration = false;

        foreach (var declaration in declarations)
        {
            if (resource.Register < declaration.FirstRegister || resource.Register > declaration.LastRegister ||
                ToGuestKind(declaration.Type) != resource.Kind ||
                !IsGuestFormValid(form, resource, declaration, constantWords))
            {
                continue;
            }

            var route = ResolveCapturedHostBinding(root, declaration, resource, form, constantWords);
            ambiguousDeclaration |= declared.HasValue;
            declared = route;

            if (!route.HasCapturedHostBinding)
            {
                continue;
            }

            if (routed.HasValue)
            {
                throw new InvalidDataException($"Compute resource {resource.Kind}:{resource.Register} has ambiguous register spaces or declarations.");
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

        var reason = ambiguousDeclaration ? "an ambiguous shader declaration" : "no compatible shader declaration";

        throw new InvalidDataException($"Compute resource {resource.Kind}:{resource.Register} in guest slot {resource.Slot} has {reason}.");
    }

    private static bool IsGuestFormValid(ComputeBindingForm form, NativeResourceBinding resource,
        PipelineResourceDeclaration declaration, uint constantWords)
    {
        return form switch
        {
            ComputeBindingForm.Table => resource.TryGetTableByteOffset(out _),
            ComputeBindingForm.Constants => resource.Kind == GuestConstantBuffer &&
                                            constantWords is > 0 and <= MaximumConstantWords,
            ComputeBindingForm.RootView => CanUseRootView(declaration),
            ComputeBindingForm.StaticSampler => resource.Kind == GuestSampler,
            _ => false
        };
    }

    private static ComputeResourceRoute ResolveCapturedHostBinding(ReadOnlySpan<byte> root,
        PipelineResourceDeclaration declaration, NativeResourceBinding resource, ComputeBindingForm form, uint constantWords)
    {
        var route = new ComputeResourceRoute(form, resource, declaration, constantWords, false, null, null);
        var register = resource.Register;
        var space = declaration.Space;
        var slot = resource.Slot;
        var rangeKind = ToHostKind(resource.Kind);
        var singleRegister = declaration.FirstRegister == declaration.LastRegister;

        switch (form)
        {
            case ComputeBindingForm.Table when RootDescriptorResolver.TryResolveComputeRange(root, rangeKind, register,
                declaration.FirstRegister, declaration.LastRegister, space, out var table) && table.Parameter == slot:
                return route with
                {
                    HasCapturedHostBinding = true, HostParameter = slot, HostDescriptorIndex = table.DescriptorIndex
                };
            case ComputeBindingForm.Constants when singleRegister && RootDescriptorResolver.HasComputeConstants(root, slot, register, space,
                constantWords):
            case ComputeBindingForm.RootView when singleRegister &&
                RootDescriptorResolver.HasComputeRootView(root, slot, rangeKind, register, space):
                return route with { HasCapturedHostBinding = true, HostParameter = slot };
            case ComputeBindingForm.StaticSampler when singleRegister &&
                RootDescriptorResolver.HasComputeStaticSampler(root, register, space):
                return route with { HasCapturedHostBinding = true };
            default:
                return route;
        }
    }

    private static bool CanUseRootView(PipelineResourceDeclaration declaration)
    {
        return declaration.Type is PipelineResourceType.ConstantBuffer or
            PipelineResourceType.RawShaderResource or PipelineResourceType.StructuredShaderResource or
            PipelineResourceType.RawUnorderedAccess or PipelineResourceType.StructuredUnorderedAccess;
    }

    private static uint ToGuestKind(PipelineResourceType type)
    {
        return type switch
        {
            PipelineResourceType.Sampler => GuestSampler,
            PipelineResourceType.ConstantBuffer => GuestConstantBuffer,
            >= PipelineResourceType.TypedShaderResource and <= PipelineResourceType.StructuredShaderResource => GuestShaderResource,
            >= PipelineResourceType.TypedUnorderedAccess and <= PipelineResourceType.StructuredUnorderedAccessWithCounter => GuestUnorderedAccess,
            _ => uint.MaxValue
        };
    }

    private static uint ToHostKind(uint guestKind)
    {
        return guestKind switch
        {
            GuestShaderResource => HostShaderResource,
            GuestUnorderedAccess => HostUnorderedAccess,
            GuestConstantBuffer => HostConstantBuffer,
            GuestSampler => HostSampler,
            _ => uint.MaxValue
        };
    }
}
