// /*
//  * @file MovieAudioImportTrace.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Audio\Movie\MovieAudioImportTrace.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.HLE.Interop;
using IraRationis.Loader.Images;
using IraRationis.Loader.Imports;
using IraRationis.Loader.Imports.Models;
using IraRationis.PE.Models;

namespace IraRationis.HLE.Audio.Movie;

public sealed unsafe class MovieAudioImportTrace : IImportResolver, IDisposable
{
    public const string LibraryName = "Bink2Scarlett.dll";

    private const string LibraryHash = "cb71456919aada87fddafc44a27b8733aa827de4da58516e9381323ef70da331";

    private const string RegistrationName = "BinkSetSoundSystem";

    private const string BinkWaitName = "BinkWait";

    private const string BinkAsyncWaitName = "BinkDoFrameAsyncWait";

    private const string MixerSleepLibrary = "api-ms-win-core-synch-l1-2-0";

    private const string EndpointWaitLibrary = "api-ms-win-core-synch-l1-1-0";

    private const uint RegistrationRva = 0x4DC0;

    private const uint BinkWaitRva = 0x56F0;

    private const uint BinkAsyncWaitRva = 0xA890;

    private const uint FactoryRva = 0x5F172C0;

    private const uint OpenTrackRva = 0x1A9B300;

    private const uint ReadyRva = 0x20EEB40;

    private const uint LockRva = 0x442E820;

    private const uint UnlockRva = 0xB98F70;

    private const int ReadyOffset = 0x170;

    private const int LockOffset = 0x178;

    private const int UnlockOffset = 0x180;

    private const int MaximumTracks = 32;

    private const int MaximumReports = 128;

    private static readonly long ActiveMovieWindowTicks = Stopwatch.Frequency / 2;

    private static MovieAudioImportTrace? _binding;

    private readonly nint _binkAsyncWaitAddress;

    private readonly nint _binkWaitAddress;

    private readonly MovieAudioEndpointTrace? _endpointTrace;

    private readonly nint _factoryAddress;

    private readonly MovieAudioFrameTrace? _frameTrace;

    private readonly nint _lockAddress;

    private readonly MovieMixerWaitAudit _mixerWaitAudit = new();

    private readonly bool _mixerWaitAuditEnabled = MixerWaitAuditEnabled;

    private readonly nint _openTrackAddress;

    private readonly bool _preciseMixerWaitEnabled;

    private readonly nint _readyAddress;

    private readonly nint _registerAddress;

    private readonly Lock _registrationLock = new();

    private readonly Timer _reporter;

    private readonly IImportResolver _resolver;

    private readonly long _started = Stopwatch.GetTimestamp();

    private readonly ConcurrentDictionary<nint, MovieAudioTrack> _tracks = new();

    private readonly nint _unlockAddress;

    private int _disposed;

    private nint _endpointWaitAddress;

    private long _lastAcceptedMovieBlock;

    private int _nextTrack;

    private int _reportedRegistration;

    private int _reporting;

    private int _reports;

    private nint _sleepAddress;

    private MovieAudioImportTrace(
        IImportResolver resolver,
        nuint title,
        nuint registration,
        LoadedImage library)
    {
        _resolver = resolver;
        _registerAddress = (nint)registration;
        _factoryAddress = (nint)(title + FactoryRva);
        _openTrackAddress = (nint)(title + OpenTrackRva);
        _readyAddress = (nint)(title + ReadyRva);
        _lockAddress = (nint)(title + LockRva);
        _unlockAddress = (nint)(title + UnlockRva);
        _preciseMixerWaitEnabled = _mixerWaitAuditEnabled && PreciseMixerWaitRequested;

        _endpointTrace = EndpointProbeRequested
            ? new MovieAudioEndpointTrace()
            : null;

        if (Environment.GetEnvironmentVariable(variable: "IRX_MOVIE_FRAME_TRACE") == "1"
            && library.Export(
                symbol: new ImportSymbol(
                    Name: BinkWaitName,
                    HintOrOrdinal: 0))
            == library.BaseAddress + BinkWaitRva
            && library.Export(
                symbol: new ImportSymbol(
                    Name: BinkAsyncWaitName,
                    HintOrOrdinal: 0))
            == library.BaseAddress + BinkAsyncWaitRva)
        {
            _binkWaitAddress = (nint)(library.BaseAddress + BinkWaitRva);
            _binkAsyncWaitAddress = (nint)(library.BaseAddress + BinkAsyncWaitRva);
            _frameTrace = new MovieAudioFrameTrace();
        }

        _reporter = new Timer(
            callback: static state => ((MovieAudioImportTrace)state!).Report(),
            state: this,
            dueTime: Timeout.Infinite,
            period: Timeout.Infinite);
    }

