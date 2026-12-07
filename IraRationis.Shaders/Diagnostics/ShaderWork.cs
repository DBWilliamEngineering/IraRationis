// /*
//  * @file ShaderWork.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Shaders\Diagnostics\ShaderWork.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace IraRationis.Shaders.Diagnostics;

/// <summary>Bounded operation-level instrumentation. Not an instruction or draw event stream.</summary>
public static partial class ShaderWork
{
    private const int Capacity = 64;

    private static readonly Lock Gate = new();

    private static readonly Dictionary<long, Scope> Active = new(capacity: Capacity);

    private static readonly Completion[] Recent = new Completion[Capacity];

    private static readonly string? TraceMode = Environment.GetEnvironmentVariable(variable: "IRX_SHADER_WORK_TRACE");

    private static readonly bool Trace = TraceMode is "1" or "full";

    private static readonly bool TraceEveryScope = TraceMode == "full";

    private static readonly bool AggregateOnly = TraceMode == "aggregate";

    private static long _next;

    private static long _completed;

    private static long _failed;

    private static long _dropped;

    private static long _memoryHits;

    private static int _recentCount;

    private static int _recentNext;

    private static string _batch = string.Empty;

    private static int _batchDone;

    private static int _batchTotal;

    private static int _batchReady;

    public static bool IsEnabled
    {
        get;
    } = Trace
        || AggregateOnly
        || Environment.GetEnvironmentVariable(variable: "IRX_STARTUP_STATUS_WINDOW") == "1"
        || Environment.GetEnvironmentVariable(variable: "IRX_PREVIEW_WINDOW") == "1";

    public static void NoteMemoryHit()
    {
        if (IsEnabled)
        {
            Interlocked.Increment(location: ref _memoryHits);
        }
    }

    public static void BatchProgress(
        string batch,
        int done,
        int total,
        int ready)
    {
        if (!IsEnabled)
        {
            return;
        }

        lock (Gate)
        {
            if (_batch != batch || done == 0)
            {
                _batch = batch;
                _batchDone = done;
                _batchTotal = total;
                _batchReady = ready;
            }
            else
            {
                _batchDone = Math.Max(
                    val1: _batchDone,
                    val2: done);

                _batchTotal = Math.Max(
                    val1: _batchTotal,
                    val2: total);

                _batchReady = Math.Max(
                    val1: _batchReady,
                    val2: ready);
            }
        }
    }

    public static Scope? Begin(
        string operation,
        string identity = "",
        string profile = "",
        long workload = 0)
    {
        if (!IsEnabled || (AggregateOnly && !IsAggregateOperation(operation: operation)))
        {
            return null;
        }

        if (AggregateOnly)
        {
            _ = AggregateTimer.Value;
        }

        Scope scope;

        lock (Gate)
        {
            if (Active.Count == Capacity)
            {
                _dropped++;

                return null;
            }

            scope = new Scope(
                id: ++_next,
                operation: operation,
                identity: identity,
                profile: profile,
                workload: workload);

            Active.Add(
                key: scope.Id,
                value: scope);
        }

        if (ShouldTrace(id: scope.Id))
        {
            scope.Write(
                state: "begin",
                elapsed: 0,
                allocated: 0);
        }

        return scope;
    }

    // Called on the UI thread only. Allocations are bounded by the snapshot size.
    public static string[] SnapshotLines(
        int maximum = 8)
    {
        maximum = Math.Clamp(
            value: maximum,
            min: 2,
            max: 16);

        var lines = new List<string>(capacity: maximum);

        lock (Gate)
        {
            lines.Add(
                item:
                $"Active {Active.Count} | Completed {_completed} | Failed {_failed} | Memory hits {Volatile.Read(location: ref _memoryHits)} | Dropped {_dropped}");

            if (_batch.Length != 0)
            {
                var total = _batchTotal == 0
                    ? "unknown total"
                    : $"of {_batchTotal}";

                var readiness = _batch is "Native compute PSOs" or "Native pipeline PSOs"
                    ? "native PSOs ready"
                    : "bytecode ready";

                lines.Add(item: $"{_batch}: {_batchDone} processed {total} | {_batchReady} {readiness}");
            }

            var now = Stopwatch.GetTimestamp();

            foreach (var scope in Active.Values)
            {
                if (lines.Count == maximum)
                {
                    break;
                }

                lines.Add(
                    item:
                    $"Working: {scope.Operation} {scope.Profile} {Short(identity: scope.Identity)} | {Stopwatch.GetElapsedTime(startingTimestamp: scope.Start, endingTimestamp: now).TotalSeconds:F1}s");
            }

            for (var i = 0; i < _recentCount && lines.Count < maximum; i++)
            {
                var item = Recent[(_recentNext + Capacity - 1 - i) % Capacity];

                lines.Add(
                    item:
                    $"{(item.Success ? "Done" : "Failed")}: {item.Operation} {item.Profile} {Short(identity: item.Identity)} | {item.Milliseconds:F1} ms");
            }
        }

        return lines.ToArray();
    }

