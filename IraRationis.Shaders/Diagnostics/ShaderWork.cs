// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace IraRationis.Shaders.Diagnostics;

/// <summary>Bounded operation-level instrumentation. Not an instruction or draw event stream.</summary>
public static partial class ShaderWork
{
    private const int Capacity = 64;
    private static readonly Lock Gate = new();
    private static readonly Dictionary<long, Scope> Active = new(Capacity);
    private static readonly Completion[] Recent = new Completion[Capacity];
    private static readonly string? TraceMode = Environment.GetEnvironmentVariable("IRX_SHADER_WORK_TRACE");
    private static readonly bool Trace = TraceMode is "1" or "full";
    private static readonly bool TraceEveryScope = TraceMode == "full";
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
    } = Trace || Environment.GetEnvironmentVariable("IRX_STARTUP_STATUS_WINDOW") == "1" ||
        Environment.GetEnvironmentVariable("IRX_PREVIEW_WINDOW") == "1";

    public static void NoteMemoryHit()
    {
        if (IsEnabled)
        {
            Interlocked.Increment(ref _memoryHits);
        }
    }

    public static void BatchProgress(string batch, int done, int total, int ready)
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
                _batchDone = Math.Max(_batchDone, done);
                _batchTotal = Math.Max(_batchTotal, total);
                _batchReady = Math.Max(_batchReady, ready);
            }
        }
    }

    public static Scope? Begin(string operation, string identity = "", string profile = "", long workload = 0)
    {
        if (!IsEnabled)
        {
            return null;
        }

        Scope scope;

        lock (Gate)
        {
            if (Active.Count == Capacity)
            {
                _dropped++;

                return null;
            }

            scope = new Scope(++_next, operation, identity, profile, workload);
            Active.Add(scope.Id, scope);
        }

        if (ShouldTrace(scope.Id))
        {
            scope.Write("begin", 0, 0);
        }

        return scope;
    }

    // Called on the UI thread only. Allocations are bounded by the snapshot size.
    public static string[] SnapshotLines(int maximum = 8)
    {
        maximum = Math.Clamp(maximum, 2, 16);
        var lines = new List<string>(maximum);

        lock (Gate)
        {
            lines.Add(
                $"Active {Active.Count} | Completed {_completed} | Failed {_failed} | Memory hits {Volatile.Read(ref _memoryHits)} | Dropped {_dropped}");

            if (_batch.Length != 0)
            {
                var total = _batchTotal == 0 ? "unknown total" : $"of {_batchTotal}";
                lines.Add($"{_batch}: {_batchDone} processed {total} | {_batchReady} bytecode ready");
            }

            var now = Stopwatch.GetTimestamp();

            foreach (var scope in Active.Values)
            {
                if (lines.Count == maximum)
                {
                    break;
                }

                lines.Add(
                    $"Working: {scope.Operation} {scope.Profile} {Short(scope.Identity)} | {Stopwatch.GetElapsedTime(scope.Start, now).TotalSeconds:F1}s");
            }

            for (var i = 0; i < _recentCount && lines.Count < maximum; i++)
            {
                var item = Recent[(_recentNext + Capacity - 1 - i) % Capacity];
                lines.Add(
                    $"{(item.Success ? "Done" : "Failed")}: {item.Operation} {item.Profile} {Short(item.Identity)} | {item.Milliseconds:F1} ms");
            }
        }

        return lines.ToArray();
    }

    private static string Short(string identity)
    {
        return identity.Length > 16 ? identity[..16] : identity;
    }

    private static void Finish(Scope scope)
    {
        var elapsed = Stopwatch.GetElapsedTime(scope.Start).TotalMilliseconds;
        var allocated = Environment.CurrentManagedThreadId == scope.ManagedThread
            ? GC.GetAllocatedBytesForCurrentThread() - scope.Allocated
            : -1;

        lock (Gate)
        {
            if (!Active.Remove(scope.Id))
            {
                return;
            }

            _completed++;

            if (!scope.Success)
            {
                _failed++;
            }

            Recent[_recentNext] =
                new Completion(scope.Operation, scope.Identity, scope.Profile, elapsed, scope.Success);
            _recentNext = (_recentNext + 1) % Capacity;
            _recentCount = Math.Min(_recentCount + 1, Capacity);
        }

        if (ShouldTrace(scope.Id))
        {
            scope.Write(scope.Success ? "complete" : "failed", elapsed, allocated);
        }
    }

    private static bool ShouldTrace(long id)
    {
        // The UI still receives every operation's aggregate and recent status.
        // Both begin and finish use the same sample to preserve paired records.
        return Trace && (TraceEveryScope || id <= Capacity || (id & 127) == 0);
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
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

        internal Scope(long id, string operation, string identity, string profile, long workload)
        {
            Id = id;
            Operation = operation;
            Identity = identity;
            Profile = profile;
            Workload = workload;
            Start = Stopwatch.GetTimestamp();
            ManagedThread = Environment.CurrentManagedThreadId;
            OsThread = OperatingSystem.IsWindows() ? GetCurrentThreadId() : 0;
            Allocated = GC.GetAllocatedBytesForCurrentThread();
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Finish(this);
            }
        }

        public void Complete()
        {
            Success = true;
        }

        internal void Write(string state, double elapsed, long allocated)
        {
            // Explicit opt-in diagnostic mode. Never invoked per instruction or per draw.
            try
            {
                Console.Error.WriteLine(FormattableString.Invariant(
                    $"[shader-work] id={Id}; state={state}; operation={Operation}; identity={Identity}; profile={Profile}; osThread={OsThread}; qpc={Stopwatch.GetTimestamp()}; workload={Workload}; ms={elapsed:F3}; managedThreadAllocated={allocated}"));
            }
            catch (IOException)
            {
                // An unavailable diagnostic sink must not change compilation behavior.
            }
        }
    }
}