    public static bool Requested
    {
        get
        {
            return Environment.GetEnvironmentVariable(variable: "IRX_MOVIE_AUDIO_TRACE") == "1";
        }
    }

    internal static bool MixerWaitAuditRequested
    {
        get
        {
            return Requested && MixerWaitAuditEnabled;
        }
    }

    internal static bool EndpointProbeRequested
    {
        get
        {
            return Requested && Environment.GetEnvironmentVariable(variable: "IRX_MOVIE_ENDPOINT_TRACE") == "1";
        }
    }

    internal static bool IsEndpointProbeBound
    {
        get
        {
            return Volatile.Read(location: ref _binding) is { } trace
                && Volatile.Read(location: ref trace._disposed) == 0
                && Volatile.Read(location: ref trace._endpointWaitAddress) != 0;
        }
    }

    private static bool MixerWaitAuditEnabled
    {
        get
        {
            var audit = Environment.GetEnvironmentVariable(variable: "IRX_MOVIE_MIXER_WAIT_AUDIT");

            return audit == "1" || (audit != "0" && PreciseMixerWaitRequested);
        }
    }

    private static bool PreciseMixerWaitRequested
    {
        get
        {
            return Environment.GetEnvironmentVariable(variable: "IRX_PRECISE_MOVIE_MIXER_WAIT") == "1";
        }
    }

    internal static bool IsMixerWaitAuditBound
    {
        get
        {
            return Volatile.Read(location: ref _binding) is { } trace
                && Volatile.Read(location: ref trace._disposed) == 0
                && Volatile.Read(location: ref trace._sleepAddress) != 0;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(
                location1: ref _disposed,
                value: 1)
            == 0)
        {
            _reporter.Dispose();
        }
    }

