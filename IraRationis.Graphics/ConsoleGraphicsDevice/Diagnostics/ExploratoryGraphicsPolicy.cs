// SPDX-License-Identifier: GPL-3.0-or-later
// Bounded diagnostic capture and explicit pre-publication refusal policy.

using System.Runtime.CompilerServices;
using IraRationis.Graphics.Commands;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int MaximumExploratoryCapturesPerFamily = 32;
    private static readonly Lock ExploratoryCaptureGate = new();
    private static readonly ConditionalWeakTable<object, ExploratoryPipelineIdentity> ExploratoryIdentities = new();
    private static readonly HashSet<(string Family, long Identity, nint UnknownPipeline, nint Root,
        nint AlternateRoot, nint Signature)> ExploratoryCaptures = new();
    private static readonly Dictionary<string, int> ExploratoryFamilyCounts = new(StringComparer.Ordinal);
    private static long _nextExploratoryIdentity;

    private sealed class ExploratoryPipelineIdentity(long value)
    {
        internal readonly long Value = value;
    }

    private static bool TryClaimGraphicsEvidence(RecordedCommandState state, string family, nint root,
        nint alternateRoot = 0, nint signature = 0)
    {
        // No capture identity work on successful draws/dispatches. Metadata identity
        // distinguishes recycled guest pipeline handles without retaining shader blobs.
        object? metadata;

        lock (PipelineGate)
        {
            metadata = ComputePipelines.TryGetValue(state.Pipeline, out var compute) ? compute :
                GraphicsPipelines.TryGetValue(state.Pipeline, out var graphics) ? graphics : null;
        }

        var identity = metadata is null ? 0L : ExploratoryIdentities.GetValue(metadata,
            static _ => new ExploratoryPipelineIdentity(Interlocked.Increment(ref _nextExploratoryIdentity))).Value;
        var unknownPipeline = metadata is null ? state.Pipeline : 0;
        var maximum = AllowIncompleteOperations ? MaximumExploratoryCapturesPerFamily : 1;

        lock (ExploratoryCaptureGate)
        {
            var count = ExploratoryFamilyCounts.GetValueOrDefault(family);

            if (count >= maximum || !ExploratoryCaptures.Add((family, identity, unknownPipeline, root,
                    alternateRoot, signature)))
            {
                return false;
            }

            ExploratoryFamilyCounts[family] = count + 1;

            return true;
        }
    }

    // Call only at reviewed pre-publication rejection points. This is deliberately
    // not an exception filter: driver failures, stale ownership, invalid list state
    // and failures after guest writes or host submission retain their fatal behavior.
    private static bool TrySkipUnsubmittedGraphicsWork(string operation, string reason)
    {
        if (!AllowIncompleteOperations)
        {
            return false;
        }

        var count = IncompleteOperations.AddOrUpdate(operation, 1, static (_, previous) => previous + 1);

        if (count <= 4 || (count & (count - 1)) == 0)
        {
            Console.Error.WriteLine($"[graphics] IRX-EXPLORATION {operation} #{count} skipped before publication: {reason} Incorrect output possible.");
        }

        return true;
    }
}
