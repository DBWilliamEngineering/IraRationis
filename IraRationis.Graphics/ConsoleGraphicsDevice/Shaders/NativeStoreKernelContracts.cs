using System.Runtime.InteropServices;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Compute.Models;
using IraRationis.Shaders.Native;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyHeterogeneousStoreKernel(NativeProgram program)
    {
        VerifyFixedIndexedStoreContracts();

        // Same legal descriptor proof, but distinct values and widths are written after
        // the source registers change. No captured proprietary shader is embedded.
        uint[] code =
        [
            0xBE820305, 0xBE830380, 0xBE860387, 0xF4080001, 0xFA000000,
            0x7E000206, 0x7E020288, 0x7E040289, 0xBF8CC07F,
            0xE07C0000, 0x80000000,
            0x7E00028B, 0xE0700020, 0x80000000,
            0x7E02028C, 0xE0740040, 0x80000000, 0xBF810000
        ];

        if (!NativeBufferStoreCompiler.TryDecode(program: program with
            {
                Code = MemoryMarshal.AsBytes(code.AsSpan()).ToArray()
            }, plan: out var plan)
            || !plan.RelocatedScalarTable
            || !plan.ScalarStores.AsSpan().SequenceEqual(new NativeScalarStore[]
            {
                new(0, 3, 7, 8, 9, 0),
                new(32, 1, 11, 0, 0, 0),
                new(64, 2, 11, 12, 0, 0)
            })
            || !plan.TryGetWriteWords(1, 1, 1, 0, 18, out var words)
            || words != 18
            || plan.TryGetWriteWords(1, 1, 1, 0, 17, out var _)
            || !NativeStoreKernelCompiler.TryLower(plan, out var kernel)
            || kernel.Layout != NativeStoreKernelLayout.RawScalar
            || kernel.RequiresConstant
            || !kernel.Source.Contains("Output.Store3(0u, uint3(0x00000007u, 0x00000008u, 0x00000009u));", StringComparison.Ordinal)
            || !kernel.Source.Contains("Output.Store(32u, 0x0000000Bu);", StringComparison.Ordinal)
            || !kernel.Source.Contains("Output.Store2(64u, uint2(0x0000000Bu, 0x0000000Cu));", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Heterogeneous scalar-store lowering contract failed.");
        }

        Span<uint> result = stackalloc uint[18];
        result.Fill(0xFFFFFFFFU);

        foreach (var store in plan.ScalarStores)
        {
            store.CopyWords(result.Slice((int)(store.Offset / sizeof(uint)), store.Width));
        }

        for (var i = 0; i < result.Length; i++)
        {
            var expected = i switch
            {
                0 => 7U, 1 => 8U, 2 => 9U, 8 or 16 => 11U, 17 => 12U,
                _ => 0xFFFFFFFFU
            };

            if (result[i] != expected)
            {
                throw new InvalidOperationException("Scalar-store effect modified an unrelated word.");
            }
        }

        var malformed = plan with { ScalarStores = plan.ScalarStores.SetItem(1, new NativeScalarStore(4, 1, 11, 0, 0, 0)) };

        if (malformed.TryGetWriteWords(1, 1, 1, 0, 18, out var _)
            || NativeStoreKernelCompiler.TryLower(malformed, out var _))
        {
            throw new InvalidOperationException("Overlapping scalar effect escaped validation.");
        }

        // Compiling an authored kernel verifies host bytecode, not GPU execution.
        if (CompileShaderUncached(source: kernel.Source, profile: "cs_5_1", report: Console.Error) is not { Length: > 0 })
        {
            throw new InvalidOperationException("Host scalar-store HLSL compiler rejected the proved kernel.");
        }

        var strided = plan with
        {
            Indexed = true, Strided = true, RelocatedScalarTable = false,
            ScalarStores = default, ScalarStoreOffsets = default,
            ByteOffset = 0, WordsPerStore = 2, First = 11, Second = 12, Third = 0, Fourth = 0
        };

        if (!NativeStoreKernelCompiler.TryLower(strided, out var strideKernel)
            || strideKernel.Layout != NativeStoreKernelLayout.RawStrided
            || !strideKernel.RequiresConstant
            || !strideKernel.Source.Contains("id.x > (size - width) / StrideBytes", StringComparison.Ordinal)
            || CompileShaderUncached(source: strideKernel.Source, profile: "cs_5_1", report: Console.Error) is not { Length: > 0 })
        {
            throw new InvalidOperationException("Host strided-store HLSL contract failed.");
        }

        // The current normalized ABI does not guess a structured UAV layout.
        if (NativeStoreKernelCompiler.TryLower(plan with { Output = plan.Output with { ShapeOrStride = 16 } }, out var _))
        {
            throw new InvalidOperationException("Unproved structured binding admitted.");
        }

        Console.Error.WriteLine("[graphics-probe] Heterogeneous scalar-store effects, preserved gaps, overlap rejection and host HLSL compilation passed (no GPU dispatch).");
    }
}