    public ImportResolution? Resolve(
        string dll,
        ImportSymbol symbol)
    {
        var resolution = _resolver.Resolve(
            dll: dll,
            symbol: symbol);

        if (resolution is { Provenance: ImportProvenance.Title } binding
            && binding.Address == (nuint)_registerAddress
            && string.Equals(
                a: dll,
                b: LibraryName,
                comparisonType: StringComparison.OrdinalIgnoreCase)
            && string.Equals(
                a: symbol.Name,
                b: RegistrationName,
                comparisonType: StringComparison.Ordinal))
        {
            return binding with { Address = (nuint)(delegate* unmanaged<nint, nuint, int>)&RegisterSoundSystem };
        }

        if (_frameTrace != null
            && resolution is { Provenance: ImportProvenance.Title } movie
            && string.Equals(
                a: dll,
                b: LibraryName,
                comparisonType: StringComparison.OrdinalIgnoreCase))
        {
            if (movie.Address == (nuint)_binkWaitAddress && symbol.Name == BinkWaitName)
            {
                return movie with { Address = (nuint)(delegate* unmanaged<nint, int>)&BinkPacingPoll };
            }

            if (movie.Address == (nuint)_binkAsyncWaitAddress && symbol.Name == BinkAsyncWaitName)
            {
                return movie with { Address = (nuint)(delegate* unmanaged<nint, int, int>)&BinkDecodeWait };
            }
        }

        if (_mixerWaitAuditEnabled
            && resolution is { Provenance: ImportProvenance.Host, Address: not 0 } host
            && string.Equals(
                a: symbol.Name,
                b: "Sleep",
                comparisonType: StringComparison.Ordinal)
            && (string.Equals(
                    a: dll,
                    b: MixerSleepLibrary,
                    comparisonType: StringComparison.OrdinalIgnoreCase)
                || string.Equals(
                    a: dll,
                    b: MixerSleepLibrary + ".dll",
                    comparisonType: StringComparison.OrdinalIgnoreCase)))
        {
            var address = (nint)host.Address;

            var previous = Interlocked.CompareExchange(
                location1: ref _sleepAddress,
                value: address,
                comparand: 0);

            if (previous == 0 || previous == address)
            {
                if (previous == 0)
                {
                    Note(message: "mixerSleepAuditBound=True");
                }

                return host with { Address = (nuint)(delegate* unmanaged[Stdcall]<uint, void>)&Sleep };
            }
        }

        if (_endpointTrace == null
            || resolution is not (not 0, ImportProvenance.Host) endpoint
            || !string.Equals(
                a: symbol.Name,
                b: "WaitForSingleObject",
                comparisonType: StringComparison.Ordinal)
            || (!string.Equals(
                    a: dll,
                    b: EndpointWaitLibrary,
                    comparisonType: StringComparison.OrdinalIgnoreCase)
                && !string.Equals(
                    a: dll,
                    b: EndpointWaitLibrary + ".dll",
                    comparisonType: StringComparison.OrdinalIgnoreCase)))
        {
            return resolution;
        }

        {
            var address = (nint)endpoint.Address;

            var previous = Interlocked.CompareExchange(
                location1: ref _endpointWaitAddress,
                value: address,
                comparand: 0);

            if (previous == 0 || previous == address)
            {
                if (previous == 0)
                {
                    Note(message: "endpointWaitAuditBound=True");
                }

                return endpoint with
                {
                    Address = (nuint)(delegate* unmanaged[Stdcall]<nint, uint, uint>)&WaitForEndpointEvent
                };
            }
        }

        return resolution;
    }

    internal static bool TryAttachEndpointMixer(
        nint state)
    {
        return Volatile
                .Read(location: ref _binding)
                ?._endpointTrace?.TryAttach(mixerState: state)
            == true;
    }

    internal static void DetachEndpointMixer(
        nint state)
    {
        Volatile
            .Read(location: ref _binding)
            ?._endpointTrace?.Detach(mixerState: state);
    }

    public static MovieAudioImportTrace? Begin(
        IImportResolver resolver,
        LoadedImage title,
        LoadedImage? library)
    {
        if (!Requested)
        {
            return null;
        }

        if (library is null
            || !MatchesProfile(
                titleHash: title.OriginalHash,
                libraryHash: library.OriginalHash)
            || title.Info.SizeOfImage <= FactoryRva
            || library.Info.SizeOfImage <= RegistrationRva
            || library.Export(
                symbol: new ImportSymbol(
                    Name: RegistrationName,
                    HintOrOrdinal: 0)) is not { } address
            || address != library.BaseAddress + RegistrationRva)
        {
            Note(message: "enabled=False; reason=unverified-title-or-library");

            return null;
        }

        var trace = new MovieAudioImportTrace(
            resolver: resolver,
            title: title.BaseAddress,
            registration: address,
            library: library);

        // Bound callbacks may outlive this trace's reporting scope. Keep their forwards valid.
        if (Interlocked.CompareExchange(
                location1: ref _binding,
                value: trace,
                comparand: null) is not null)
        {
            trace.Dispose();

            return null;
        }

        trace._reporter.Change(
            dueTime: 2_000,
            period: 2_000);

        Note(
            message: $"enabled=True; scope=Bink-to-guest-voice; units=PCM-bytes; periodMs=2000; "
            + $"mixerWaitAudit={trace._mixerWaitAuditEnabled}; mixerPreciseWaitRequested={trace._preciseMixerWaitEnabled}; "
            + $"endpointProbe={trace._endpointTrace != null}; frameProbe={trace._frameTrace != null}");

        return trace;
    }

