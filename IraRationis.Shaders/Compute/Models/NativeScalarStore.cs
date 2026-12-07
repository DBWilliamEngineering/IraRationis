namespace IraRationis.Shaders.Compute.Models;

/// <summary>An immutable, constant raw-buffer write proved at its original instruction.</summary>
public readonly record struct NativeScalarStore(
    uint Offset,
    int Width,
    uint First,
    uint Second,
    uint Third,
    uint Fourth)
{
    public const int MaximumStores = 16;

    public const uint MaximumOffset = 4092;

    public static NativeScalarStore FromWords(
        uint offset,
        ReadOnlySpan<uint> words)
    {
        if (words.Length is < 1 or > 4)
        {
            throw new ArgumentException(message: "Invalid raw-store width.", paramName: nameof(words));
        }

        return new NativeScalarStore(
            Offset: offset,
            Width: words.Length,
            First: words[0],
            Second: words.Length >= 2 ? words[1] : 0,
            Third: words.Length >= 3 ? words[2] : 0,
            Fourth: words.Length >= 4 ? words[3] : 0);
    }

    public bool TryGetEnd(out uint end)
    {
        end = 0;

        if (Width is < 1 or > 4
            || Offset > MaximumOffset
            || (Offset & 3U) != 0
            || (Width < 2 && Second != 0)
            || (Width < 3 && Third != 0)
            || (Width < 4 && Fourth != 0))
        {
            return false;
        }

        end = Offset + (uint)Width * sizeof(uint);

        return true;
    }

    public void CopyWords(Span<uint> destination)
    {
        if (!TryGetEnd(out var _) || destination.Length < Width)
        {
            throw new InvalidOperationException(message: "Invalid scalar store effect or destination extent.");
        }

        destination[0] = First;

        if (Width >= 2)
        {
            destination[1] = Second;
        }

        if (Width >= 3)
        {
            destination[2] = Third;
        }

        if (Width >= 4)
        {
            destination[3] = Fourth;
        }
    }

    // The proof retains instruction order, disallows overlap, and never writes padding.
    public static bool TryGetSequenceExtent(
        ReadOnlySpan<NativeScalarStore> stores,
        ReadOnlySpan<uint> offsets,
        out uint end)
    {
        end = 0;

        if (stores.Length is < 1 or > MaximumStores || offsets.Length != stores.Length)
        {
            return false;
        }

        var cursor = 0U;

        for (var i = 0; i < stores.Length; i++)
        {
            var store = stores[i];

            if (store.Offset != offsets[i]
                || store.Offset < cursor
                || !store.TryGetEnd(out cursor))
            {
                return false;
            }
        }

        end = cursor;

        return true;
    }
}
