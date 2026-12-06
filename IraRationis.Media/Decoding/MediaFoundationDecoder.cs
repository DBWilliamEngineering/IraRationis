// /*
//  * @file MediaFoundationDecoder.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Decoding\MediaFoundationDecoder.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using IraRationis.Media.Decoding.Models;

namespace IraRationis.Media.Decoding;

/// <summary>
///     Bounded in-process Windows decoder for independently supplied local MP4 media.
///     Returns the existing playback contract without launching a decoder process.
/// </summary>
public static unsafe partial class MediaFoundationDecoder
{
    private const uint AllStreams = 0xFFFFFFFE;

    private const uint VideoStream = 0xFFFFFFFC;

    private const uint AudioStream = 0xFFFFFFFD;

    private const uint EndOfStream = 0x2;

    private const uint NativeMediaTypeChanged = 0x10;

    private const uint CurrentMediaTypeChanged = 0x20;

    private const uint FormatChangeFlags = NativeMediaTypeChanged | CurrentMediaTypeChanged;

    private const uint SupportedFlags = EndOfStream | FormatChangeFlags;

    private const int MaxConsecutiveFormatEvents = 32;

    private const uint FramesPerSecond = 30;

    private const long TicksPerSecond = 10_000_000;

    private const int MaxVideoBytes = 128 * 1024 * 1024;

    private const int MaxAudioBytes = 48000 * 2 * 2 * 5;

    private static readonly Guid MajorType = new(g: "48eba18e-f8c9-4687-bf11-0a74c9f96a8f");

    private static readonly Guid Subtype = new(g: "f7e34c9a-42e8-4714-b74b-cb29d72c35e5");

    private static readonly Guid VideoType = new(g: "73646976-0000-0010-8000-00aa00389b71");

    private static readonly Guid AudioType = new(g: "73647561-0000-0010-8000-00aa00389b71");

    private static readonly Guid Nv12 = new(g: "3231564e-0000-0010-8000-00aa00389b71");

    private static readonly Guid Pcm = new(g: "00000001-0000-0010-8000-00aa00389b71");

    private static readonly Guid FrameSize = new(g: "1652c33d-d6b2-4012-b834-72030849a37d");

    private static readonly Guid FrameRateAttribute = new(g: "c459a2e8-3d2c-4e44-b132-fee5156c7bb0");

    private static readonly Guid Channels = new(g: "37e48bf5-645e-4c5b-89de-ada9e29b696a");

    private static readonly Guid SampleRate = new(g: "5faeeae7-0290-4c31-9e8a-c534f68d9dba");

    private static readonly Guid BitsPerSample = new(g: "f2deb57f-40fa-4764-aa33-ed4f2d1ff669");

    private static readonly Guid AverageBytesPerSecond = new(g: "1aab75c8-cfef-451c-ab95-ac034b8e1731");

    private static readonly Guid BlockAlignment = new(g: "322de230-9eeb-43bd-ab7a-ff412251541d");

    private static readonly Guid MinimumDisplayAperture = new(g: "d7388766-18fe-48c6-a177-ee894867c8c4");

    private static readonly Guid GeometricAperture = new(g: "66758743-7e5f-400d-980a-aa8596c85696");

    private static readonly Guid Buffer2D = new(g: "7dc9d5f9-9ed9-44ec-9bbf-0600bb589fbb");

