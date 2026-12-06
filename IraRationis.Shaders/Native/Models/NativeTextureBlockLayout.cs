// /*
//  * @file NativeTextureBlockLayout.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Native\Models\NativeTextureBlockLayout.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

/*
 * @file NativeTextureBlockLayout.cs
 * @description Recognizes the shared native binding layout for image-to-block compute shaders.
 * @author Damon William
 * @date 2026-12-02
 */

namespace IraRationis.Shaders.Native.Models;

public readonly record struct NativeTextureBlockLayout(
    ulong InputOffset,
    ulong OutputOffset,
    ulong ConstantsOffset)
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
            return InputOffset == InputTableOffset
                && OutputOffset == WideOutputOffset
                && ConstantsOffset == WideConstantsOffset;
        }
    }

    public static bool TryRead(
        NativeProgram program,
        out NativeTextureBlockLayout layout)
    {
        if (TryReadCandidate(
                program: program,
                layout: out var candidate,
                outputRegister: out var _)
            && candidate.IsLegacyLayout)
        {
            layout = candidate;

            return true;
        }

        layout = default(NativeTextureBlockLayout);

        return false;
    }

    // A binding candidate is not an executable shader contract. Native code identity,
    // instruction semantics, live view formats and resource ownership are separate checks.
    public static bool TryReadCandidate(
        NativeProgram program,
        out NativeTextureBlockLayout layout,
        out uint outputRegister)
    {
        layout = default(NativeTextureBlockLayout);
        outputRegister = 0;

        if (!HasCandidateShape(program: program))
        {
            return false;
        }

        var bindings = NativeBindingMetadata.ReadArchiveResources(table: program.UsedResources);

        return TryReadBindings(
            bindings: bindings,
            layout: out layout,
            outputRegister: out outputRegister);
    }

    public static bool TryReadCandidate(
        NativeProgram program,
        ReadOnlySpan<NativeResourceBinding> bindings,
        out NativeTextureBlockLayout layout,
        out uint outputRegister)
    {
        layout = default(NativeTextureBlockLayout);
        outputRegister = 0;

        return HasCandidateShape(program: program)
            && TryReadBindings(
                bindings: bindings,
                layout: out layout,
                outputRegister: out outputRegister);
    }

    private static bool HasCandidateShape(
        NativeProgram program)
    {
        return program.Stage == NativeShaderStage.Compute
            && program.Wave64
            && program.Threads is [GroupWidth, GroupHeight, GroupDepth]
            && program.LocalBytes == 0;
    }

    internal static bool TryReadBindings(
        ReadOnlySpan<NativeResourceBinding> bindings,
        out NativeTextureBlockLayout layout,
        out uint outputRegister)
    {
        layout = default(NativeTextureBlockLayout);
        outputRegister = 0;

        if (bindings.Length != BindingCount
            || !NativeBindingMetadata.TryFindUnique(
                bindings: bindings,
                kind: ShaderResourceKind,
                register: SourceRegister,
                rootKind: ResourceTableKind,
                result: out var input)
            || !NativeBindingMetadata.TryFindUnique(
                bindings: bindings,
                kind: ConstantBufferKind,
                register: ConstantsRegister,
                rootKind: ResourceTableKind,
                result: out var constants)
            || !NativeBindingMetadata.TryFindUnique(
                bindings: bindings,
                kind: SamplerKind,
                register: SamplerRegister,
                rootKind: SamplerRootKind,
                result: out var sampler)
            || input.ShapeOrStride != ImageShape
            || constants.ShapeOrStride != 0
            || sampler.TableDword != 0
            || sampler.ShapeOrStride != 0
            || sampler.DescriptorDwords != BufferDescriptorWords
            || sampler.Slot != ResourceTableSlot
            || sampler.UserData != 0
            || !MatchesResourceSlot(
                binding: input,
                descriptorWords: ImageDescriptorWords,
                expectedOffset: InputTableOffset)
            || !constants.TryGetTableByteOffset(offset: out var constantsOffset)
            || !MatchesResourceSlot(
                binding: constants,
                descriptorWords: BufferDescriptorWords,
                expectedOffset: constantsOffset))
        {
            return false;
        }

        var hasWideOutput = NativeBindingMetadata.TryFindUnique(
            bindings: bindings,
            kind: UnorderedAccessKind,
            register: WideDestinationRegister,
            rootKind: ResourceTableKind,
            result: out var wideOutput);

        var hasNarrowOutput = NativeBindingMetadata.TryFindUnique(
            bindings: bindings,
            kind: UnorderedAccessKind,
            register: NarrowDestinationRegister,
            rootKind: ResourceTableKind,
            result: out var narrowOutput);

        if (hasWideOutput == hasNarrowOutput)
        {
            return false;
        }

        var output = hasWideOutput
            ? wideOutput
            : narrowOutput;

        var outputOffset = hasWideOutput
            ? WideOutputOffset
            : NarrowOutputOffset;

        if (output.ShapeOrStride != ImageShape
            || !MatchesResourceSlot(
                binding: output,
                descriptorWords: ImageDescriptorWords,
                expectedOffset: outputOffset)
            || (hasWideOutput
                ? constantsOffset is not (WideConstantsOffset or ExtendedConstantsOffset)
                : constantsOffset != ExtendedConstantsOffset))
        {
            return false;
        }

        layout = new NativeTextureBlockLayout(
            InputOffset: InputTableOffset,
            OutputOffset: outputOffset,
            ConstantsOffset: constantsOffset);

        outputRegister = output.Register;

        return true;
    }

    private static bool MatchesResourceSlot(
        NativeResourceBinding binding,
        byte descriptorWords,
        ulong expectedOffset)
    {
        return binding.Slot == ResourceTableSlot
            && binding.UserData == ResourceTableUserData
            && binding.DescriptorDwords == descriptorWords
            && binding.TryGetTableByteOffset(offset: out var offset)
            && offset == expectedOffset;
    }
}