    internal static bool MatchesProfile(
        string titleHash,
        string libraryHash)
    {
        return string.Equals(
                a: titleHash,
                b: AudioMixerScheduling.ObservedBuild,
                comparisonType: StringComparison.OrdinalIgnoreCase)
            && string.Equals(
                a: libraryHash,
                b: LibraryHash,
                comparisonType: StringComparison.OrdinalIgnoreCase);
    }

    [UnmanagedCallersOnly]
    private static int BinkPacingPoll(
        nint movie)
    {
        var trace = Volatile.Read(location: ref _binding)!;
        var original = (delegate* unmanaged<nint, int>)trace._binkWaitAddress;
        var result = original(movie);

        if (!trace.ObserveMovieFrame(movie: movie))
        {
            return result;
        }

        var error = NativeErrorState.Capture();

        trace._frameTrace!.RecordPacingPoll(requestedWait: result != 0);
        error.Restore();

        return result;
    }

    [UnmanagedCallersOnly]
    private static int BinkDecodeWait(
        nint movie,
        int timeout)
    {
        var trace = Volatile.Read(location: ref _binding)!;
        var original = (delegate* unmanaged<nint, int, int>)trace._binkAsyncWaitAddress;

        if (!trace.ObserveMovieFrame(movie: movie))
        {
            return original(
                movie,
                timeout);
        }

        var incomingError = NativeErrorState.Capture();
        var started = Stopwatch.GetTimestamp();

        incomingError.Restore();

        var result = original(
            movie,
            timeout);

        var error = NativeErrorState.Capture();

        trace._frameTrace!.RecordDecodeWait(
            ready: result != 0,
            ticks: Stopwatch.GetTimestamp() - started);

        error.Restore();

        return result;
    }