    public static DecodedClip Decode(
        string inputPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: inputPath);

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(message: "Media Foundation requires Windows.");
        }

        var path = Path.GetFullPath(path: inputPath);
        var root = Path.GetPathRoot(path: path);

        if (root is null
            || root is not [var _, ':', var _]
            || !Path
                .GetExtension(path: path)
                .Equals(
                    value: ".mp4",
                    comparisonType: StringComparison.OrdinalIgnoreCase)
            || new DriveInfo(driveName: root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram)
            || !File.Exists(path: path))
        {
            throw new ArgumentException(
                message: "Select a local MP4 file on a local drive.",
                paramName: nameof(inputPath));
        }

        Check(
            resultCode: CoInitializeEx(
                reserved: 0,
                mode: 0),
            operation: "CoInitializeEx");

        try
        {
            Check(
                resultCode: MFStartup(
                    version: 0x00020070,
                    flags: 0),
                operation: "MFStartup");

            try
            {
                var video = ReadVideo(path: path);
                var audio = ReadAudio(path: path);

                var pcm = AlignAudio(
                    video: video,
                    audio: audio);

                Console.Error.WriteLine(
                    value:
                    $"[media] IRX-R39.1: Media Foundation decoded {video.Frames.Length / video.FrameBytes} frames; "
                    + $"size={video.Width}x{video.Height}; PCM samples={pcm.Length}.");

                return new DecodedClip(
                    Width: video.Width,
                    Height: video.Height,
                    Nv12: video.Frames,
                    Pcm: pcm,
                    SampleRate: 48000,
                    Channels: 2);
            }
            finally
            {
                Check(
                    resultCode: MFShutdown(),
                    operation: "MFShutdown");
            }
        }
        finally
        {
            CoUninitialize();
        }
    }

    // Keep the video timeline authoritative for the existing constant-rate player.
    // Only small edge corrections are supported; never conceal gaps inside a track.
    private static short[] AlignAudio(
        MediaFoundationDecoderVideoPayload video,
        MediaFoundationDecoderAudioPayload audio)
    {
        const int sampleRate = 48000;
        const int channels = 2;
        const int maxCorrectionFrames = sampleRate / 10;

        var videoFrames = video.Frames.Length / video.FrameBytes;
        var targetFrames = checked(videoFrames * (sampleRate / (int)FramesPerSecond));
        var audioFrames = audio.Samples.Length / channels;
        var startDeltaTicks = (decimal)audio.Start - video.Start;

        var startDeltaFrames = decimal.Round(
            d: startDeltaTicks * sampleRate / TicksPerSecond,
            decimals: 0,
            mode: MidpointRounding.AwayFromZero);

        var endDeltaFrames = startDeltaFrames + audioFrames - targetFrames;

        Console.Error.WriteLine(
            value: $"[media] IRX-R39.1: timeline videoStart={video.Start}; audioStart={audio.Start}; "
            + $"videoFrames={videoFrames}; audioFrames={audioFrames}; targetAudioFrames={targetFrames}; "
            + $"startDeltaFrames={startDeltaFrames}; endDeltaFrames={endDeltaFrames} (48 kHz frames).");

        if (targetFrames <= 0
            || audioFrames <= 0
            || audio.Samples.Length % channels != 0
            || Math.Abs(value: startDeltaFrames) > maxCorrectionFrames
            || Math.Abs(value: endDeltaFrames) > maxCorrectionFrames)
        {
            throw new InvalidDataException(
                message: "Audio/video alignment exceeds the bounded 100 ms edge-correction contract.");
        }

        var offset = (int)startDeltaFrames;

        var sourceStart = Math.Max(
            val1: 0,
            val2: -offset);

        var destinationStart = Math.Max(
            val1: 0,
            val2: offset);

        var copyFrames = Math.Min(
            val1: audioFrames - sourceStart,
            val2: targetFrames - destinationStart);

        if (copyFrames <= 0)
        {
            throw new InvalidDataException(message: "Audio and video timelines do not overlap.");
        }

        if (offset == 0 && audioFrames == targetFrames)
        {
            return audio.Samples;
        }

        var aligned = new short[checked(targetFrames * channels)];

        audio
            .Samples.AsSpan(
                start: sourceStart * channels,
                length: copyFrames * channels)
            .CopyTo(destination: aligned.AsSpan(start: destinationStart * channels));

        var tailTrim = audioFrames - sourceStart - copyFrames;
        var tailPad = targetFrames - destinationStart - copyFrames;

        Console.Error.WriteLine(
            value: $"[media] IRX-R39.1: alignment headTrim={sourceStart}; headPad={destinationStart}; "
            + $"tailTrim={tailTrim}; tailPad={tailPad}; copied={copyFrames} (48 kHz frames).");

        return aligned;
    }

    private static MediaFoundationDecoderVideoPayload ReadVideo(
        string path)
    {
        var reader = Open(
            path: path,
            stream: VideoStream,
            major: VideoType,
            subtype: Nv12);

        try
        {
            // The output type is provisional until the first decoded sample.
            var provisionalType = CurrentType(
                reader: reader,
                stream: VideoStream);

            try
            {
                var provisionalSize = GetUInt64(
                    type: provisionalType,
                    key: FrameSize);

                Console.Error.WriteLine(
                    value: $"[media] IRX-R39: provisional video {provisionalSize >> 32}x{(uint)provisionalSize}.");
            }
            finally
            {
                Release(instance: provisionalType);
            }

            var layout = default(MediaFoundationDecoderVideoLayout);
            var frame = Array.Empty<byte>();
            var cropped = Array.Empty<byte>();

            using var output = new MemoryStream();

            var count = 0;
            var start = 0L;

            for (;;)
            {
                var sample = ReadSample(
                    reader: reader,
                    stream: VideoStream,
                    timestamp: out var timestamp,
                    end: out var end,
                    formatFlags: out var formatFlags);

                if (sample == 0)
                {
                    if (end)
                    {
                        break;
                    }

                    throw new InvalidDataException(message: "Video sample is missing.");
                }

                try
                {
                    if (count == 0 || formatFlags != 0)
                    {
                        var current = ValidateVideoType(reader: reader);

                        if (count == 0)
                        {
                            layout = current;

                            frame = new byte[layout.CodedBytes];

                            cropped = layout.IsFullFrame
                                ? Array.Empty<byte>()
                                : new byte[layout.VisibleBytes];

                            start = timestamp;

                            Console.Error.WriteLine(
                                value:
                                $"[media] IRX-R39: first sample negotiated {layout.CodedWidth}x{layout.CodedHeight}; "
                                + $"display={layout.Width}x{layout.Height}; origin={layout.X},{layout.Y}; flags=0x{formatFlags:X}.");
                        }
                        else if (current != layout)
                        {
                            throw new InvalidDataException(
                                message: $"Video layout changed after {count} frames: {layout} -> {current}.");
                        }
                        else
                        {
                            Console.Error.WriteLine(
                                value: $"[media] IRX-R39: compatible video format notification 0x{formatFlags:X}.");
                        }
                    }

                    var expected = (double)start + count * TicksPerSecond / FramesPerSecond;

                    if (count >= 150
                        || output.Length + layout.VisibleBytes > MaxVideoBytes
                        || Math.Abs(value: timestamp - expected) > 166667)
                    {
                        throw new InvalidDataException(
                            message: "Video exceeds the bounded constant-rate playback contract.");
                    }

                    CopyFrame(
                        sample: sample,
                        destination: frame);

                    if (layout.IsFullFrame)
                    {
                        output.Write(buffer: frame);
                    }
                    else
                    {
                        CopyVisibleFrame(
                            source: frame,
                            layout: layout,
                            destination: cropped);

                        output.Write(buffer: cropped);
                    }

                    count++;
                }
                finally
                {
                    Release(instance: sample);
                }

                if (end)
                {
                    break;
                }
            }

            if (count == 0)
            {
                throw new InvalidDataException(message: "No video frames decoded.");
            }

            return new MediaFoundationDecoderVideoPayload(
                Width: layout.Width,
                Height: layout.Height,
                FrameBytes: layout.VisibleBytes,
                Start: start,
                Frames: output.ToArray());
        }
        finally
        {
            Release(instance: reader);
        }
    }

    private static MediaFoundationDecoderAudioPayload ReadAudio(
        string path)
    {
        var reader = Open(
            path: path,
            stream: AudioStream,
            major: AudioType,
            subtype: Pcm);

        try
        {
            using var output = new MemoryStream();

            var start = 0L;
            var count = 0;

            for (;;)
            {
                var sample = ReadSample(
                    reader: reader,
                    stream: AudioStream,
                    timestamp: out var timestamp,
                    end: out var end,
                    formatFlags: out var formatFlags);

                if (sample == 0)
                {
                    if (end)
                    {
                        break;
                    }

                    throw new InvalidDataException(message: "Audio sample is missing.");
                }

                try
                {
                    if (count == 0 || formatFlags != 0)
                    {
                        ValidateAudioType(reader: reader);

                        if (count == 0)
                        {
                            start = timestamp;
                        }

                        if (formatFlags != 0)
                        {
                            Console.Error.WriteLine(
                                value: $"[media] IRX-R39: compatible audio format notification 0x{formatFlags:X}.");
                        }
                    }

                    var expected = (double)start + output.Length / 4 * TicksPerSecond / 48000;

                    if (Math.Abs(value: timestamp - expected) > 333334 || count >= 10000)
                    {
                        throw new InvalidDataException(message: "Audio timeline is discontinuous.");
                    }

                    CopyAudio(
                        sample: sample,
                        output: output);

                    count++;
                }
                finally
                {
                    Release(instance: sample);
                }

                if (end)
                {
                    break;
                }
            }

            if (output.Length == 0)
            {
                throw new InvalidDataException(message: "No PCM audio decoded.");
            }

            var bytes = output.ToArray();

            var pcm = MemoryMarshal
                .Cast<byte, short>(span: bytes.AsSpan())
                .ToArray();

            return new MediaFoundationDecoderAudioPayload(
                Start: start,
                Samples: pcm);
        }
        finally
        {
            Release(instance: reader);
        }
    }

    private static nint Open(
        string path,
        uint stream,
        Guid major,
        Guid subtype)
    {
        var byteStream = nint.Zero;
        var reader = nint.Zero;
        var type = nint.Zero;

        try
        {
            Check(
                resultCode: MfCreateFile(
                    access: 1,
                    openMode: 0,
                    flags: 0,
                    path: path,
                    stream: out byteStream),
                operation: "MFCreateFile");

            Check(
                resultCode: MfCreateSourceReaderFromByteStream(
                    stream: byteStream,
                    attributes: 0,
                    reader: out reader),
                operation: "MFCreateSourceReaderFromByteStream");

            var select = (delegate* unmanaged[Stdcall]<nint, uint, int, int>)Slot(
                instance: reader,
                index: 4);

            Check(
                resultCode: select(
                    reader,
                    AllStreams,
                    0),
                operation: "Disable streams");

            Check(
                resultCode: select(
                    reader,
                    stream,
                    1),
                operation: "Select stream");

            Check(
                resultCode: MfCreateMediaType(type: out type),
                operation: "MFCreateMediaType");

            SetGuid(
                type: type,
                key: MajorType,
                value: major);

            SetGuid(
                type: type,
                key: Subtype,
                value: subtype);

            if (stream == AudioStream)
            {
                SetUInt32(
                    type: type,
                    key: Channels,
                    value: 2);

                SetUInt32(
                    type: type,
                    key: SampleRate,
                    value: 48000);

                SetUInt32(
                    type: type,
                    key: BitsPerSample,
                    value: 16);

                SetUInt32(
                    type: type,
                    key: BlockAlignment,
                    value: 4);

                SetUInt32(
                    type: type,
                    key: AverageBytesPerSecond,
                    value: 192000);
            }

            var set = (delegate* unmanaged[Stdcall]<nint, uint, uint*, nint, int>)Slot(
                instance: reader,
                index: 7);

            Check(
                resultCode: set(
                    reader,
                    stream,
                    null,
                    type),
                operation: "SetCurrentMediaType");

            var result = reader;

            reader = 0;

            return result;
        }
        finally
        {
            Release(instance: type);

            Release(instance: reader);

            Release(instance: byteStream);
        }
    }

    private static nint CurrentType(
        nint reader,
        uint stream)
    {
        var type = nint.Zero;

        var get = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(
            instance: reader,
            index: 6);

        Check(
            resultCode: get(
                reader,
                stream,
                &type),
            operation: "GetCurrentMediaType");

        return type;
    }

    private static MediaFoundationDecoderVideoLayout ValidateVideoType(
        nint reader)
    {
        var type = CurrentType(
            reader: reader,
            stream: VideoStream);

        try
        {
            RequireGuid(
                type: type,
                key: MajorType,
                expected: VideoType);

            RequireGuid(
                type: type,
                key: Subtype,
                expected: Nv12);

            var size = GetUInt64(
                type: type,
                key: FrameSize);

            var width = checked((int)(size >> 32));
            var height = checked((int)(size & uint.MaxValue));

            var frameRateRatio = GetUInt64(
                type: type,
                key: FrameRateAttribute);

            var numerator = (uint)(frameRateRatio >> 32);
            var denominator = (uint)(frameRateRatio & uint.MaxValue);

            if (width is < 2 or > 1920
                || height is < 2 or > 1088
                || (width & 1) != 0
                || (height & 1) != 0
                || denominator == 0
                || numerator != (ulong)FramesPerSecond * denominator)
            {
                throw new InvalidDataException(
                    message:
                    "Unsupported coded dimensions or frame rate; expected even NV12 up to 1920x1088 at 30 FPS.");
            }

            // Prefer the declared valid image area. Never infer a crop from padding alone.
            if (!TryGetAperture(
                    type: type,
                    key: MinimumDisplayAperture,
                    area: out var area)
                && !TryGetAperture(
                    type: type,
                    key: GeometricAperture,
                    area: out area))
            {
                area = (0, 0, width, height);
            }

            var layout = new MediaFoundationDecoderVideoLayout(
                CodedWidth: width,
                CodedHeight: height,
                X: area.X,
                Y: area.Y,
                Width: area.Width,
                Height: area.Height);

            if (layout.X < 0
                || layout.Y < 0
                || layout.Width is < 2 or > 1920
                || layout.Height is < 2 or > 1080
                || (layout.X & 1) != 0
                || (layout.Y & 1) != 0
                || (layout.Width & 1) != 0
                || (layout.Height & 1) != 0
                || (long)layout.X + layout.Width > width
                || (long)layout.Y + layout.Height > height)
            {
                throw new InvalidDataException(message: $"Unsupported NV12 display aperture: {layout}.");
            }

            return layout;
        }
        finally
        {
            Release(instance: type);
        }
    }

    private static void ValidateAudioType(
        nint reader)
    {
        var type = CurrentType(
            reader: reader,
            stream: AudioStream);

        try
        {
            RequireGuid(
                type: type,
                key: MajorType,
                expected: AudioType);

            RequireGuid(
                type: type,
                key: Subtype,
                expected: Pcm);

            if (GetUInt32(
                    type: type,
                    key: Channels)
                != 2
                || GetUInt32(
                    type: type,
                    key: SampleRate)
                != 48000
                || GetUInt32(
                    type: type,
                    key: BitsPerSample)
                != 16
                || GetUInt32(
                    type: type,
                    key: BlockAlignment)
                != 4)
            {
                throw new InvalidDataException(message: "The player requires stereo 48 kHz PCM16 audio.");
            }
        }
        finally
        {
            Release(instance: type);
        }
    }

    private static nint ReadSample(
        nint reader,
        uint stream,
        out long timestamp,
        out bool end,
        out uint formatFlags)
    {
        var read = (delegate* unmanaged[Stdcall]<nint, uint, uint, uint*, uint*, long*, nint*, int>)Slot(
            instance: reader,
            index: 9);

        formatFlags = 0;

        for (var attempt = 0; attempt < MaxConsecutiveFormatEvents; attempt++)
        {
            var sample = nint.Zero;
            var flags = 0U;
            var actual = 0U;
            var time = 0L;

            try
            {
                var resultCode = read(
                    reader,
                    stream,
                    0,
                    &actual,
                    &flags,
                    &time,
                    &sample);

                Check(
                    resultCode: resultCode,
                    operation: "ReadSample");

                if ((flags & ~SupportedFlags) != 0)
                {
                    throw new InvalidDataException(message: $"Unsupported source-reader flags: 0x{flags:X}.");
                }

                // Retain notifications across sample-free reads. The caller inspects
                // the current type when a sample actually arrives.
                formatFlags |= flags & FormatChangeFlags;

                timestamp = time;

                end = (flags & EndOfStream) != 0;

                if (sample != 0 || end)
                {
                    var result = sample;

                    sample = 0;

                    return result;
                }

                if ((flags & FormatChangeFlags) == 0)
                {
                    throw new InvalidDataException(message: "Source reader returned no sample or supported event.");
                }
            }
            finally
            {
                Release(instance: sample);
            }
        }

        throw new InvalidDataException(
            message: "Too many consecutive source-reader format notifications without a sample.");
    }

    private static bool TryGetAperture(
        nint type,
        Guid key,
        out (int X, int Y, int Width, int Height) area)
    {
        // MFVideoArea: two MFOffset pairs (WORD fraction, SHORT value), then SIZE.
        var data = stackalloc byte[16];
        var length = 0U;

        var get = (delegate* unmanaged[Stdcall]<nint, Guid*, byte*, uint, uint*, int>)Slot(
            instance: type,
            index: 15);

        var resultCode = get(
            type,
            &key,
            data,
            16,
            &length);

        if (resultCode == unchecked((int)0xC00D36E6))
        {
            area = default((int X, int Y, int Width, int Height));

            return false;
        }

        Check(
            resultCode: resultCode,
            operation: "GetBlob(display aperture)");

        if (length != 16)
        {
            throw new InvalidDataException(message: "Unexpected MFVideoArea size.");
        }

        var bytes = new ReadOnlySpan<byte>(
            pointer: data,
            length: 16);

        if (BinaryPrimitives.ReadUInt16LittleEndian(source: bytes) != 0
            || BinaryPrimitives.ReadUInt16LittleEndian(source: bytes[4..]) != 0)
        {
            throw new InvalidDataException(message: "Fractional NV12 display apertures are not supported.");
        }

        area = (BinaryPrimitives.ReadInt16LittleEndian(source: bytes[2..]),
            BinaryPrimitives.ReadInt16LittleEndian(source: bytes[6..]),
            BinaryPrimitives.ReadInt32LittleEndian(source: bytes[8..]),
            BinaryPrimitives.ReadInt32LittleEndian(source: bytes[12..]));

        return true;
    }

    private static void CopyVisibleFrame(
        ReadOnlySpan<byte> source,
        MediaFoundationDecoderVideoLayout layout,
        Span<byte> destination)
    {
        // The validated layout is even in both axes, preserving NV12 chroma pairs.
        var sourceChroma = checked(layout.CodedWidth * layout.CodedHeight);
        var destinationChroma = checked(layout.Width * layout.Height);

        for (var row = 0; row < layout.Height; row++)
        {
            var offset = checked((layout.Y + row) * layout.CodedWidth + layout.X);

            source
                .Slice(
                    start: offset,
                    length: layout.Width)
                .CopyTo(
                    destination: destination.Slice(
                        start: row * layout.Width,
                        length: layout.Width));
        }

        for (var row = 0; row < layout.Height / 2; row++)
        {
            var offset = checked(sourceChroma + (layout.Y / 2 + row) * layout.CodedWidth + layout.X);

            source
                .Slice(
                    start: offset,
                    length: layout.Width)
                .CopyTo(
                    destination: destination.Slice(
                        start: destinationChroma + row * layout.Width,
                        length: layout.Width));
        }
    }

    private static nint ContiguousBuffer(
        nint sample)
    {
        var buffer = nint.Zero;

        var convert = (delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(
            instance: sample,
            index: 41);

        Check(
            resultCode: convert(
                sample,
                &buffer),
            operation: "ConvertToContiguousBuffer");

        return buffer;
    }

    private static void CopyFrame(
        nint sample,
        byte[] destination)
    {
        var buffer = ContiguousBuffer(sample: sample);
        var plane = nint.Zero;

        try
        {
            var iid = Buffer2D;

            var query = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(
                instance: buffer,
                index: 0);

            var resultCode = query(
                buffer,
                &iid,
                &plane);

            if (resultCode >= 0)
            {
                var length = 0U;

                var get = (delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(
                    instance: plane,
                    index: 7);

                Check(
                    resultCode: get(
                        plane,
                        &length),
                    operation: "GetContiguousLength");

                if (length != destination.Length)
                {
                    throw new InvalidDataException(
                        message:
                        $"Unexpected contiguous NV12 extent: expected {destination.Length}, received {length}.");
                }

                var copy = (delegate* unmanaged[Stdcall]<nint, byte*, uint, int>)Slot(
                    instance: plane,
                    index: 8);

                fixed (byte* target = destination)
                {
                    Check(
                        resultCode: copy(
                            plane,
                            target,
                            length),
                        operation: "ContiguousCopyTo");
                }
            }
            else
            {
                if (resultCode != unchecked((int)0x80004002))
                {
                    Check(
                        resultCode: resultCode,
                        operation: "QueryInterface(IMF2DBuffer)");
                }

                var data = Lock(
                    buffer: buffer,
                    length: out var length);

                try
                {
                    if (length != destination.Length)
                    {
                        throw new InvalidDataException(
                            message:
                            $"Unexpected linear NV12 extent: expected {destination.Length}, received {length}.");
                    }

                    new ReadOnlySpan<byte>(
                        pointer: data,
                        length: length).CopyTo(destination: destination);
                }
                finally
                {
                    Unlock(buffer: buffer);
                }
            }
        }
        finally
        {
            Release(instance: plane);

            Release(instance: buffer);
        }
    }

    private static void CopyAudio(
        nint sample,
        MemoryStream output)
    {
        var buffer = ContiguousBuffer(sample: sample);

        try
        {
            var data = Lock(
                buffer: buffer,
                length: out var length);

            try
            {
                if (length == 0 || length % 4 != 0 || output.Length + length > MaxAudioBytes)
                {
                    throw new InvalidDataException(message: "PCM payload exceeds its bounds or is misaligned.");
                }

                output.Write(
                    buffer: new ReadOnlySpan<byte>(
                        pointer: data,
                        length: length));
            }
            finally
            {
                Unlock(buffer: buffer);
            }
        }
        finally
        {
            Release(instance: buffer);
        }
    }

    private static byte* Lock(
        nint buffer,
        out int length)
    {
        var data = (byte*)null;
        var maximum = 0U;
        var current = 0U;

        var call = (delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, int>)Slot(
            instance: buffer,
            index: 3);

        Check(
            resultCode: call(
                buffer,
                &data,
                &maximum,
                &current),
            operation: "IMFMediaBuffer.Lock");

        if (data == null || current > maximum || current > int.MaxValue)
        {
            Unlock(buffer: buffer);

            throw new InvalidDataException(message: "Invalid native media buffer extent.");
        }

        length = (int)current;

        return data;
    }

    private static void Unlock(
        nint buffer)
    {
        var call = (delegate* unmanaged[Stdcall]<nint, int>)Slot(
            instance: buffer,
            index: 4);

        Check(
            resultCode: call(buffer),
            operation: "IMFMediaBuffer.Unlock");
    }

    private static uint GetUInt32(
        nint type,
        Guid key)
    {
        var value = 0U;

        var get = (delegate* unmanaged[Stdcall]<nint, Guid*, uint*, int>)Slot(
            instance: type,
            index: 7);

        Check(
            resultCode: get(
                type,
                &key,
                &value),
            operation: "GetUINT32");

        return value;
    }

    private static ulong GetUInt64(
        nint type,
        Guid key)
    {
        var value = 0UL;

        var get = (delegate* unmanaged[Stdcall]<nint, Guid*, ulong*, int>)Slot(
            instance: type,
            index: 8);

        Check(
            resultCode: get(
                type,
                &key,
                &value),
            operation: "GetUINT64");

        return value;
    }

    private static void RequireGuid(
        nint type,
        Guid key,
        Guid expected)
    {
        var value = Guid.Empty;

        var get = (delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Slot(
            instance: type,
            index: 10);

        Check(
            resultCode: get(
                type,
                &key,
                &value),
            operation: "GetGUID");

        if (value != expected)
        {
            throw new InvalidDataException(message: "Unexpected negotiated media format.");
        }
    }

    private static void SetGuid(
        nint type,
        Guid key,
        Guid value)
    {
        var set = (delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Slot(
            instance: type,
            index: 24);

        Check(
            resultCode: set(
                type,
                &key,
                &value),
            operation: "SetGUID");
    }

    private static void SetUInt32(
        nint type,
        Guid key,
        uint value)
    {
        var set = (delegate* unmanaged[Stdcall]<nint, Guid*, uint, int>)Slot(
            instance: type,
            index: 21);

        Check(
            resultCode: set(
                type,
                &key,
                value),
            operation: "SetUINT32");
    }

    private static nint Slot(
        nint instance,
        int index)
    {
        if (instance == 0)
        {
            throw new InvalidOperationException(message: "Media Foundation returned a null interface.");
        }

        return (*(nint**)instance)[index];
    }

    private static void Release(
        nint instance)
    {
        if (instance != 0)
        {
            var release = (delegate* unmanaged[Stdcall]<nint, uint>)Slot(
                instance: instance,
                index: 2);

            _ = release(instance);
        }
    }

    private static void Check(
        int resultCode,
        string operation)
    {
        if (resultCode < 0)
        {
            throw new InvalidOperationException(message: $"{operation} failed: 0x{resultCode:X8}.");
        }
    }

    [LibraryImport(libraryName: "ole32.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int CoInitializeEx(
        nint reserved,
        uint mode);

    [LibraryImport(libraryName: "ole32.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial void CoUninitialize();

    [LibraryImport(libraryName: "mfplat.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int MFStartup(
        uint version,
        uint flags);

    [LibraryImport(libraryName: "mfplat.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int MFShutdown();

    [LibraryImport(
         libraryName: "mfplat.dll",
         StringMarshalling = StringMarshalling.Utf16), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int MfCreateFile(
        uint access,
        uint openMode,
        uint flags,
        string path,
        out nint stream);

    [LibraryImport(libraryName: "mfplat.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int MfCreateMediaType(
        out nint type);

    [LibraryImport(libraryName: "mfreadwrite.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int MfCreateSourceReaderFromByteStream(
        nint stream,
        nint attributes,
        out nint reader);
}
