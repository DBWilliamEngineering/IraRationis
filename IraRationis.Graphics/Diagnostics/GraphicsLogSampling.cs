// /*
//  * @file GraphicsLogSampling.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Diagnostics\GraphicsLogSampling.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

namespace IraRationis.Graphics.Diagnostics;

internal sealed class GraphicsLogSampling
{
    private const int TrackedCommandListKindCount = 8;

    private const int InitialUnfilteredObservations = 4;

    private readonly long[] _listKindCounts = new long[TrackedCommandListKindCount];

    private readonly bool _sampleGraphics;

    private readonly bool _sampleListKinds;

    private long _listEmitted;

    private long _listLines;

    private long _resourceEmitted;

    private long _resourceLines;

    internal GraphicsLogSampling(
        bool sampleGraphics,
        bool sampleListKinds,
        bool verbose)
    {
        _sampleGraphics = sampleGraphics;
        _sampleListKinds = sampleListKinds;
        Enabled = !verbose && (sampleGraphics || sampleListKinds);
    }

    internal bool Enabled
    {
        get;
    }

    internal bool ShouldEmitResourceView()
    {
        if (!Enabled)
        {
            return true;
        }

        var count = Interlocked.Increment(location: ref _resourceLines);

        if (_sampleGraphics && !IsSample(count: count))
        {
            return false;
        }

        Interlocked.Increment(location: ref _resourceEmitted);

        return true;
    }

    internal bool ShouldEmitCommandList(
        uint kind,
        out long sampledKindCount)
    {
        sampledKindCount = 0;

        if (!Enabled)
        {
            return true;
        }

        var count = Interlocked.Increment(location: ref _listLines);

        if (_sampleListKinds && kind < (uint)_listKindCounts.Length)
        {
            sampledKindCount = Interlocked.Increment(location: ref _listKindCounts[(int)kind]);

            if (!IsSample(count: sampledKindCount))
            {
                return false;
            }
        }
        else if (_sampleGraphics && !IsSample(count: count))
        {
            return false;
        }

        Interlocked.Increment(location: ref _listEmitted);

        return true;
    }

    internal string FormatSummary()
    {
        var resourceEmitted = Interlocked.Read(location: ref _resourceEmitted);
        var resourceLines = Interlocked.Read(location: ref _resourceLines);
        var listEmitted = Interlocked.Read(location: ref _listEmitted);
        var listLines = Interlocked.Read(location: ref _listLines);

        return FormattableString.Invariant(
            formattable:
            $"[performance] IRX-R50-LOG: resourceLines={resourceLines}; resourceEmitted={resourceEmitted}; listLines={listLines}; listEmitted={listEmitted}.");
    }

    internal static bool IsSample(
        long count)
    {
        return count <= InitialUnfilteredObservations || (count & (count - 1)) == 0;
    }
}
