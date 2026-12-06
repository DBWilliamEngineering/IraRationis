// /*
//  * @file RuntimeServiceTrace.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Services\RuntimeServiceTrace.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Diagnostics;
using IraRationis.HLE.Interop;

namespace IraRationis.HLE.Runtime.Services;

internal sealed class RuntimeServiceTrace(
    TextWriter writer)
{
    private const int MaximumOperations = 64;

    private readonly Dictionary<string, long> _counts = new(comparer: StringComparer.Ordinal);

    private readonly Lock _gate = new();

    private int _writerFailures;

    internal void Write(
        string operation,
        string details)
    {
        var errorState = NativeErrorState.Capture();

        try
        {
            lock (_gate)
            {
                if (_writerFailures >= 3
                    || (!_counts.ContainsKey(key: operation) && _counts.Count >= MaximumOperations))
                {
                    return;
                }

                var count = _counts.GetValueOrDefault(key: operation) + 1;

                _counts[key: operation] = count;

                if (count > 8 && (count & (count - 1)) != 0)
                {
                    return;
                }

                try
                {
                    writer.WriteLine(
                        value: $"[runtime-services] utc={DateTime.UtcNow:O}; ticks={Stopwatch.GetTimestamp()}; "
                        + $"operation={operation}; count={count}; {details}");
                }
                catch
                {
                    _writerFailures++;
                }
            }
        }
        catch
        {
            Interlocked.Increment(location: ref _writerFailures);
        }
        finally
        {
            errorState.Restore();
        }
    }
}
