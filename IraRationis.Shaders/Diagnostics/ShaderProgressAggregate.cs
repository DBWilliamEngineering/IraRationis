using System.Diagnostics;

namespace IraRationis.Shaders.Diagnostics;

public static partial class ShaderWork
{
    private static readonly Lazy<Timer> AggregateTimer = new(
        valueFactory: static () => new Timer(
            callback: static _ => PublishAggregateProgress(),
            state: null,
            dueTime: 1000,
            period: 1000));

    private static long _lastAggregateCompleted = -1;

    private static long _lastAggregateDropped = -1;

    private static int _aggregatePublishing;

    // Do not allocate a scope for the container parser, cache lookup or other
    // cheap/high-frequency work when only aggregate status was requested.
    private static bool IsAggregateOperation(
        string operation)
    {
        return operation is "FXC-O3-D3DCompile"
            or "DXC-O3"
            or "compiler-admission"
            or "RDNA2-lower/HLSL"
            or "native-pixel-lowering"
            or "D3D12-compute-PSO"
            or "D3D12-graphics-PSO"
            or "D3D12-stream-PSO"
            or "native-compute-replay"
            or "native-pipeline-replay";
    }

    private static void PublishAggregateProgress()
    {
        if (Interlocked.Exchange(
                location1: ref _aggregatePublishing,
                value: 1)
            != 0)
        {
            return;
        }

        try
        {
            int active;

            long completed;
            long failed;
            long dropped;

            var oldestStart = long.MaxValue;
            var oldest = "none";

            lock (Gate)
            {
                active = Active.Count;
                completed = _completed;
                failed = _failed;
                dropped = _dropped;

                if (active == 0
                    && completed == _lastAggregateCompleted
                    && dropped == _lastAggregateDropped)
                {
                    return;
                }

                _lastAggregateCompleted = completed;
                _lastAggregateDropped = dropped;

                foreach (var scope in
                         Active.Values
                             .Where(predicate: scope => scope.Start < oldestStart))
                {
                    oldestStart = scope.Start;
                    oldest = scope.Operation;
                }
            }

            var elapsed =
                oldestStart == long.MaxValue
                    ? 0D
                    : Stopwatch.GetElapsedTime(startingTimestamp: oldestStart)
                        .TotalMilliseconds;

            // No console or filesystem operations occur under the shader work lock.
            Console.Error.WriteLine(
                value: FormattableString.Invariant(
                    formattable:
                    $"[shader-progress] active={active}; finished-scopes={completed}; failed-scopes={failed}; dropped-scopes={dropped}; oldest={oldest}; oldestMs={elapsed:F0}; utc={DateTimeOffset.UtcNow:O}"));
        }
        catch (IOException)
        {
            // Observability cannot prevent actual compilation or submission.
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            Volatile.Write(
                location: ref _aggregatePublishing,
                value: 0);
        }
    }
}
