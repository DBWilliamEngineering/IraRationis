using IraRationis.Shaders.Compute;

namespace IraRationis.Shaders.Compute.Models;

/// <summary>Checked geometry for a write-only normalized store. The staging buffer is
/// independent of the guest allocation; only the proved written words may be published.</summary>
public sealed class NativeStoreDispatch
{
    public const int MaximumStagingWords = (4 * 1024 * 1024) / sizeof(uint);
    public const uint GapCanary = 0xD6C4B2A1;

    private readonly NativeBufferStorePlan _plan;

    private NativeStoreDispatch(NativeBufferStorePlan plan, NativeStoreKernel kernel, uint groups,
        uint argument, int writtenExtent, int stagingWords, int strideWords, int effects)
    {
        _plan = plan;
        Kernel = kernel;
        Groups = groups;
        Argument = argument;
        WrittenExtent = writtenExtent;
        StagingWords = stagingWords;
        StructureStride = strideWords;
        EffectCount = effects;
    }

    public NativeStoreKernel Kernel { get; }
    public uint Groups { get; }
    public uint Argument { get; }
    public int WrittenExtent { get; }
    public int StagingWords { get; }
    public int StructureStride { get; }
    public int EffectCount { get; }

    public static bool TryCreate(NativeBufferStorePlan plan, uint groups, uint argument,
        int viewWords, out NativeStoreDispatch? dispatch)
    {
        dispatch = null;
        if (!plan.TryGetWriteWords(groups, 1, 1, argument, viewWords, out var extent)
            || extent <= 0 || extent > MaximumStagingWords
            || !NativeStoreKernelCompiler.TryLower(plan, out var kernel))
        {
            return false;
        }
        var structured = kernel.Layout is NativeStoreKernelLayout.StructuredScalar or NativeStoreKernelLayout.StructuredIndexed;
        var stride = structured ? checked((int)(plan.Output.ShapeOrStride / sizeof(uint))) : 0;
        var staging = structured ? checked(((extent + stride - 1) / stride) * stride) : extent;
        if (staging > MaximumStagingWords)
        {
            return false;
        }
        var effects = !plan.RecordStores.IsDefault
            ? checked((int)((plan.Indexed ? (ulong)groups * plan.StoreGroupWidth : 1UL) * (uint)plan.RecordStores.Length))
            : plan.Strided ? checked((int)(groups * plan.StoreGroupWidth))
            : plan.Indexed ? extent
            : !plan.ScalarStores.IsDefault ? plan.ScalarStores.Length
            : plan.RelocatedScalarTable ? plan.ScalarStoreOffsets.Length : 1;
        var candidate = new NativeStoreDispatch(plan, kernel, groups, argument, extent, staging, stride, effects);
        var last = candidate.Effect(effects - 1);
        if ((ulong)last.Offset + (uint)last.Width * sizeof(uint) != (ulong)extent * sizeof(uint))
        {
            return false;
        }
        dispatch = candidate;
        return true;
    }

    // The plan already proves monotonic disjoint stores and non-wrapping geometry.
    public NativeStoreDispatchEffect Effect(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, EffectCount);
        if (!_plan.RecordStores.IsDefault)
        {
            var record = index / _plan.RecordStores.Length;
            var store = _plan.RecordStores[index % _plan.RecordStores.Length];
            var recordOffset = checked((uint)record * _plan.Output.ShapeOrStride);
            return new NativeStoreDispatchEffect(recordOffset + store.Offset, store.Width,
                store.First, store.Second, store.Third, store.Fourth);
        }
        if (!_plan.ScalarStores.IsDefault)
        {
            var store = _plan.ScalarStores[index];
            return new NativeStoreDispatchEffect(store.Offset, store.Width, store.First, store.Second, store.Third, store.Fourth);
        }
        var offset = _plan.Strided ? checked((uint)index * Argument)
            : _plan.Indexed ? checked((uint)index * sizeof(uint))
            : _plan.RelocatedScalarTable ? _plan.ScalarStoreOffsets[index] : _plan.ByteOffset;
        return new NativeStoreDispatchEffect(offset, _plan.WordsPerStore, _plan.First, _plan.Second, _plan.Third, _plan.Fourth);
    }

    private static uint Expected(NativeStoreDispatchEffect effect, int channel)
    {
        return channel switch
        {
            0 => effect.First,
            1 => effect.Second,
            2 => effect.Third,
            3 => effect.Fourth,
            _ => throw new ArgumentOutOfRangeException(nameof(channel))
        };
    }

    public void InitializePoison(Span<uint> words)
    {
        if (words.Length != StagingWords)
        {
            throw new ArgumentException("Store staging extent differs from the dispatch proof.", nameof(words));
        }
        words.Fill(GapCanary);
        for (var index = 0; index < EffectCount; index++)
        {
            var effect = Effect(index);
            var offset = checked((int)(effect.Offset / sizeof(uint)));
            for (var channel = 0; channel < effect.Width; channel++)
            {
                words[offset + channel] = ~Expected(effect, channel);
            }
        }
    }

    // Compare every written word and every untouched gap, including padded structured
    // records. This detects skipped dispatches and accidental out-of-range stores.
    public bool VerifyReadback(ReadOnlySpan<uint> words)
    {
        if (words.Length != StagingWords)
        {
            return false;
        }
        var cursor = 0;
        for (var index = 0; index < EffectCount; index++)
        {
            var effect = Effect(index);
            var offset = checked((int)(effect.Offset / sizeof(uint)));
            if (offset < cursor || offset > words.Length - effect.Width
                || !IsGap(words[cursor..offset]))
            {
                return false;
            }
            for (var channel = 0; channel < effect.Width; channel++)
            {
                if (words[offset + channel] != Expected(effect, channel))
                {
                    return false;
                }
            }
            cursor = offset + effect.Width;
        }
        return IsGap(words[cursor..]);
    }

    private static bool IsGap(ReadOnlySpan<uint> words)
    {
        foreach (var word in words)
        {
            if (word != GapCanary)
            {
                return false;
            }
        }
        return true;
    }

    public int PublicationMaskWords
    {
        get { return (WrittenExtent + 63) / 64; }
    }

    public void FillPublicationMask(Span<ulong> mask)
    {
        if (mask.Length != PublicationMaskWords)
        {
            throw new ArgumentException("Publication mask extent mismatch.", nameof(mask));
        }
        mask.Clear();
        var effect = 0;
        while (TryNextRun(ref effect, out var first, out var count))
        {
            // Mark exactly the coalesced written range, never the structured
            // padding or staging suffix. Full words avoid shifts by 64.
            var last = first + count;
            while (first < last)
            {
                var shift = first & 63;
                var width = Math.Min(64 - shift, last - first);
                var bits = width == 64 ? ulong.MaxValue : (1UL << width) - 1;
                mask[first / 64] |= bits << shift;
                first += width;
            }
        }
    }

    // Enumerate coalesced contiguous runs without allocating per-effect records.
    public bool TryNextRun(ref int effectIndex, out int firstWord, out int wordCount)
    {
        firstWord = 0;
        wordCount = 0;
        if (effectIndex < 0 || effectIndex >= EffectCount)
        {
            return false;
        }
        var effect = Effect(effectIndex++);
        firstWord = checked((int)(effect.Offset / sizeof(uint)));
        wordCount = effect.Width;
        while (effectIndex < EffectCount)
        {
            var next = Effect(effectIndex);
            if (next.Offset / sizeof(uint) != (uint)(firstWord + wordCount))
            {
                break;
            }
            wordCount += next.Width;
            effectIndex++;
        }
        return true;
    }
}
