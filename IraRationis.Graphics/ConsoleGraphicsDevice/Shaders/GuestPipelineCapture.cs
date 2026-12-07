using System.Collections.Concurrent;
using System.Diagnostics;
using IraRationis.Graphics.Drawing.Models;
using IraRationis.Graphics.Shaders.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static readonly HashSet<string> ObservedGuestPipelines = new(StringComparer.Ordinal);
    private const int MaximumPendingGuestDefinitions = 2048;
    private const long MaximumPendingGuestBytes = 8L * 1024 * 1024;
    // An explicit discovery operation may wait briefly, never indefinitely.
    private static readonly TimeSpan GuestCaptureWaitBudget = TimeSpan.FromMilliseconds(100);
    // Monitor.Wait releases this monitor while the independent writer drains.
    private static readonly object GuestDefinitionGate = new();
    private static readonly BlockingCollection<(string Identity, byte[] Bytes)> GuestDefinitions = new(MaximumPendingGuestDefinitions);
    private static long _guestPipelineBytes;
    private static long _guestPendingBytes;
    private static long _guestPersisted;
    private static long _guestFailed;
    private static long _guestPressureRefusals;
    private static long _guestPressureWaits;
    private static bool _guestPipelineCaptureStopped;
    private static bool _guestWriterFailed;
    private static Thread? _guestDefinitionWriter;
    private static readonly string MissingGuestRoot = new('0', 64);

    private static string GuestRootIdentity(nint root)
    {
        return IsRootSignature(value: root) ? GuestPipelineDefinition.Identity(RootSignatureBlob(value: root)) : MissingGuestRoot;
    }

    private static void CaptureGuestGraphicsDefinition(nint root, List<PipelineShader> shaders,
        List<PipelineStateRecord> records, bool stream, bool complete, VertexInputElement[]? input)
    {
        if (PipelineInventoryDirectory is null || Volatile.Read(ref _guestPipelineCaptureStopped) || shaders.Count == 0)
        {
            return;
        }
        try
        {
            var rootIdentity = GuestRootIdentity(root);
            var stages = new GuestStageReference[shaders.Count];
            for (var i = 0; i < stages.Length; i++)
            {
                stages[i] = new(shaders[i].Stage, shaders[i].Hash);
            }
            var state = new GuestFixedState[records.Count];
            for (var i = 0; i < state.Length; i++)
            {
                state[i] = new(records[i].Kind, records[i].Bytes);
            }
            var elements = new GuestVertexElement[input?.Length ?? 0];
            for (var i = 0; i < elements.Length; i++)
            {
                var element = input![i];
                elements[i] = new(element.Name, element.Index, element.Format, element.Slot,
                    element.Offset, element.Class, element.Step);
            }
            PersistGuestDefinition(new(false, stream, stream && complete && rootIdentity != MissingGuestRoot,
                0, rootIdentity, stages, state, elements));
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException)
        {
            StopGuestDefinitionCapture(exception.Message);
        }
    }

    private static void CaptureGuestComputeDefinition(nint root, string shader, uint extensions)
    {
        if (PipelineInventoryDirectory is null || Volatile.Read(ref _guestPipelineCaptureStopped))
        {
            return;
        }
        try
        {
            var rootIdentity = GuestRootIdentity(root);
            PersistGuestDefinition(new(true, false, extensions == 0 && rootIdentity != MissingGuestRoot,
                extensions, rootIdentity, [new(0, shader)], [], []));
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException)
        {
            StopGuestDefinitionCapture(exception.Message);
        }
    }

    private static void PersistGuestDefinition(GuestPipelineDefinition definition)
    {
        // Serialize before enqueueing: worker receives only owned, pointer-free bytes.
        var bytes = definition.Encode();
        var identity = GuestPipelineDefinition.Identity(bytes);
        lock (GuestDefinitionGate)
        {
            var waitStarted = Stopwatch.GetTimestamp();
            var waited = false;
            while (true)
            {
                if (_guestPipelineCaptureStopped || ObservedGuestPipelines.Contains(identity))
                {
                    return;
                }
                if (ObservedGuestPipelines.Count >= GuestPipelineDefinition.MaximumDefinitions
                    || bytes.LongLength > MaximumInventoryBytes - _guestPipelineBytes)
                {
                    StopGuestDefinitionCapture("observed PSO capture budget exhausted; inventory incomplete");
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
                Monitor.Wait(obj: GuestDefinitionGate, timeout: remaining);
            }
            if (_guestDefinitionWriter is null)
            {
                var writer = new Thread(DrainGuestDefinitions)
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
            ObservedGuestPipelines.Add(identity);
            _guestPipelineBytes += bytes.Length;
            _guestPendingBytes += bytes.Length;
            if (!GuestDefinitions.TryAdd((identity, bytes)))
            {
                ObservedGuestPipelines.Remove(identity);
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
                if (Volatile.Read(ref _guestWriterFailed))
                {
                    Interlocked.Increment(ref _guestFailed);
                    continue;
                }
                WriteGuestDefinition(item.Identity, item.Bytes);
                Interlocked.Increment(ref _guestPersisted);
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException
                or UnauthorizedAccessException or ArgumentException or OutOfMemoryException
                or System.Security.SecurityException)
            {
                Interlocked.Increment(ref _guestFailed);
                Volatile.Write(ref _guestWriterFailed, true);
                StopGuestDefinitionCapture(exception.Message);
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

    private static void WriteGuestDefinition(string identity, byte[] bytes)
    {
        var directory = Path.Combine(PipelineInventoryDirectory!, "guest-pipelines", identity[..2]);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, identity + ".irxguestpso");
        if (!File.Exists(path))
        {
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, bytes);
                File.Move(temporary, path, overwrite: false);
            }
            finally
            {
                File.Delete(temporary);
            }
        }
        else if (!GuestPipelineDefinition.ReadVerified(path).AsSpan().SequenceEqual(bytes))
        {
            throw new InvalidDataException("Existing guest pipeline definition differs.");
        }
    }

    private static void StopGuestDefinitionCapture(string reason)
    {
        lock (GuestDefinitionGate)
        {
            if (_guestPipelineCaptureStopped)
            {
                return;
            }
            Volatile.Write(ref _guestPipelineCaptureStopped, true);
            GuestDefinitions.CompleteAdding();
            Monitor.PulseAll(obj: GuestDefinitionGate);
        }
        Console.Error.WriteLine($"[graphics] IRX-GUEST-PSO capture stopped: {reason}");
    }

    private static void FinishGuestDefinitions(object? sender, EventArgs args)
    {
        Thread? writer;
        bool previouslyStopped;
        long accepted;
        long pressureRefusals;
        long pressureWaits;
        lock (GuestDefinitionGate)
        {
            previouslyStopped = _guestPipelineCaptureStopped;
            Volatile.Write(ref _guestPipelineCaptureStopped, true);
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
        var drained = writer is null || writer.Join(3000);
        var persisted = Interlocked.Read(ref _guestPersisted);
        var failed = Interlocked.Read(ref _guestFailed);
        var acceptedComplete = drained && !previouslyStopped && failed == 0 && persisted == accepted;
        Console.Error.WriteLine($"[graphics] IRX-GUEST-PSO capture summary: accepted={accepted}; persisted={persisted}; failed={failed}; drained={drained}; pressureWaits={pressureWaits}; pressureRefusals={pressureRefusals}; captureCompleteForAcceptedObservations={acceptedComplete}; observationLossPossible={pressureRefusals != 0 || !acceptedComplete}; titleCoverage=unknown.");
    }
}
