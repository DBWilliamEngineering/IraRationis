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
    private const uint DestinationRegister = 7;
    private const uint ConstantsRegister = 5;
    private const uint SamplerRegister = 0;
    private const byte ResourceTableSlot = 0;
    private const byte ResourceTableUserData = 4;
    private const byte ImageDescriptorWords = 8;
    private const byte BufferDescriptorWords = 4;
    private const uint ImageShape = 4;
    private const ulong InputTableOffset = 0;
    private const ulong OutputTableOffset = ImageDescriptorWords * sizeof(uint);
    private const ulong ConstantsTableOffset = OutputTableOffset + ImageDescriptorWords * sizeof(uint);

    public static bool TryRead(NativeProgram program, out NativeTextureBlockLayout layout)
    {
        layout = default;

        if (program.Stage != NativeShaderStage.Compute || !program.Wave64 ||
            program.Threads is not [GroupWidth, GroupHeight, GroupDepth] || program.LocalBytes != 0)
        {
            return false;
        }

        var bindings = NativeBindingMetadata.ReadArchiveResources(program.UsedResources);

        if (bindings.Length != BindingCount ||
            !NativeBindingMetadata.TryFindUnique(bindings, ShaderResourceKind, SourceRegister, ResourceTableKind,
                out var input) ||
            !NativeBindingMetadata.TryFindUnique(bindings, UnorderedAccessKind, DestinationRegister, ResourceTableKind,
                out var output) ||
            !NativeBindingMetadata.TryFindUnique(bindings, ConstantBufferKind, ConstantsRegister, ResourceTableKind,
                out var constants) ||
            !NativeBindingMetadata.TryFindUnique(bindings, SamplerKind, SamplerRegister, SamplerRootKind, out _) ||
            input.ShapeOrStride != ImageShape || output.ShapeOrStride != ImageShape ||
            !MatchesResourceSlot(input, ImageDescriptorWords, InputTableOffset) ||
            !MatchesResourceSlot(output, ImageDescriptorWords, OutputTableOffset) ||
            !MatchesResourceSlot(constants, BufferDescriptorWords, ConstantsTableOffset))
        {
            return false;
        }

        layout = new NativeTextureBlockLayout(InputTableOffset, OutputTableOffset, ConstantsTableOffset);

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
