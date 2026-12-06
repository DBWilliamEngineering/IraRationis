// /*
//  * @file CachedComputePipelineCreation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\CachedComputePipelineCreation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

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
        new(
            Name: "two-segment curve",
            ArchiveMarkerOffset: 0xCD4F512,
            ContainerHash: CurveLutCompiler.ContainerHash,
            CodeBytes: 2304,
            CodeHash: "23F02BD6ECE98BC613ABE800150CB2B79B68B30CF35997D24C83A9ACE3D59CFA",
            StateHash: CachedCurveStateHash,
            OutputHash: "756DAA4FA7B1C5E1731C579634A18CB23F7C753DB171F4FEE56029AEAB0FBD9B",
            BindingBytes: 248,
            BindingHash: "D43905279174AF340B0FAB8453BDBC4A7B0C468D342D35069721948E8BD566FD"),
        new(
            Name: "3D color transform",
            ArchiveMarkerOffset: 0xCD4CFAB,
            ContainerHash: Rdna2ColorLutCompiler.ContainerHash,
            CodeBytes: MaximumCachedLutPayloadBytes,
            CodeHash: "EEC18453DC9823F3B806DF3B810A3DFE84B9F3E664DBF0F4FE15C30CAC2C2E64",
            StateHash: "4A6DD9CFF244816FD2B765D66677F9D1F4A41A40A6A9A52D7D0F9781D522682D",
            OutputHash: "AB0927DFF5F1509BC125C8FA3E2DACD85E996CFBBBFF70C2C1BCC29BC398219B",
            BindingBytes: 312,
            BindingHash: "9C3CBE63BFC96904D13ADC3D455E514CB4ED5E99916ECF49177B6388B5EF9848"),
        new(
            Name: "three-segment curve",
            ArchiveMarkerOffset: 0xCD5066C,
            ContainerHash: CurveLutCompiler.ThreeSegmentContainerHash,
            CodeBytes: 3264,
            CodeHash: "9E723C1D3E017DC716C0B3A035C91147BC100D63484A8A65FFD27653E74F163E",
            StateHash: CachedCurveStateHash,
            OutputHash: "FEA13C18536BA6060055090C2CB763FD0E7ECE29575DAE03AC1B863FABA702B7",
            BindingBytes: 248,
            BindingHash: "5FA9076323E04A7AE56BD7CB0923D27E6699CCB333132C31EC4CDE93ECE7870A")
    ];

    private static IReadOnlyDictionary<CachedComputeRecipe, byte[]>? _cachedComputeSources;

    public static int ConfigureCachedComputePrograms(
        Func<int, byte[]?> readArchiveContainer)
    {
        ArgumentNullException.ThrowIfNull(argument: readArchiveContainer);
        var sources = new Dictionary<CachedComputeRecipe, byte[]>();

        foreach (var recipe in CachedLutRecipes)
        {
            var candidate = readArchiveContainer(arg: recipe.ArchiveMarkerOffset);

            if (candidate is not null
                && HasCachedPayloadHash(
                    bytes: candidate,
                    hash: recipe.ContainerHash))
            {
                sources.Add(
                    key: recipe,
                    value: candidate.ToArray());
            }
        }

        Volatile.Write(
            location: ref _cachedComputeSources,
            value: sources);

        return sources.Count;
    }

    private static bool TryCreateCachedComputePipeline(
        nint address,
        Guid* iid,
        nint* output,
        out int result)
    {
        result = NotImplemented;
        var sources = Volatile.Read(location: ref _cachedComputeSources);

        if (sources is not { Count: > 0 } || address == 0)
        {
            return false;
        }

        const bool graphics = false;
        Span<byte> descriptor = stackalloc byte[CachedPipelineDescriptorReader.DescriptorBytes(graphics: graphics)];

        Span<CachedPipelineRange> ranges =
            stackalloc CachedPipelineRange[CachedPipelineDescriptorReader.RangeCount(graphics: graphics)];

        if (!TryReadGuestMemory(
                address: (ulong)address,
                destination: descriptor)
            || !CachedPipelineDescriptorReader.TryDecode(
                descriptor: descriptor,
                graphics: graphics,
                ranges: ranges,
                root: out var root)
            || ranges[index: CachedPipelineDescriptorReader.StateRangeIndex].ByteCount != CachedComputeStateBytes
            || ranges[index: CachedPipelineDescriptorReader.OutputRangeIndex].ByteCount != CachedComputeOutputBytes)
        {
            return false;
        }

        var code = ranges[index: CachedPipelineDescriptorReader.ShaderRangeStart];
        var bindings = ranges[index: CachedPipelineDescriptorReader.ShaderRangeStart + 1];
        var rootHandle = (nint)root;

        foreach ((var recipe, var container) in sources)
        {
            if (code.ByteCount != recipe.CodeBytes
                || bindings.ByteCount != recipe.BindingBytes
                || !MatchesCachedComputePayloads(
                    ranges: ranges,
                    recipe: recipe))
            {
                continue;
            }

            if (!MatchesCachedLutRoot(root: rootHandle))
            {
                TraceGraphicsSuccess(
                    message: $"[graphics] Cached compute pipeline root unverified: shader={recipe.Name}.");

                return false;
            }

            fixed (byte* shader = container)
            {
                var description = new ComputeDescription
                    { Root = rootHandle, Code = shader, Size = (nuint)container.Length };

                result = CreateComputePipelineCore(
                    description: &description,
                    extensionCount: 0,
                    iid: iid,
                    output: output);
            }

            if (result == 0)
            {
                TraceGraphicsSuccess(message: $"[graphics] Cached compute pipeline admitted: shader={recipe.Name}.");
            }

            return true;
        }

        return false;
    }

    private static bool MatchesCachedLutRoot(
        nint root)
    {
        if (!IsRootSignature(value: root))
        {
            return false;
        }

        var rootBlob = RootSignatureBlob(value: root);

        return rootBlob.Length == CachedLutRootBytes
            && CachedLutRootLayout.MatchesContainer(container: rootBlob.ToArray());
    }

    private static bool MatchesCachedComputePayloads(
        ReadOnlySpan<CachedPipelineRange> ranges,
        CachedComputeRecipe recipe)
    {
        Span<byte> snapshot = stackalloc byte[MaximumCachedLutPayloadBytes];

        return MatchesCachedRange(
                range: ranges[index: CachedPipelineDescriptorReader.ShaderRangeStart],
                hash: recipe.CodeHash,
                storage: snapshot)
            && MatchesCachedRange(
                range: ranges[index: CachedPipelineDescriptorReader.StateRangeIndex],
                hash: recipe.StateHash,
                storage: snapshot)
            && MatchesCachedRange(
                range: ranges[index: CachedPipelineDescriptorReader.OutputRangeIndex],
                hash: recipe.OutputHash,
                storage: snapshot)
            && MatchesCachedRange(
                range: ranges[index: CachedPipelineDescriptorReader.ShaderRangeStart + 1],
                hash: recipe.BindingHash,
                storage: snapshot);
    }

    private static bool MatchesCachedRange(
        CachedPipelineRange range,
        string hash,
        Span<byte> storage)
    {
        var payload = storage[..range.ByteCount];

        return TryReadGuestMemory(
                address: range.Address,
                destination: payload)
            && HasCachedPayloadHash(
                bytes: payload,
                hash: hash);
    }

    private static bool HasCachedPayloadHash(
        ReadOnlySpan<byte> bytes,
        string hash)
    {
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];

        _ = SHA256.HashData(
            source: bytes,
            destination: digest);

        return Convert.ToHexString(bytes: digest) == hash;
    }
}
