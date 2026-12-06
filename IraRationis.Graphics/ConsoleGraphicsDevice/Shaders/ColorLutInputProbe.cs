// /*
//  * @file ColorLutInputProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Shaders\ColorLutInputProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file        ColorLutInputProbe.cs
 * @description Verifies GPU upload and readback of a borrowed private color LUT texture.
 * @author      Damon William
 * @date        2026-11-27
 *
 * @details     The probe compares exact RGBA32_FLOAT texel bytes after a host copy.
 *
 * See the repository license and attribution notices.
 */

using System.Runtime.InteropServices;
using IraRationis.Graphics.Device.Models;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyColorLutInputUpload(
        nint queue)
    {
        const int width = 2;
        const int height = 2;
        const int bytesPerPixel = 16;

        var description = RasterTexture(
            width: width,
            height: height,
            flags: 0x300004);

        description.Format = ColorLutInputFormat;
        description.Layout = 0x102;

        if (!TryPlanTextureTexture(
                description: description,
                plan: out var plan)
            || plan is null)
        {
            throw new InvalidOperationException(message: "Color LUT input probe could not plan the tiled texture.");
        }

        ReadOnlySpan<float> texels = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16];

        var expected = MemoryMarshal.AsBytes(span: texels);

        // The production writable-address history is deliberately conservative and
        // survives the release of earlier fixtures. A reused heap address is not
        // suitable for this positive CPU-backing test. Keep rejected allocations
        // alive while finding a clean address; do not erase the history or bypass it.
        const int maximumFixtureAttempts = 64;
        var rejectedBackings = new List<nint>(capacity: maximumFixtureAttempts);
        nint backingResource = 0;
        nint guest = 0;
        nint readback = 0;

        try
        {
            if (!ResourceFootprint(
                    description: description,
                    info: out var extent))
            {
                throw new InvalidOperationException(message: "Color LUT fixture footprint unavailable.");
            }

            for (var attempt = 0; attempt < maximumFixtureAttempts; attempt++)
            {
                backingResource = CreateTransferProbeResource(description: description);
                var candidate = ((ResourceObject*)backingResource)->Address;
                string? rejection;

                lock (GpuWritableBackingGate)
                {
                    rejection = GetColorLutBackingRejection(
                        address: candidate,
                        bytes: extent.Size);
                }

                if (rejection == null)
                {
                    break;
                }

                if (rejection != "backing overlaps a GPU-writable allocation")
                {
                    throw new InvalidOperationException(message: $"Color LUT fixture backing refused: {rejection}.");
                }

                rejectedBackings.Add(item: backingResource);
                backingResource = 0;
            }

            if (backingResource == 0)
            {
                throw new InvalidOperationException(
                    message: $"Color LUT fixture: all {maximumFixtureAttempts} "
                    + "candidate addresses overlap the conservative GPU-writable history.");
            }

            if (rejectedBackings.Count != 0)
            {
                Console.WriteLine(
                    value: $"[graphics-probe] Color LUT fixture avoided {rejectedBackings.Count} "
                    + "previously GPU-writable backing ranges; production policy unchanged.");
            }

            var iid = ResourceId;
            var address = ((ResourceObject*)backingResource)->Address;

            var properties = new GraphicsHeapProperties { Kind = 1, CreationNodes = 1, VisibleNodes = 1 };

            CheckHostResult(
                resultCode: NewResource(
                    description: description,
                    properties: properties,
                    flags: 0,
                    address: address,
                    heap: 0,
                    owned: 0,
                    iid: &iid,
                    output: &guest),
                operation: "borrowed color LUT input resource");

            var resource = (ResourceObject*)guest;

            var source = new TextureSource(
                Handle: 0,
                Token: 0,
                Kind: 18,
                Resource: guest,
                Generation: resource->Generation,
                Description: null);

            if (!TryGetTextureView(
                    source: source,
                    viewFormat: out var inputFormat))
            {
                throw new InvalidOperationException(
                    message: "Color LUT input probe rejected the default texture view.");
            }

            var inputRejection = GetColorLutCpuInputRejection(
                input: source,
                viewFormat: inputFormat);

            if (inputRejection != null)
            {
                throw new InvalidOperationException(
                    message: $"Color LUT input probe refused the positive RGBA32_FLOAT "
                    + $"fixture: format={inputFormat}; address=0x{address:X}; reason={inputRejection}.");
            }

            if (IsCpuBackedColorLutInput(
                    input: source,
                    viewFormat: 28))
            {
                throw new InvalidOperationException(message: "Color LUT input probe incorrectly admitted RGBA8_UNORM.");
            }

            var plane = plan.Layout.Planes[0];
            var mip = plane.Mips[0];
            var patterns = plane.Patterns();

            var backing = new Span<byte>(
                pointer: (void*)(nuint)address,
                length: checked((int)plan.Layout.Size));

            for (var row = 0; row < height; row++)
            {
                for (var column = 0; column < width; column++)
                {
                    var tiledX = (uint)column + mip.TailX;
                    var tiledY = (uint)row + mip.TailY;

                    var tile = (ulong)(tiledY / plane.TileHeight) * (mip.Pitch / plane.TileWidth)
                        + tiledX / plane.TileWidth;

                    var withinTile = patterns[0][tiledX % plane.TileWidth]
                        | patterns[1][tiledY % plane.TileHeight]
                        | patterns[2][0];

                    var offset = checked((int)(plane.Offset + mip.Offset + tile * plane.Alignment + withinTile));

                    expected
                        .Slice(
                            start: (row * width + column) * bytesPerPixel,
                            length: bytesPerPixel)
                        .CopyTo(destination: backing[offset..]);
                }
            }

            CheckHostResult(
                resultCode: MaterializeHostResource(
                    value: guest,
                    host: out var texture),
                operation: "color LUT input texture");

            RequireHostObject(
                value: texture,
                name: "color LUT input texture");

            if (!UploadTextureTexture(
                    queue: queue,
                    guest: guest,
                    host: texture,
                    failure: out var _,
                    allowUnorderedAccess: true))
            {
                throw new InvalidOperationException(message: "Color LUT input probe upload failed.");
            }

            CheckHostResult(
                resultCode: CreateHostResource(
                    description: HostBufferDescription(bytes: plan.Bytes),
                    heapKind: 3,
                    state: CopyDestination,
                    output: &readback),
                operation: "color LUT input readback");

            RequireHostObject(
                value: readback,
                name: "color LUT input readback");

            using var copy = AcquireUtilityContext(
                uploadBytes: 0,
                descriptorCount: 0);

            TransitionHostResource(
                list: copy.List,
                resource: texture,
                before: 0,
                after: CopySource);

            var footprint = new HostTextureTransferFootprint(
                Subresource: 0,
                Format: ColorLutInputFormat,
                Width: width,
                Height: height,
                RowPitch: plan.Pitches[0],
                Offset: 0);

            RecordHostTextureTransfer(
                list: copy.List,
                texture: texture,
                buffer: readback,
                bufferBytes: plan.Bytes,
                footprint: footprint,
                upload: false);

            TransitionHostResource(
                list: copy.List,
                resource: texture,
                before: CopySource,
                after: 0);

            copy.SubmitAndWait(queue: queue);

            var pixels = ReadRasterPixels(
                readback: readback,
                width: width,
                height: height,
                pitch: checked((int)plan.Pitches[0]),
                bytesPerPixel: bytesPerPixel);

            if (!pixels
                    .AsSpan()
                    .SequenceEqual(other: expected))
            {
                throw new InvalidOperationException(
                    message: "Color LUT input probe readback differs from the authored texels.");
            }

            Console.WriteLine(value: "[graphics-probe] Borrowed private color LUT input GPU readback passed.");
        }
        finally
        {
            ReleaseHostObject(value: readback);
            ReleaseProbe(value: ref guest);
            ReleaseProbe(value: ref backingResource);

            foreach (var rejected in rejectedBackings)
            {
                var resource = rejected;
                ReleaseProbe(value: ref resource);
            }
        }
    }
}
