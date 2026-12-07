using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Shaders.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    private const int MaximumPendingGuestDefinitions = 2048;

    private const long MaximumPendingGuestBytes = 8L * 1024 * 1024;

    private static readonly HashSet<string> ObservedGuestPipelines = new(comparer: StringComparer.Ordinal);

    // An explicit discovery operation may wait briefly, never indefinitely.
    private static readonly TimeSpan GuestCaptureWaitBudget = TimeSpan.FromMilliseconds(milliseconds: 100);

    // Monitor.Wait releases this monitor while the independent writer drains.
    private static readonly object GuestDefinitionGate = new();

    private static readonly BlockingCollection<(string Identity, byte[] Bytes)> GuestDefinitions
        = new(boundedCapacity: MaximumPendingGuestDefinitions);

    private static long _guestPipelineBytes;

    private static long _guestPendingBytes;

    private static long _guestPersisted;

    private static long _guestFailed;

    private static long _guestPressureRefusals;

    private static long _guestPressureWaits;

    private static bool _guestPipelineCaptureStopped;

    private static bool _guestWriterFailed;

    private static Thread? _guestDefinitionWriter;

    private static readonly string MissingGuestRoot = new(
        c: '0',
        count: 64);

    private static string GuestRootIdentity(
        nint root)
    {
        return IsRootSignature(value: root)
            ? GuestPipelineDefinition.Identity(bytes: RootSignatureBlob(value: root))
            : MissingGuestRoot;
    }

    private static void CaptureGuestGraphicsDefinition(
        nint root,
        List<PipelineShader> shaders,
        List<PipelineStateRecord> records,
        bool stream,
        bool complete,
        VertexInputElement[]? input)
    {
        if (PipelineInventoryDirectory is null
            || Volatile.Read(location: ref _guestPipelineCaptureStopped)
            || shaders.Count == 0)
        {
            return;
        }

        try
        {
            var rootIdentity = GuestRootIdentity(root: root);
            var stages = new GuestStageReference[shaders.Count];

            for (var i = 0; i < stages.Length; i++)
            {
                stages[i] = new GuestStageReference(
                    Stage: shaders[index: i].Stage,
                    Container: shaders[index: i].Hash);
            }

            var state = new GuestFixedState[records.Count];

            for (var i = 0; i < state.Length; i++)
            {
                state[i] = new GuestFixedState(
                    Kind: records[index: i].Kind,
                    Bytes: records[index: i].Bytes);
            }

            var elements = new GuestVertexElement[input?.Length ?? 0];

            for (var i = 0; i < elements.Length; i++)
            {
                var element = input![i];

                elements[i] = new GuestVertexElement(
                    Name: element.Name,
                    Index: element.Index,
                    Format: element.Format,
                    Slot: element.Slot,
                    Offset: element.Offset,
                    Class: element.Class,
                    Step: element.Step);
            }

            PersistGuestDefinition(
                definition: new GuestPipelineDefinition(
                    Compute: false,
                    Stream: stream,
                    Complete: stream && complete && rootIdentity != MissingGuestRoot,
                    Extensions: 0,
                    Root: rootIdentity,
                    Stages: stages,
                    State: state,
                    Input: elements));
        }
        catch (Exception exception) when (exception is InvalidDataException
                                              or IOException
                                              or UnauthorizedAccessException
                                              or ArgumentException
                                              or OutOfMemoryException)
        {
            StopGuestDefinitionCapture(reason: exception.Message);
        }
    }

    private static void CaptureGuestComputeDefinition(
        nint root,
        string shader,
        uint extensions)
    {
        if (PipelineInventoryDirectory is null || Volatile.Read(location: ref _guestPipelineCaptureStopped))
        {
            return;
        }

        try
        {
            var rootIdentity = GuestRootIdentity(root: root);

            PersistGuestDefinition(
                definition: new GuestPipelineDefinition(
                    Compute: true,
                    Stream: false,
                    Complete: extensions == 0 && rootIdentity != MissingGuestRoot,
                    Extensions: extensions,
                    Root: rootIdentity,
                    Stages:
                    [
                        new GuestStageReference(
                            Stage: 0,
                            Container: shader)
                    ],
                    State: [],
                    Input: []));
        }
        catch (Exception exception) when (exception is InvalidDataException
                                              or IOException
                                              or UnauthorizedAccessException
                                              or ArgumentException
                                              or OutOfMemoryException)
        {
            StopGuestDefinitionCapture(reason: exception.Message);
        }
    }

    private static void PersistGuestDefinition(
        GuestPipelineDefinition definition)
    {
        // Serialize before enqueueing: worker receives only owned, pointer-free bytes.
        var bytes = definition.Encode();
        var identity = GuestPipelineDefinition.Identity(bytes: bytes);

        lock (GuestDefinitionGate)
        {
            var waitStarted = Stopwatch.GetTimestamp();
            var waited = false;

            while (true)
            {
                if (_guestPipelineCaptureStopped || ObservedGuestPipelines.Contains(item: identity))
                {
                    return;
                }

                if (ObservedGuestPipelines.Count >= GuestPipelineDefinition.MaximumDefinitions
                    || bytes.LongLength > MaximumInventoryBytes - _guestPipelineBytes)
                {
                    StopGuestDefinitionCapture(reason: "observed PSO capture budget exhausted; inventory incomplete");

                    return;
                }

                if (GuestDefinitions.Count < MaximumPendingGuestDefinitions
                    && bytes.LongLength <= MaximumPendingGuestBytes - _guestPendingBytes)
                {
                    break;
                }

                if (!waited)
                {
                    _guestPressureWaits++;
                    waited = true;
                }

                var remaining = GuestCaptureWaitBudget - Stopwatch.GetElapsedTime(startingTimestamp: waitStarted);

                if (remaining <= TimeSpan.Zero)
                {
                    // Transient pressure is not terminal. Do not mark this identity
                    // observed: a later creation can retry. Report incomplete coverage.
                    _guestPressureRefusals++;

                    return;
                }

                Monitor.Wait(
                    obj: GuestDefinitionGate,
                    timeout: remaining);
            }

            if (_guestDefinitionWriter is null)
            {
                var writer = new Thread(start: DrainGuestDefinitions)
                {
                    IsBackground = true,
                    Name = "IRX guest PSO capture"
                };

                AppDomain.CurrentDomain.ProcessExit += FinishGuestDefinitions;
                writer.Start();
                _guestDefinitionWriter = writer;
            }

            // The gate owns admission and credit accounting. The writer performs
            // all filesystem operations without this gate or guest pointers.
            ObservedGuestPipelines.Add(item: identity);
            _guestPipelineBytes += bytes.Length;
            _guestPendingBytes += bytes.Length;

            if (!GuestDefinitions.TryAdd(item: (identity, bytes)))
            {
                ObservedGuestPipelines.Remove(item: identity);
                _guestPipelineBytes -= bytes.Length;
                _guestPendingBytes -= bytes.Length;
                _guestPressureRefusals++;
            }
        }
    }

    private static void DrainGuestDefinitions()
    {
        foreach (var item in GuestDefinitions.GetConsumingEnumerable())
        {
            try
            {
                if (Volatile.Read(location: ref _guestWriterFailed))
                {
                    Interlocked.Increment(location: ref _guestFailed);

                    continue;
                }

                WriteGuestDefinition(
                    identity: item.Identity,
                    bytes: item.Bytes);

                var persisted = Interlocked.Increment(location: ref _guestPersisted);
                const long ProgressInterval = 1024;

                if (persisted == 1 || persisted % ProgressInterval == 0)
                {
                    // Independent writer only. No fabricated total or device-ready count.
                    Console.Error.WriteLine(
                        value:
                        $"[graphics] IRX-GUEST-PSO persisted={persisted}; pending={GuestDefinitions.Count}; native-ready=unknown; title-coverage=unknown.");
                }
            }
            catch (Exception exception) when (exception is InvalidDataException
                                                  or IOException
                                                  or UnauthorizedAccessException
                                                  or ArgumentException
                                                  or OutOfMemoryException
                                                  or SecurityException)
            {
                Interlocked.Increment(location: ref _guestFailed);

                Volatile.Write(
                    location: ref _guestWriterFailed,
                    value: true);

                StopGuestDefinitionCapture(reason: exception.Message);
            }
            finally
            {
                lock (GuestDefinitionGate)
                {
                    _guestPendingBytes -= item.Bytes.Length;
                    Monitor.PulseAll(obj: GuestDefinitionGate);
                }
            }
        }
    }

    private static void WriteGuestDefinition(
        string identity,
        byte[] bytes)
    {
        var directory = Path.Combine(
            path1: PipelineInventoryDirectory!,
            path2: "guest-pipelines",
            path3: identity[..2]);

        Directory.CreateDirectory(path: directory);

        var path = Path.Combine(
            path1: directory,
            path2: identity + ".irxguestpso");

        if (!File.Exists(path: path))
        {
            var temporary = path
                + "."
                + Guid
                    .NewGuid()
                    .ToString(format: "N")
                + ".tmp";

            try
            {
                File.WriteAllBytes(
                    path: temporary,
                    bytes: bytes);

                File.Move(
                    sourceFileName: temporary,
                    destFileName: path,
                    overwrite: false);
            }
            finally
            {
                File.Delete(path: temporary);
            }
        }
        else if (!GuestPipelineDefinition
                     .ReadVerified(path: path)
                     .AsSpan()
                     .SequenceEqual(other: bytes))
        {
            throw new InvalidDataException(message: "Existing guest pipeline definition differs.");
        }
    }

    private static void StopGuestDefinitionCapture(
        string reason)
    {
        lock (GuestDefinitionGate)
        {
            if (_guestPipelineCaptureStopped)
            {
                return;
            }

            Volatile.Write(
                location: ref _guestPipelineCaptureStopped,
                value: true);

            GuestDefinitions.CompleteAdding();
            Monitor.PulseAll(obj: GuestDefinitionGate);
        }

        Console.Error.WriteLine(value: $"[graphics] IRX-GUEST-PSO capture stopped: {reason}");
    }

    private static void FinishGuestDefinitions(
        object? sender,
        EventArgs args)
    {
        Thread? writer;
        bool previouslyStopped;
        long accepted;
        long pressureRefusals;
        long pressureWaits;

        lock (GuestDefinitionGate)
        {
            previouslyStopped = _guestPipelineCaptureStopped;

            Volatile.Write(
                location: ref _guestPipelineCaptureStopped,
                value: true);

            if (!GuestDefinitions.IsAddingCompleted)
            {
                GuestDefinitions.CompleteAdding();
            }

            Monitor.PulseAll(obj: GuestDefinitionGate);
            writer = _guestDefinitionWriter;
            accepted = ObservedGuestPipelines.Count;
            pressureRefusals = _guestPressureRefusals;
            pressureWaits = _guestPressureWaits;
        }

        // Graceful shutdown only. FailFast and crashes may lose queued observations.
        var drained = writer is null || writer.Join(millisecondsTimeout: 3000);
        var persisted = Interlocked.Read(location: ref _guestPersisted);
        var failed = Interlocked.Read(location: ref _guestFailed);
        var acceptedComplete = drained && !previouslyStopped && failed == 0 && persisted == accepted;

        Console.Error.WriteLine(
            value:
            $"[graphics] IRX-GUEST-PSO capture summary: accepted={accepted}; persisted={persisted}; failed={failed}; drained={drained}; pressureWaits={pressureWaits}; pressureRefusals={pressureRefusals}; captureCompleteForAcceptedObservations={acceptedComplete}; observationLossPossible={pressureRefusals != 0 || !acceptedComplete}; titleCoverage=unknown.");
    }
}
