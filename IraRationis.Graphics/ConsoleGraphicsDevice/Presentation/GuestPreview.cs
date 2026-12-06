// /*
//  * @file GuestPreview.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Presentation\GuestPreview.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using IraRationis.Graphics.Presentation;
using IraRationis.Graphics.Presentation.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int InputColorObservations = 3;

    private const int LastColorObservation = 64;

    private static readonly Lock GuestPreviewGate = new();

    private static long _lastPreviewTimestamp;

    private static long _previewFrameCount;

    private static int _previewWarningReported;

    private static readonly bool EnableTextureIntermediatePreview =
        Environment.GetEnvironmentVariable(variable: "IRX_PREVIEW_COMPLETED_DRAW") == "1";
    private static readonly bool EnableGuestPreviewWindow =
        Environment.GetEnvironmentVariable(variable: "IRX_PREVIEW_WINDOW") == "1";
    internal static readonly bool EnableStatusOnlyWindow = !EnableGuestPreviewWindow
        && Environment.GetEnvironmentVariable(
            variable: "IRX_STARTUP_STATUS_WINDOW")
        == "1";
    internal static readonly bool EnableStartupStatus = (EnableGuestPreviewWindow || EnableStatusOnlyWindow)
        && Environment.GetEnvironmentVariable(variable: "IRX_PREVIEW_STATUS") != "0";

    private static readonly Lock StatusGate = new();

    private static int _compileStarted;

    private static int _compileActive;

    private static int _compileSucceeded;

    private static int _compileFailed;

    private static string _lastProfile = string.Empty;

    private static readonly bool EnableColorFlow =
        Environment.GetEnvironmentVariable(variable: "IRX_TRACE_COLOR_FLOW") != "0";
    private static readonly bool EnableInputColorTrace =
        Environment.GetEnvironmentVariable(variable: "IRX_R31_INPUT_COLOR_TRACE") == "1";

    private static int _inputColorRequested;

    private static readonly Dictionary<string, int> InputColorSamples = new(comparer: StringComparer.Ordinal);

    // Protected by the existing preview gate. No additional capture files are written.
    private static readonly Dictionary<string, int> ColorSamples = new(comparer: StringComparer.Ordinal);

    private static void BeginShaderCompilation(
        string profile)
    {
        if (!EnableStartupStatus)
        {
            return;
        }

        lock (StatusGate)
        {
            _compileStarted++;

            _compileActive++;

            _lastProfile = profile;
        }

        // Do not wait for the UI thread: shader compilation must not depend on a window.
        GuestPreviewWindow.EnsureStarted();
    }

    private static void EndShaderCompilation(
        bool succeeded)
    {
        if (!EnableStartupStatus)
        {
            return;
        }

        lock (StatusGate)
        {
            _compileActive--;

            if (succeeded)
            {
                _compileSucceeded++;
            }
            else
            {
                _compileFailed++;
            }
        }
    }

    internal static (int Started, int Active, int Succeeded, int Failed, string Profile) StatusSnapshot()
    {
        lock (StatusGate)
        {
            return (_compileStarted, _compileActive, _compileSucceeded, _compileFailed, _lastProfile);
        }
    }

    // Called from the input ABI. Do not touch GPU objects or take graphics locks here.
    public static void RequestInputColorTrace()
    {
        if (EnableInputColorTrace)
        {
            _ = Interlocked.CompareExchange(
                location1: ref _inputColorRequested,
                value: 1,
                comparand: 0);
        }
    }

    private static bool ReserveColorSample(
        string stage)
    {
        var count = ColorSamples.GetValueOrDefault(key: stage);

        if (count >= LastColorObservation)
        {
            return false;
        }

        count++;

        ColorSamples[key: stage] = count;

        // Sample startup and later frame boundaries without an unbounded readback cost.
        return IsColorObservation(count: count);
    }

    private static bool IsColorObservation(
        int count)
    {
        return count is > 0 and <= LastColorObservation && (count <= 3 || (count & (count - 1)) == 0);
    }

    private static void TraceColor(
        nint queue,
        nint target,
        string stage,
        bool cpuUploadCompleted = false)
    {
        if ((!EnableColorFlow && !EnableInputColorTrace) || queue == 0 || !IsResource(value: target))
        {
            return;
        }

        lock (GuestPreviewGate)
        {
            if (EnableInputColorTrace && Volatile.Read(location: ref _inputColorRequested) != 0)
            {
                var count = InputColorSamples.GetValueOrDefault(key: stage);

                if (count >= InputColorObservations)
                {
                    return;
                }

                count++;

                InputColorSamples[key: stage] = count;

                stage = "R31-after-Y/" + stage;

                ColorSamples[key: stage] = count;
            }
            else if (!EnableColorFlow || !ReserveColorSample(stage: stage))
            {
                return;
            }

            var writer = GetResourceWriterQueue(resource: target);

            if (writer != queue && !(cpuUploadCompleted && writer == 0))
            {
                Console.Error.WriteLine(
                    value:
                    $"[graphics] IRX-GFX-COLOR-R17.2: stage={stage}, observation={ColorSamples.GetValueOrDefault(key: stage)}, SKIPPED (source authority or queue mismatch).");

                return;
            }

            try
            {
                // The caller has fenced the producing segment or completed its upload.
                // The supported draw paths restore the color resource to COMMON.
                // A diagnostic readback does not create or update a window.
                _ = ReadTexturePreviewFrame(
                    queue: queue,
                    target: target,
                    present: false,
                    traceStage: stage);
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine(
                    value:
                    $"[graphics] IRX-GFX-COLOR-R17.2: stage={stage}, observation={ColorSamples.GetValueOrDefault(key: stage)}, readback failed: {exception.Message}");
            }
        }
    }

    private static ColorStats MeasureColor(
        ReadOnlySpan<byte> data,
        int width,
        int height,
        int pitch)
    {
        var nonBlack = 0;
        var nonZeroAlpha = 0;

        byte maxRgb = 0;

        var left = width;
        var top = height;
        var right = -1;
        var bottom = -1;

        for (var coordinateY = 0; coordinateY < height; coordinateY++)
        {
            var row = data.Slice(
                start: coordinateY * pitch,
                length: width * 4);

            for (var coordinateX = 0; coordinateX < width; coordinateX++)
            {
                var offset = coordinateX * 4;

                var maximum = Math.Max(
                    val1: row[index: offset],
                    val2: Math.Max(
                        val1: row[index: offset + 1],
                        val2: row[index: offset + 2]));

                maxRgb = Math.Max(
                    val1: maxRgb,
                    val2: maximum);

                if (row[index: offset + 3] != 0)
                {
                    nonZeroAlpha++;
                }

                if (maximum == 0)
                {
                    continue;
                }

                nonBlack++;

                left = Math.Min(
                    val1: left,
                    val2: coordinateX);

                top = Math.Min(
                    val1: top,
                    val2: coordinateY);

                right = Math.Max(
                    val1: right,
                    val2: coordinateX);

                bottom = Math.Max(
                    val1: bottom,
                    val2: coordinateY);
            }
        }

        var center = BinaryPrimitives.ReadUInt32LittleEndian(
            source: data.Slice(
                start: height / 2 * pitch + width / 2 * 4,
                length: 4));

        return new ColorStats(
            NonBlack: nonBlack,
            NonZeroAlpha: nonZeroAlpha,
            MaxRgb: maxRgb,
            Left: left,
            Top: top,
            Right: right,
            Bottom: bottom,
            Center: center);
    }

    private static void WriteColorStats(
        string stage,
        ResourceObject* resource,
        void* mapped,
        ulong bytes,
        uint pitch)
    {
        var desc = resource->Description;
        var width = checked((int)desc.Width);
        var height = checked((int)desc.Height);

        var data = new ReadOnlySpan<byte>(
            pointer: mapped,
            length: checked((int)bytes));

        var rowPitch = checked((int)pitch);

        var stats = MeasureColor(
            data: data,
            width: width,
            height: height,
            pitch: rowPitch);

        var bounds = stats.NonBlack == 0
            ? "none"
            : $"{stats.Left},{stats.Top}..{stats.Right},{stats.Bottom}";

        Console.Error.WriteLine(
            value:
            $"[graphics] IRX-GFX-COLOR-R17.2: stage={stage}, observation={ColorSamples.GetValueOrDefault(key: stage)}, generation={resource->Generation}, guest=0x{resource->Address:X}, size={width}x{height}, format={desc.Format}, nonBlack={stats.NonBlack}/{width * height}, nonZeroAlpha={stats.NonZeroAlpha}, maxRgb={stats.MaxRgb}, bounds={bounds}, centerRaw=0x{stats.Center:X8}.");

        if (EnableInputColorTrace)
        {
            // Exclude row padding: compare only the actual pixel bytes.
            using var hash = IncrementalHash.CreateHash(
                hashAlgorithm: HashAlgorithmName.SHA256);

            for (var coordinateY = 0; coordinateY < height; coordinateY++)
            {
                hash.AppendData(
                    data: data.Slice(
                        start: coordinateY * rowPitch,
                        length: width * 4));
            }

            var digest = Convert.ToHexString(inArray: hash.GetHashAndReset());

            Console.Error.WriteLine(
                value:
                $"[graphics] IRX-R31-COLOR: stage={stage}; observation={ColorSamples.GetValueOrDefault(key: stage)}; generation={resource->Generation}; size={width}x{height}; format={desc.Format}; sha256={digest}; qpc={Stopwatch.GetTimestamp()}");
        }
    }

    private static void VerifyColorStats()
    {
        // Padded rows: the nonzero padding must never count as image content.
        Span<byte> data = stackalloc byte[24];

        data.Clear();

        data[index: 8] = 255;

        data[index: 20] = 255;

        data[index: 3] = 255;

        data[index: 16] = 17;

        data[index: 19] = 255;

        var stats = MeasureColor(
            data: data,
            width: 2,
            height: 2,
            pitch: 12);

        if (stats
            != new ColorStats(
                NonBlack: 1,
                NonZeroAlpha: 2,
                MaxRgb: 17,
                Left: 1,
                Top: 1,
                Right: 1,
                Bottom: 1,
                Center: 0xFF000011))
        {
            throw new InvalidOperationException(message: "R17.1 color statistics regression failed.");
        }

        int[] expectedObservations = [1, 2, 3, 4, 8, 16, 32, 64];

        if (!Enumerable
                .Range(
                    start: 1,
                    count: 65)
                .Where(predicate: IsColorObservation)
                .SequenceEqual(second: expectedObservations)
            || IsColorObservation(count: 0)
            || IsColorObservation(count: -1))
        {
            throw new InvalidOperationException(message: "R17.2 color sampling regression failed.");
        }

        Console.Error.WriteLine(
            value: "[graphics-probe] R17.2 full-resolution color statistics and sampling passed (CPU only).");

        Console.Error.WriteLine(
            value:
            $"[graphics] IRX-GFX-COLOR-R17.2: enabled={EnableColorFlow}; observations=1,2,3,4,8,16,32,64; set IRX_TRACE_COLOR_FLOW=0 to disable.");
    }

    private static void PreviewCompletedTextureDraw(
        nint queue,
        nint target)
    {
        if (EnableTextureIntermediatePreview && EnableGuestPreviewWindow)
        {
            _ = TryPreviewTextureResource(
                queue: queue,
                target: target,
                present: false);
        }
    }

    private static bool TryPreviewTextureResource(
        nint queue,
        nint target,
        bool present)
    {
        if (!EnableGuestPreviewWindow
            || !IsResource(value: target)
            || queue == 0
            || GetResourceWriterQueue(resource: target) != queue)
        {
            return false;
        }

        lock (GuestPreviewGate)
        {
            var now = Stopwatch.GetTimestamp();

            // Limit intermediate previews only. PresentX always reads its actual source.
            // This is a readback window, not a production swap chain or A/V clock.
            if (!present
                && _lastPreviewTimestamp != 0
                && Stopwatch.GetElapsedTime(
                        startingTimestamp: _lastPreviewTimestamp,
                        endingTimestamp: now)
                    .TotalMilliseconds
                < 67)
            {
                return false;
            }

            try
            {
                var frame = ReadTexturePreviewFrame(
                    queue: queue,
                    target: target,
                    present: present);

                if (frame == null)
                {
                    return false;
                }

                if (!GuestPreviewWindow.Publish(frame: frame))
                {
                    return false;
                }

                _lastPreviewTimestamp = now;

                if (frame.Id <= 4 || (frame.Id & (frame.Id - 1)) == 0)
                {
                    Console.Error.WriteLine(
                        value:
                        $"[graphics] IRX-GFX-PREVIEW-R16: QUEUED {frame.Width}x{frame.Height} readback #{frame.Id}; source={(present ? "PresentX" : "intermediate draw")}, sampledNonBlack={frame.NonBlack}.");
                }

                return true;
            }
            catch (Exception exception)
            {
                if (Interlocked.Exchange(
                        location1: ref _previewWarningReported,
                        value: 1)
                    == 0)
                {
                    Console.Error.WriteLine(value: $"[graphics] R16 preview failed: {exception.Message}");
                }

                return false;
            }
        }
    }

    private static GuestPreviewFrame? ReadTexturePreviewFrame(
        nint queue,
        nint target,
        bool present,
        string? traceStage = null)
    {
        var resource = (ResourceObject*)target;
        var desc = resource->Description;

        if (resource->HostResource == 0
            || desc.Dimension != 3
            || desc.Width is 0 or > 8192
            || desc.Height is 0 or > 8192
            || desc.DepthOrArraySize != 1
            || desc.MipLevels != 1
            || desc.SampleCount != 1
            || desc.Format is not (28 or 29 or 87 or 91))
        {
            if (traceStage != null)
            {
                Console.Error.WriteLine(
                    value:
                    $"[graphics] IRX-GFX-COLOR-R17.2: stage={traceStage}, observation={ColorSamples.GetValueOrDefault(key: traceStage)}, SKIPPED (unsupported resource shape or format {desc.Format}).");
            }

            return null;
        }

        var width = (uint)desc.Width;
        var height = desc.Height;
        var pitch = (width * 4U + 255U) & ~255U;
        var bytes = (ulong)pitch * height;

        if (bytes > TextureMaximumTextureBytes)
        {
            return null;
        }

        nint readback = 0, allocator = 0, list = 0;

        try
        {
            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: bytes),
                    heapKind: 3,
                    state: CopyDestination,
                    output: &readback),
                operation: "R16 preview readback allocation");

            CreateUtilityCommandList(
                allocator: out allocator,
                list: out list);

            var footprint = new HostTextureTransferFootprint(
                Subresource: 0,
                Format: desc.Format,
                Width: width,
                Height: height,
                RowPitch: pitch,
                Offset: 0);

            TransitionHostResource(
                list: list,
                resource: resource->HostResource,
                before: 0,
                after: CopySource);

            RecordHostTextureTransfer(
                list: list,
                texture: resource->HostResource,
                buffer: readback,
                bufferBytes: bytes,
                footprint: footprint,
                upload: false);

            TransitionHostResource(
                list: list,
                resource: resource->HostResource,
                before: CopySource,
                after: 0);

            SubmitUtilityCommandList(
                queue: queue,
                list: list);

            var range = new HostRange { End = (nuint)bytes };

            void* mapped = null;

            CheckHostResult(
                resultCode: ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void**, int>)Slot(
                    value: readback,
                    index: 8))(
                    readback,
                    0,
                    &range,
                    &mapped),
                operation: "R16 map preview readback");

            if (mapped == null)
            {
                return null;
            }

            try
            {
                if (traceStage != null)
                {
                    WriteColorStats(
                        stage: traceStage,
                        resource: resource,
                        mapped: mapped,
                        bytes: bytes,
                        pitch: pitch);

                    return null;
                }

                if (EnableColorFlow && present && ReserveColorSample(stage: "PresentX"))
                {
                    WriteColorStats(
                        stage: "PresentX",
                        resource: resource,
                        mapped: mapped,
                        bytes: bytes,
                        pitch: pitch);
                }

                var scale = Math.Min(
                    val1: 1.0,
                    val2: Math.Min(
                        val1: 1280.0 / width,
                        val2: 720.0 / height));

                var previewWidth = Math.Max(
                    val1: 1,
                    val2: (int)(width * scale));

                var previewHeight = Math.Max(
                    val1: 1,
                    val2: (int)(height * scale));

                var pixels = new byte[checked(previewWidth * previewHeight * 4)];
                var nonBlack = 0;

                for (var coordinateY = 0; coordinateY < previewHeight; coordinateY++)
                {
                    var sourceY = (uint)((ulong)coordinateY * height / (uint)previewHeight);
                    var row = (byte*)mapped + (nuint)((ulong)sourceY * pitch);

                    for (var coordinateX = 0; coordinateX < previewWidth; coordinateX++)
                    {
                        var sourceX = (uint)((ulong)coordinateX * width / (uint)previewWidth);
                        var pixel = row + sourceX * 4;
                        var index = (coordinateY * previewWidth + coordinateX) * 4;
                        var rgba = desc.Format is 28 or 29;

                        pixels[index] = pixel[rgba
                            ? 2
                            : 0];

                        pixels[index + 1] = pixel[1];

                        pixels[index + 2] = pixel[rgba
                            ? 0
                            : 2];

                        pixels[index + 3] = 255;

                        if ((pixels[index] | pixels[index + 1] | pixels[index + 2]) != 0)
                        {
                            nonBlack++;
                        }
                    }
                }

                return new GuestPreviewFrame(
                    Id: Interlocked.Increment(location: ref _previewFrameCount),
                    Width: previewWidth,
                    Height: previewHeight,
                    Pixels: pixels,
                    NonBlack: nonBlack,
                    Present: present);
            }
            finally
            {
                var written = default(HostRange);

                ((delegate* unmanaged[Stdcall]<nint, uint, HostRange*, void>)Slot(
                    value: readback,
                    index: 9))(
                    readback,
                    0,
                    &written);
            }
        }
        finally
        {
            ReleaseUtilityCommands(
                list: list,
                allocator: allocator,
                resource: readback);
        }
    }
}
