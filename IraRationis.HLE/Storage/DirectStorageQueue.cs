// /*
//  * @file DirectStorageQueue.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Storage\DirectStorageQueue.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Diagnostics;
using IraRationis.HLE.Storage.Models;

namespace IraRationis.HLE.Storage;

internal sealed class DirectStorageQueue : IDisposable
{
    private readonly bool _autoSubmit;

    private readonly int _capacity;

    private readonly object _gate = new();

    private readonly List<StorageCommand> _pending = [];

    private readonly long _storageQueueId = Interlocked.Increment(location: ref DirectStorageModule.NextStorageQueueId);

    private readonly Queue<StorageCommand> _submitted = new();

    private readonly Thread _worker;

    private bool _closed;

    private long _completedStorageRequests;

    private long _failedStorageRequests;

    private int _firstFailure;

    private bool _running;

    private long _storageOutputBytes;

    private long _storageStatusCount;

    public DirectStorageQueue(
        int capacity,
        bool autoSubmit)
    {
        _capacity = Math.Max(
            val1: 2,
            val2: capacity);

        _autoSubmit = autoSubmit;

        _worker = new Thread(start: Work) { IsBackground = true, Name = "irx-storage" };

        _worker.Start();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (!_closed)
            {
                _closed = true;

                foreach (var command in _pending)
                {
                    DirectStorageModule.Discard(command: command);
                }

                _pending.Clear();

                while (_submitted.TryDequeue(result: out var command))
                {
                    DirectStorageModule.Discard(command: command);
                }

                Monitor.PulseAll(obj: _gate);
            }
        }

        _worker.Join();
    }

    private static bool Sample(
        long count)
    {
        return count <= 4 || (count & (count - 1)) == 0;
    }

    private void TraceCompletion(
        StorageRequest request,
        int result,
        int bytesWritten,
        long started)
    {
        _completedStorageRequests++;

        if (result < 0)
        {
            _failedStorageRequests++;
        }
        else
        {
            _storageOutputBytes += bytesWritten;
        }

        if (Sample(count: _completedStorageRequests) || (result < 0 && Sample(count: _failedStorageRequests)))
        {
            Console.Error.WriteLine(
                value:
                $"[dstorage] IRX-R32-REQUEST: queue={_storageQueueId}; completed={_completedStorageRequests}; failed={_failedStorageRequests}; options=0x{request.Options:X}; sourceBytes={request.SourceSize}; expectedBytes={request.DestinationSize}; successfulBytes={(result >= 0 ? bytesWritten : 0)}; cumulativeOutputBytes={_storageOutputBytes}; hr=0x{result:X8}; ms={Stopwatch.GetElapsedTime(startingTimestamp: started).TotalMilliseconds:F3}; strictLengths={DirectStorageModule.StrictStorageLengths}.");
        }
    }

    public void Enqueue(
        StorageCommand command)
    {
        lock (_gate)
        {
            while (!_closed
                   && _pending.Count
                   + _submitted.Count
                   + (_running
                       ? 1
                       : 0)
                   >= _capacity - 1)
            {
                if (_autoSubmit)
                {
                    SubmitCore();
                }

                Monitor.Wait(obj: _gate);
            }

            if (_closed)
            {
                DirectStorageModule.Discard(command: command);

                return;
            }

            _pending.Add(item: command);

            if (_autoSubmit
                && _pending.Count
                >= Math.Max(
                    val1: 1,
                    val2: _capacity / 2))
            {
                SubmitCore();
            }
        }
    }

    private void SubmitCore()
    {
        foreach (var command in _pending)
        {
            _submitted.Enqueue(item: command);
        }

        _pending.Clear();

        Monitor.PulseAll(obj: _gate);
    }

    public void Submit()
    {
        lock (_gate)
        {
            if (!_closed)
            {
                SubmitCore();
            }
        }
    }

    private void Work()
    {
        for (;;)
        {
            StorageCommand command;

            lock (_gate)
            {
                while (!_closed && _submitted.Count == 0)
                {
                    Monitor.Wait(obj: _gate);
                }

                if (_closed)
                {
                    return;
                }

                command = _submitted.Dequeue();

                _running = true;
            }

            try
            {
                if (command.Status != 0)
                {
                    var array = DirectStorageModule.State<StorageStatusArray>(self: command.Status);
                    var status = _firstFailure;

                    Volatile.Write(
                        location: ref array.Entries[command.Index],
                        value: status);

                    _firstFailure = 0;

                    if (DirectStorageModule.EnableStorageTrace && (Sample(count: ++_storageStatusCount) || status < 0))
                    {
                        Console.Error.WriteLine(
                            value:
                            $"[dstorage] IRX-R32-STATUS: queue={_storageQueueId}; markers={_storageStatusCount}; index={command.Index}; hr=0x{status:X8}; completed={_completedStorageRequests}; failed={_failedStorageRequests}.");
                    }
                }
                else
                {
                    var started = DirectStorageModule.EnableStorageTrace
                        ? Stopwatch.GetTimestamp()
                        : 0;

                    var result = DirectStorageModule.Execute(
                        request: command.Request,
                        file: command.File,
                        bytesWritten: out var bytesWritten);

                    if (result < 0 && _firstFailure == 0)
                    {
                        _firstFailure = result;
                    }

                    if (DirectStorageModule.EnableStorageTrace)
                    {
                        TraceCompletion(
                            request: command.Request,
                            result: result,
                            bytesWritten: bytesWritten,
                            started: started);
                    }
                }
            }
            finally
            {
                DirectStorageModule.Drop(command: command);

                lock (_gate)
                {
                    _running = false;

                    Monitor.PulseAll(obj: _gate);
                }
            }
        }
    }
}