    private static string Short(
        string identity)
    {
        return identity.Length > 16
            ? identity[..16]
            : identity;
    }

    private static void Finish(
        Scope scope)
    {
        var elapsed = Stopwatch.GetElapsedTime(startingTimestamp: scope.Start)
            .TotalMilliseconds;

        var allocated = Environment.CurrentManagedThreadId == scope.ManagedThread
            ? GC.GetAllocatedBytesForCurrentThread() - scope.Allocated
            : -1;

        lock (Gate)
        {
            if (!Active.Remove(key: scope.Id))
            {
                return;
            }

            _completed++;

            if (!scope.Success)
            {
                _failed++;
            }

            Recent[_recentNext] =
                new Completion(
                    Operation: scope.Operation,
                    Identity: scope.Identity,
                    Profile: scope.Profile,
                    Milliseconds: elapsed,
                    Success: scope.Success);

            _recentNext = (_recentNext + 1) % Capacity;

            _recentCount = Math.Min(
                val1: _recentCount + 1,
                val2: Capacity);
        }

        if (ShouldTrace(id: scope.Id))
        {
            scope.Write(
                state: scope.Success
                    ? "complete"
                    : "failed",
                elapsed: elapsed,
                allocated: allocated);
        }
    }

    private static bool ShouldTrace(
        long id)
    {
        // The UI still receives every operation's aggregate and recent status.
        // Both begin and finish use the same sample to preserve paired records.
        return Trace && (TraceEveryScope || id <= Capacity || (id & 127) == 0);
    }

    [DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32), LibraryImport(libraryName: "kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    private readonly record struct Completion(
        string Operation,
        string Identity,
        string Profile,
        double Milliseconds,
        bool Success);

    public sealed class Scope : IDisposable
    {
        internal readonly long Allocated;

        internal readonly long Id;

        internal readonly string Identity;

        internal readonly int ManagedThread;

        internal readonly string Operation;

        internal readonly uint OsThread;

        internal readonly string Profile;

        internal readonly long Start;

        internal readonly long Workload;

        internal bool Success;

        private int _disposed;

        internal Scope(
            long id,
            string operation,
            string identity,
            string profile,
            long workload)
        {
            Id = id;
            Operation = operation;
            Identity = identity;
            Profile = profile;
            Workload = workload;
            Start = Stopwatch.GetTimestamp();
            ManagedThread = Environment.CurrentManagedThreadId;

            OsThread = OperatingSystem.IsWindows()
                ? GetCurrentThreadId()
                : 0;

            Allocated = GC.GetAllocatedBytesForCurrentThread();
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(
                    location1: ref _disposed,
                    value: 1)
                == 0)
            {
                Finish(scope: this);
            }
        }

        public void Complete()
        {
            Success = true;
        }

        internal void Write(
            string state,
            double elapsed,
            long allocated)
        {
            // Explicit opt-in diagnostic mode. Never invoked per instruction or per draw.
            try
            {
                Console.Error.WriteLine(
                    value: FormattableString.Invariant(
                        formattable:
                        $"[shader-work] id={Id}; state={state}; operation={Operation}; identity={Identity}; profile={Profile}; osThread={OsThread}; qpc={Stopwatch.GetTimestamp()}; workload={Workload}; ms={elapsed:F3}; managedThreadAllocated={allocated}"));
            }
            catch (IOException)
            {
                // An unavailable diagnostic sink must not change compilation behavior.
            }
        }
    }
}
