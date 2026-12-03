/*
 * @file NativeTextureBlockLayout.cs
 * @description Recognizes the shared native binding layout for image-to-block compute shaders.
 * @author Damon William
 * @date 2026-12-02
 */

namespace IraRationis.Shaders.Native.Models;

public readonly record struct NativeTextureBlockLayout(ulong InputOffset, ulong OutputOffset, ulong ConstantsOffset)
{
    private const int GroupWidth = 8;
    private const int GroupHeight = 8;
    private const int GroupDepth = 1;
    private const int BindingCount = 4;
    private const uint ShaderResourceKind = 0;
    private const uint SamplerKind = 1;
    private const uint ConstantBufferKind = 2;
    private const uint UnorderedAccessKind = 3;
    private const uint ResourceTableKind = 3;
    private const uint SamplerRootKind = 4;
    private const uint SourceRegister = 71;
    private const uint WideDestinationRegister = 7;
    private const uint NarrowDestinationRegister = 6;
    private const uint ConstantsRegister = 5;
    private const uint SamplerRegister = 0;
    private const byte ResourceTableSlot = 0;
    private const byte ResourceTableUserData = 4;
    private const byte ImageDescriptorWords = 8;
    private const byte BufferDescriptorWords = 4;
    private const uint ImageShape = 4;
    private const ulong InputTableOffset = 0;
    private const ulong WideOutputOffset = ImageDescriptorWords * sizeof(uint);
    private const ulong WideConstantsOffset = WideOutputOffset + ImageDescriptorWords * sizeof(uint);
    private const ulong NarrowOutputOffset = WideConstantsOffset;
    private const ulong ExtendedConstantsOffset = NarrowOutputOffset + ImageDescriptorWords * sizeof(uint);

    // Existing lowering and host binding code only support the original u7 layout.
    public bool IsLegacyLayout
    {
        get
        {
            return InputOffset == InputTableOffset && OutputOffset == WideOutputOffset &&
                   ConstantsOffset == WideConstantsOffset;
        }
    }

    public static bool TryRead(NativeProgram program, out NativeTextureBlockLayout layout)
    {
        if (TryReadCandidate(program, out var candidate, out _) && candidate.IsLegacyLayout)
        {
            layout = candidate;

            return true;
        }

        layout = default;

        return false;
    }

    // A binding candidate is not an executable shader contract. Native code identity,
    // instruction semantics, live view formats and resource ownership are separate checks.
    public static bool TryReadCandidate(NativeProgram program, out NativeTextureBlockLayout layout,
        out uint outputRegister)
    {
        layout = default;
        outputRegister = 0;

        if (!HasCandidateShape(program))
        {
            return false;
        }

        var bindings = NativeBindingMetadata.ReadArchiveResources(program.UsedResources);

        return TryReadBindings(bindings, out layout, out outputRegister);
    }

    public static bool TryReadCandidate(NativeProgram program, ReadOnlySpan<NativeResourceBinding> bindings,
        out NativeTextureBlockLayout layout, out uint outputRegister)
    {
        layout = default;
        outputRegister = 0;

        return HasCandidateShape(program) && TryReadBindings(bindings, out layout, out outputRegister);
    }

    private static bool HasCandidateShape(NativeProgram program)
    {
        return program.Stage == NativeShaderStage.Compute && program.Wave64 &&
               program.Threads is [GroupWidth, GroupHeight, GroupDepth] && program.LocalBytes == 0;
    }

    internal static bool TryReadBindings(ReadOnlySpan<NativeResourceBinding> bindings,
        out NativeTextureBlockLayout layout, out uint outputRegister)
    {
        layout = default;
        outputRegister = 0;

        if (bindings.Length != BindingCount ||
            !NativeBindingMetadata.TryFindUnique(bindings, ShaderResourceKind, SourceRegister, ResourceTableKind,
                out var input) ||
            !NativeBindingMetadata.TryFindUnique(bindings, ConstantBufferKind, ConstantsRegister, ResourceTableKind,
                out var constants) ||
            !NativeBindingMetadata.TryFindUnique(bindings, SamplerKind, SamplerRegister, SamplerRootKind,
                out var sampler) ||
            input.ShapeOrStride != ImageShape || constants.ShapeOrStride != 0 ||
            sampler.TableDword != 0 || sampler.ShapeOrStride != 0 || sampler.DescriptorDwords != BufferDescriptorWords
            ||
            sampler.Slot != ResourceTableSlot || sampler.UserData != 0 ||
            !MatchesResourceSlot(input, ImageDescriptorWords, InputTableOffset) ||
            !constants.TryGetTableByteOffset(out var constantsOffset) ||
            !MatchesResourceSlot(constants, BufferDescriptorWords, constantsOffset))
        {
            return false;
        }

        var hasWideOutput = NativeBindingMetadata.TryFindUnique(bindings, UnorderedAccessKind, WideDestinationRegister,
            ResourceTableKind, out var wideOutput);
        var hasNarrowOutput = NativeBindingMetadata.TryFindUnique(bindings, UnorderedAccessKind,
            NarrowDestinationRegister,
            ResourceTableKind, out var narrowOutput);

        if (hasWideOutput == hasNarrowOutput)
        {
            return false;
        }

        var output = hasWideOutput ? wideOutput : narrowOutput;
        var outputOffset = hasWideOutput ? WideOutputOffset : NarrowOutputOffset;

        if (output.ShapeOrStride != ImageShape || !MatchesResourceSlot(output, ImageDescriptorWords, outputOffset) ||
            (hasWideOutput
                ? constantsOffset is not (WideConstantsOffset or ExtendedConstantsOffset)
                : constantsOffset != ExtendedConstantsOffset))
        {
            return false;
        }

        layout = new NativeTextureBlockLayout(InputTableOffset, outputOffset, constantsOffset);
        outputRegister = output.Register;

        return true;
    }

    private static bool MatchesResourceSlot(NativeResourceBinding binding, byte descriptorWords, ulong expectedOffset)
    {
        return binding.Slot == ResourceTableSlot &&
               binding.UserData == ResourceTableUserData &&
               binding.DescriptorDwords == descriptorWords &&
               binding.TryGetTableByteOffset(out var offset) &&
               offset == expectedOffset;
    }
}