    private bool ObserveMovieFrame(
        nint movie)
    {
        return Volatile.Read(location: ref _disposed) == 0
            && Volatile.Read(location: ref _reports) < MaximumReports
            && _frameTrace?.Observes(movie: movie) == true;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void Sleep(
        uint milliseconds)
    {
        var trace = Volatile.Read(location: ref _binding)!;
        var original = (delegate* unmanaged[Stdcall]<uint, void>)Volatile.Read(location: ref trace._sleepAddress);

        if (!AudioMixerScheduling.IsCurrentMixerObserved
            || Volatile.Read(location: ref trace._disposed) != 0
            || Volatile.Read(location: ref trace._reports) >= MaximumReports
            || milliseconds > MovieMixerWaitAudit.MaximumTimedWaitMilliseconds)
        {
            original(milliseconds);

            return;
        }

        if (milliseconds == 0)
        {
            trace._mixerWaitAudit.RecordYield();
            original(milliseconds);

            return;
        }

        var incomingError = NativeErrorState.Capture();
        var started = Stopwatch.GetTimestamp();

        var tryPrecise = trace.ShouldTryPreciseWait(
            milliseconds: milliseconds,
            now: started);

        var usedPrecise = tryPrecise && MovieMixerPreciseWait.TryWait(milliseconds: milliseconds);
        var resultingError = incomingError;

        if (!usedPrecise)
        {
            incomingError.Restore();
            original(milliseconds);
            resultingError = NativeErrorState.Capture();
        }

        try
        {
            trace._mixerWaitAudit.RecordWait(
                requestedMilliseconds: milliseconds,
                elapsedTicks: Stopwatch.GetTimestamp() - started,
                triedPrecise: tryPrecise,
                usedPrecise: usedPrecise);
        }
        finally
        {
            resultingError.Restore();
        }
    }

    private bool ShouldTryPreciseWait(
        uint milliseconds,
        long now)
    {
        if (!_preciseMixerWaitEnabled || milliseconds > MovieMixerPreciseWait.MaximumMilliseconds)
        {
            return false;
        }

        var lastBlock = Volatile.Read(location: ref _lastAcceptedMovieBlock);
        var age = now - lastBlock;

        return lastBlock != 0 && age >= 0 && age <= ActiveMovieWindowTicks;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint WaitForEndpointEvent(
        nint handle,
        uint milliseconds)
    {
        var trace = Volatile.Read(location: ref _binding)!;

        var original
            = (delegate* unmanaged[Stdcall]<nint, uint, uint>)Volatile.Read(location: ref trace._endpointWaitAddress);

        var endpoint = trace._endpointTrace!;

        if (!AudioMixerScheduling.IsCurrentEndpointObserved
            || Volatile.Read(location: ref trace._disposed) != 0
            || Volatile.Read(location: ref trace._reports) >= MaximumReports
            || endpoint.ObserveWait(handle: handle) is not { } observed)
        {
            return original(
                handle,
                milliseconds);
        }

        var result = original(
            handle,
            milliseconds);

        var error = NativeErrorState.Capture();

        try
        {
            endpoint.RecordWait(
                observed: observed,
                result: result);
        }
        finally
        {
            error.Restore();
        }

        return result;
    }

    [UnmanagedCallersOnly]
    private static int RegisterSoundSystem(
        nint factory,
        nuint parameter)
    {
        var trace = Volatile.Read(location: ref _binding)!;
        var wrap = factory == trace._factoryAddress && parameter == 0;
        var original = (delegate* unmanaged<nint, nuint, int>)trace._registerAddress;

        var result = original(
            wrap
                ? (nint)(delegate* unmanaged<nuint, nint>)&OpenSoundSystem
                : factory,
            parameter);

        if (!wrap
            || Interlocked.Exchange(
                location1: ref trace._reportedRegistration,
                value: 1)
            != 0)
        {
            return result;
        }

        var error = NativeErrorState.Capture();

        try
        {
            Note(message: $"registrationResult={result}");
        }
        finally
        {
            error.Restore();
        }

        return result;
    }

    [UnmanagedCallersOnly]
    private static nint OpenSoundSystem(
        nuint parameter)
    {
        var trace = Volatile.Read(location: ref _binding)!;
        var original = (delegate* unmanaged<nuint, nint>)trace._factoryAddress;
        var result = original(parameter);

        return result == trace._openTrackAddress && Volatile.Read(location: ref trace._disposed) == 0
            ? (nint)(delegate* unmanaged<byte*, uint, uint, uint, nint, int>)&OpenTrack
            : result;
    }

    [UnmanagedCallersOnly]
    private static int OpenTrack(
        byte* channel,
        uint sampleRate,
        uint channels,
        uint flags,
        nint movie)
    {
        var trace = Volatile.Read(location: ref _binding)!;
        var original = (delegate* unmanaged<byte*, uint, uint, uint, nint, int>)trace._openTrackAddress;

        var result = original(
            channel,
            sampleRate,
            channels,
            flags,
            movie);

        if (result == 0 || channel == null || Volatile.Read(location: ref trace._disposed) != 0)
        {
            return result;
        }

        var error = NativeErrorState.Capture();

        try
        {
            trace.AttachTrack(
                channel: channel,
                sampleRate: sampleRate,
                channels: channels,
                movie: movie);
        }
        catch (Exception)
        {
            // ignored
        }
        finally
        {
            error.Restore();
        }

        return result;
    }

    private void AttachTrack(
        byte* channel,
        uint sampleRate,
        uint channels,
        nint movie)
    {
        var ready = (nint*)(channel + ReadyOffset);
        var unlock = (nint*)(channel + UnlockOffset);

        if (*ready != _readyAddress || *(nint*)(channel + LockOffset) != _lockAddress || *unlock != _unlockAddress)
        {
            return;
        }

        lock (_registrationLock)
        {
            if (_nextTrack >= MaximumTracks)
            {
                return;
            }

            var observedMovie = _frameTrace != null && *(nint*)(channel + 0x74) == movie
                ? movie
                : 0;

            var track = new MovieAudioTrack(
                id: ++_nextTrack,
                sampleRate: sampleRate,
                channels: channels,
                blockBytes: *(uint*)(channel + 0x98),
                primeBytes: *(uint*)(channel + 0x90),
                movie: observedMovie);

            _tracks[key: (nint)channel] = track;
            *ready = (nint)(delegate* unmanaged<nint, int>)&TrackReady;
            *unlock = (nint)(delegate* unmanaged<nint, uint, int>)&TrackUnlock;
        }
    }

    [UnmanagedCallersOnly]
    private static int TrackReady(
        nint channel)
    {
        var trace = Volatile.Read(location: ref _binding)!;
        var original = (delegate* unmanaged<nint, int>)trace._readyAddress;
        var result = original(channel);

        if (Volatile.Read(location: ref trace._disposed) == 0
            && trace._tracks.TryGetValue(
                key: channel,
                value: out var track)
            && track.RecordReady(ready: result != 0))
        {
            var error = NativeErrorState.Capture();

            try
            {
                track.RecordReadyObservation(
                    channel: channel,
                    ready: result != 0);
            }
            finally
            {
                error.Restore();
            }
        }

        return result;
    }

    [UnmanagedCallersOnly]
    private static int TrackUnlock(
        nint channel,
        uint bytes)
    {
        var trace = Volatile.Read(location: ref _binding)!;
        var original = (delegate* unmanaged<nint, uint, int>)trace._unlockAddress;

        var result = original(
            channel,
            bytes);

        if (Volatile.Read(location: ref trace._disposed) != 0
            || !trace._tracks.TryGetValue(
                key: channel,
                value: out var track))
        {
            return result;
        }

        track.RecordUnlock(
            accepted: result != 0,
            bytes: bytes);

        if (result == 0 || bytes == 0)
        {
            return result;
        }

        trace._frameTrace?.RecordAudio(movie: track.Movie);

        if (trace._preciseMixerWaitEnabled)
        {
            Volatile.Write(
                location: ref trace._lastAcceptedMovieBlock,
                value: Stopwatch.GetTimestamp());
        }

        return result;
    }

    private void Report()
    {
        if (Volatile.Read(location: ref _disposed) != 0
            || Volatile.Read(location: ref _reports) >= MaximumReports
            || Interlocked.Exchange(
                location1: ref _reporting,
                value: 1)
            != 0)
        {
            return;
        }

        try
        {
            var now = Stopwatch.GetTimestamp();

            var elapsed = Stopwatch.GetElapsedTime(
                startingTimestamp: _started,
                endingTimestamp: now);

            if (_mixerWaitAudit.TakeReport() is { } waitReport
                && !ReportSample(
                    elapsed: elapsed,
                    timestamp: now,
                    report: waitReport))
            {
                return;
            }

            if (_endpointTrace?.TakeReport(now: now) is { } endpointReport
                && !ReportSample(
                    elapsed: elapsed,
                    timestamp: now,
                    report: endpointReport))
            {
                return;
            }

            if (_frameTrace?.TakeReport(now: now) is { } frameReport
                && !ReportSample(
                    elapsed: elapsed,
                    timestamp: now,
                    report: frameReport))
            {
                return;
            }

            foreach ((var _, var track) in _tracks)
            {
                if (track.TakeReport(now: now) is { } report
                    && !ReportSample(
                        elapsed: elapsed,
                        timestamp: now,
                        report: report))
                {
                    break;
                }
            }
        }
        catch (Exception)
        {
            // ignored
        }
        finally
        {
            Volatile.Write(
                location: ref _reporting,
                value: 0);
        }
    }

    private bool ReportSample(
        TimeSpan elapsed,
        long timestamp,
        string report)
    {
        Note(
            message: FormattableString.Invariant(
                formattable:
                $"elapsedMs={elapsed.TotalMilliseconds:F0}; qpc={timestamp}; qpcFrequency={Stopwatch.Frequency}; {report}"));

        if (Interlocked.Increment(location: ref _reports) < MaximumReports)
        {
            return true;
        }

        _reporter.Change(
            dueTime: Timeout.Infinite,
            period: Timeout.Infinite);

        return false;
    }

    private static void Note(
        string message)
    {
        try
        {
            Console.Error.WriteLine(value: $"[movie-audio] {message}.");
        }
        catch (Exception)
        {
            // ignored
        }
    }
}
