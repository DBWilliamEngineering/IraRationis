using System.Buffers.Binary;
using System.Runtime.InteropServices;
using IraRationis.Shaders.Compute;
using IraRationis.Shaders.Compute.Models;
using IraRationis.Shaders.Native;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyFixedIndexedStoreContracts()
    {
        // Authored program: save hardware group X, construct a descriptor table address,
        // calculate global invocation X, then write two constant DWORDs in a 16-byte record.
        // Neither the program identity nor the register numbering selects the translator.
        uint[] code =
        [
            0xBE820305, 0xBE850380, 0xD7460002, 0x04010C02,
            0xF4080102, 0xFA000020, 0x7E000287, 0x7E020289,
            0xBF8CC07F, 0xE0742000, 0x80010002, 0xBF810000
        ];
        uint[] roots = [3, 8, 1, 17, 4];
        uint[] resources = [0x303, 8, 17, 16, 0x404];
        var metadata = new byte[0x34];
        BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(0x24), 0x8A);
        BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(0x28), 64);
        BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(0x2C), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(0x30), 1);

        var program = new NativeProgram(
            NativeShaderStage.Compute, true, 3, 10, 0,
            MemoryMarshal.AsBytes(roots.AsSpan()).ToArray(),
            MemoryMarshal.AsBytes(resources.AsSpan()).ToArray(),
            [64, 1, 1], MemoryMarshal.AsBytes(code.AsSpan()).ToArray())
        {
            StageMetadata = metadata
        };

        if (!NativeBufferStoreCompiler.TryDecode(program, out var plan)
            || plan.FixedIndexedGroupWidth != 64 || plan.StoreGroupWidth != 64
            || !plan.Indexed || !plan.Strided || plan.Typed || plan.WordsPerStore != 2
            || plan.First != 7 || plan.Second != 9 || plan.Output.TableDword != 8
            || plan.Output.ShapeOrStride != 16
            || !plan.TryGetWriteWords(2, 1, 1, 16, 512, out var extent) || extent != 510
            || plan.TryGetWriteWords(2, 1, 1, 16, 509, out var _)
            || plan.TryGetWriteWords(2, 1, 1, 20, 512, out var _)
            || plan.TryGetWriteWords(2, 2, 1, 16, 1024, out var _)
            || !plan.TryGetWriteWords(0, 1, 1, 16, 512, out var empty) || empty != 0
            || !NativeStoreKernelCompiler.TryLower(plan, out var kernel)
            || kernel.Layout != NativeStoreKernelLayout.StructuredIndexed || kernel.RequiresConstant
            || !kernel.Source.Contains("[numthreads(64,1,1)]", StringComparison.Ordinal)
            || !kernel.Source.Contains("Output[id.x].Words[0] = 0x00000007u;", StringComparison.Ordinal)
            || !kernel.Source.Contains("Output[id.x].Words[1] = 0x00000009u;", StringComparison.Ordinal)
            || CompileShaderUncached(kernel.Source, "cs_5_1", Console.Error) is not { Length: > 0 })
        {
            throw new InvalidOperationException("Fixed-index structured store contract failed.");
        }

        // The same proved address expression works for a 32-lane thread group, with
        // different shift and hardware metadata. It must not be silently treated as 64.
        code[3] = 0x04010A02;
        var metadata32 = (byte[])metadata.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(metadata32.AsSpan(0x28), 32);
        var program32 = program with
        {
            Wave64 = false,
            Threads = [32, 1, 1],
            StageMetadata = metadata32,
            Code = MemoryMarshal.AsBytes(code.AsSpan()).ToArray()
        };

        if (!NativeBufferStoreCompiler.TryDecode(program32, out var plan32)
            || plan32.StoreGroupWidth != 32
            || !plan32.TryGetWriteWords(2, 1, 1, 16, 256, out var extent32) || extent32 != 254
            || !NativeStoreKernelCompiler.TryLower(plan32, out var kernel32)
            || !kernel32.Source.Contains("[numthreads(32,1,1)]", StringComparison.Ordinal)
            || CompileShaderUncached(kernel32.Source, "cs_5_1", Console.Error) is not { Length: > 0 })
        {
            throw new InvalidOperationException("Wave32 fixed-index store contract failed.");
        }

        var disabledGroup = (byte[])metadata.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(disabledGroup.AsSpan(0x24), 0xA);

        if (NativeBufferStoreCompiler.TryDecode(program with { StageMetadata = [] }, out var _)
            || NativeBufferStoreCompiler.TryDecode(program with { StageMetadata = disabledGroup }, out var _)
            || NativeBufferStoreCompiler.TryDecode(program with { Threads = [32, 1, 1] }, out var _))
        {
            throw new InvalidOperationException("Unproved hardware invocation layout admitted.");
        }

        code[3] = 0x04010C02;
        code[5] = 0xFA000000;
        RejectFixedStoreMutation(program, code, "descriptor-table offset mismatch");
        code[5] = 0xFA000020;
        code[0] = 0xBE820304;
        RejectFixedStoreMutation(program, code, "group-ID replaced with table pointer");
        code[0] = 0xBE820305;
        code[7] = 0x7E040289;
        RejectFixedStoreMutation(program, code, "index register overwritten by constant");
        code[7] = 0x7E020289;
        code[8] = 0xBF800000;
        RejectFixedStoreMutation(program, code, "descriptor load without completion wait");

        // A first-record scalar store can use the same structured host ABI. It must
        // modify only its selected word and must not be mistaken for a raw UAV.
        var scalar = new NativeBufferStorePlan(plan.Output with { TableDword = 0 }, false, false, 1, 23, 0, 0, 0)
        {
            ByteOffset = 12
        };

        if (!NativeStoreKernelCompiler.TryLower(scalar, out var scalarKernel)
            || scalarKernel.Layout != NativeStoreKernelLayout.StructuredScalar
            || !scalarKernel.Source.Contains("Output[id.x].Words[3] = 0x00000017u;", StringComparison.Ordinal)
            || CompileShaderUncached(scalarKernel.Source, "cs_5_1", Console.Error) is not { Length: > 0 }
            || NativeStoreKernelCompiler.TryLower(scalar with { ByteOffset = 16 }, out var _))
        {
            throw new InvalidOperationException("Structured scalar-store host ABI contract failed.");
        }

        Console.Error.WriteLine("[graphics-probe] Fixed-index wave32/wave64 address provenance, descriptor offsets, structured extents and host HLSL contracts passed (no GPU dispatch).");
    }

    private static void RejectFixedStoreMutation(NativeProgram program, uint[] code, string reason)
    {
        if (NativeBufferStoreCompiler.TryDecode(program with
            {
                Code = MemoryMarshal.AsBytes(code.AsSpan()).ToArray()
            }, out var _))
        {
            throw new InvalidOperationException($"Unsafe fixed-index store admitted: {reason}.");
        }
    }
}
