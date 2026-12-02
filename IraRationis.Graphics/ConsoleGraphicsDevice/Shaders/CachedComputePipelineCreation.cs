/*
 * @file CachedComputePipelineCreation.cs
 * @description Admits verified cached LUT shaders through the existing executable compute pipeline path.
 * @author Damon William
 * @date 2026-11-28
 */

using System.Security.Cryptography;
using IraRationis.Graphics.Shaders;
using IraRationis.Graphics.Shaders.Models;
using IraRationis.Shaders.ColorLut;
using IraRationis.Shaders.Compute;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int CachedLutRootBytes = 7600;
    private const int CachedComputeStateBytes = 28;
    private const int CachedComputeOutputBytes = 20;
    private const int MaximumCachedLutPayloadBytes = 12_352;
    private const string CachedCurveStateHash = "BA07A1ABC0C22261758F2BB22355BEAFF397E7B85C1FB158BBDD8AA73DB51EF2";

    // Verified against the local console cache and the original SGD5 containers.
    private static readonly CachedComputeRecipe[] CachedLutRecipes =
    [
        new("two-segment curve", 0xCD4F512, CurveLutCompiler.ContainerHash, 2304,
            "23F02BD6ECE98BC613ABE800150CB2B79B68B30CF35997D24C83A9ACE3D59CFA", CachedCurveStateHash,
            "756DAA4FA7B1C5E1731C579634A18CB23F7C753DB171F4FEE56029AEAB0FBD9B", 248,
            "D43905279174AF340B0FAB8453BDBC4A7B0C468D342D35069721948E8BD566FD"),
        new("3D color transform", 0xCD4CFAB, Rdna2ColorLutCompiler.ContainerHash, MaximumCachedLutPayloadBytes,
            "EEC18453DC9823F3B806DF3B810A3DFE84B9F3E664DBF0F4FE15C30CAC2C2E64",
            "4A6DD9CFF244816FD2B765D66677F9D1F4A41A40A6A9A52D7D0F9781D522682D",
            "AB0927DFF5F1509BC125C8FA3E2DACD85E996CFBBBFF70C2C1BCC29BC398219B", 312,
            "9C3CBE63BFC96904D13ADC3D455E514CB4ED5E99916ECF49177B6388B5EF9848"),
        new("three-segment curve", 0xCD5066C, CurveLutCompiler.ThreeSegmentContainerHash, 3264,
            "9E723C1D3E017DC716C0B3A035C91147BC100D63484A8A65FFD27653E74F163E", CachedCurveStateHash,
            "FEA13C18536BA6060055090C2CB763FD0E7ECE29575DAE03AC1B863FABA702B7", 248,
            "5FA9076323E04A7AE56BD7CB0923D27E6699CCB333132C31EC4CDE93ECE7870A")
    ];

    private static IReadOnlyDictionary<CachedComputeRecipe, byte[]>? _cachedComputeSources;

    public static int ConfigureCachedComputePrograms(Func<int, byte[]?> readArchiveContainer)
    {
        ArgumentNullException.ThrowIfNull(readArchiveContainer);
        var sources = new Dictionary<CachedComputeRecipe, byte[]>();

        foreach (var recipe in CachedLutRecipes)
        {
            var candidate = readArchiveContainer(recipe.ArchiveMarkerOffset);

            if (candidate is not null && HasCachedPayloadHash(candidate, recipe.ContainerHash))
            {
                sources.Add(recipe, candidate.ToArray());
            }
        }

        Volatile.Write(ref _cachedComputeSources, sources);

        return sources.Count;
    }

    private static bool TryCreateCachedComputePipeline(nint address, Guid* iid, nint* output, out int result)
    {
        result = NotImplemented;
        var sources = Volatile.Read(ref _cachedComputeSources);

        if (sources is not { Count: > 0 } || address == 0)
        {
            return false;
        }

        const bool graphics = false;
        Span<byte> descriptor = stackalloc byte[CachedPipelineDescriptorReader.DescriptorBytes(graphics)];
        Span<CachedPipelineRange> ranges =
            stackalloc CachedPipelineRange[CachedPipelineDescriptorReader.RangeCount(graphics)];

        if (!TryReadGuestMemory((ulong)address, descriptor) ||
            !CachedPipelineDescriptorReader.TryDecode(descriptor, graphics, ranges, out var root) ||
            ranges[CachedPipelineDescriptorReader.StateRangeIndex].ByteCount != CachedComputeStateBytes ||
            ranges[CachedPipelineDescriptorReader.OutputRangeIndex].ByteCount != CachedComputeOutputBytes)
        {
            return false;
        }

        var code = ranges[CachedPipelineDescriptorReader.ShaderRangeStart];
        var bindings = ranges[CachedPipelineDescriptorReader.ShaderRangeStart + 1];
        var rootHandle = (nint)root;

        foreach (var (recipe, container) in sources)
        {
            if (code.ByteCount != recipe.CodeBytes || bindings.ByteCount != recipe.BindingBytes ||
                !MatchesCachedComputePayloads(ranges, recipe))
            {
                continue;
            }

            if (!MatchesCachedLutRoot(rootHandle))
            {
                TraceGraphicsSuccess($"[graphics] Cached compute pipeline root unverified: shader={recipe.Name}.");

                return false;
            }

            fixed (byte* shader = container)
            {
                var description = new ComputeDescription
                    { Root = rootHandle, Code = shader, Size = (nuint)container.Length };
                result = CreateComputePipelineCore(&description, 0, iid, output);
            }

            if (result == 0)
            {
                TraceGraphicsSuccess($"[graphics] Cached compute pipeline admitted: shader={recipe.Name}.");
            }

            return true;
        }

        return false;
    }

    private static bool MatchesCachedLutRoot(nint root)
    {
        if (!IsRootSignature(root))
        {
            return false;
        }

        var rootBlob = RootSignatureBlob(root);

        return rootBlob.Length == CachedLutRootBytes && CachedLutRootLayout.MatchesContainer(rootBlob.ToArray());
    }

    private static bool MatchesCachedComputePayloads(ReadOnlySpan<CachedPipelineRange> ranges,
        CachedComputeRecipe recipe)
    {
        Span<byte> snapshot = stackalloc byte[MaximumCachedLutPayloadBytes];

        return MatchesCachedRange(ranges[CachedPipelineDescriptorReader.ShaderRangeStart], recipe.CodeHash, snapshot) &&
               MatchesCachedRange(ranges[CachedPipelineDescriptorReader.StateRangeIndex], recipe.StateHash, snapshot) &&
               MatchesCachedRange(ranges[CachedPipelineDescriptorReader.OutputRangeIndex], recipe.OutputHash, snapshot)
               &&
               MatchesCachedRange(ranges[CachedPipelineDescriptorReader.ShaderRangeStart + 1], recipe.BindingHash,
                   snapshot);
    }

    private static bool MatchesCachedRange(CachedPipelineRange range, string hash, Span<byte> storage)
    {
        var payload = storage[..range.ByteCount];

        return TryReadGuestMemory(range.Address, payload) && HasCachedPayloadHash(payload, hash);
    }

    private static bool HasCachedPayloadHash(ReadOnlySpan<byte> bytes, string hash)
    {
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        _ = SHA256.HashData(bytes, digest);

        return Convert.ToHexString(digest) == hash;
    }
}
