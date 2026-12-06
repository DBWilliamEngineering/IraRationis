// /*
//  * @file IndexedUiSourceTrace.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Textures\IndexedUiSourceTrace.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures.Models;
using IraRationis.Shaders.Raster;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int MaximumIndexedUiSourceReports = 24;

    private static readonly bool IndexedUiSourceTraceEnabled =
        Environment.GetEnvironmentVariable(variable: "IRX_INDEXED_UI_SOURCE_TRACE") == "1";

    private static readonly Lock IndexedUiSourceTraceGate = new();

    private static readonly Dictionary<(IndexedUiVariant Variant, uint TargetFormat, int Slot),
        HashSet<(ulong Token, long ResourceIdentity, nint Writer)>> ReportedIndexedUiSources = new();

    private static void TraceIndexedUiSources(
        nint queue,
        IndexedUiUpload upload)
    {
        if (!IndexedUiSourceTraceEnabled)
        {
            return;
        }

        for (var slot = 0; slot < upload.Textures.Length; slot++)
        {
            var source = upload.Textures[slot].Source;
            var resource = (ResourceObject*)source.Resource;
            var writer = GetResourceWriterQueue(resource: source.Resource);
            var group = (upload.Variant, upload.ColorFormat, slot);

            var identity = source.Kind == 70
                ? (long)resource->Address
                : source.Generation;

            lock (IndexedUiSourceTraceGate)
            {
                if (!ReportedIndexedUiSources.TryGetValue(
                        key: group,
                        value: out var reported))
                {
                    reported = new HashSet<(ulong Token, long ResourceIdentity, nint Writer)>();

                    ReportedIndexedUiSources.Add(
                        key: group,
                        value: reported);
                }

                if (reported.Count >= MaximumIndexedUiSourceReports
                    || !reported.Add(item: (source.Token, identity, writer)))
                {
                    continue;
                }
            }

            var description = resource->Description;
            var view = source.Description;

            var viewFormat = view is null
                ? description.Format
                : ReadDescriptorUInt32(
                    bytes: view,
                    offset: 0);

            var viewDimension = view is null
                ? 4U
                : ReadDescriptorUInt32(
                    bytes: view,
                    offset: 4);

            var mapping = view is null
                ? 5768U
                : ReadDescriptorUInt32(
                    bytes: view,
                    offset: 8);

            var firstMip = view is null
                ? 0U
                : ReadDescriptorUInt32(
                    bytes: view,
                    offset: 16);

            var mips = view is null
                ? description.MipLevels
                : ReadDescriptorUInt32(
                    bytes: view,
                    offset: 20);

            var firstSlice = viewDimension == 5 && view is not null
                ? ReadDescriptorUInt32(
                    bytes: view,
                    offset: 24)
                : 0U;

            var slices = viewDimension == 5 && view is not null
                ? ReadDescriptorUInt32(
                    bytes: view,
                    offset: 28)
                : 1U;

            var writerStatus = writer == 0
                ? "untracked"
                : writer == queue
                    ? "same-queue"
                    : "other-queue";

            Console.Error.WriteLine(
                value:
                $"[graphics] Indexed UI source: presents={Interlocked.Read(location: ref _presentSuccesses)}; variant={upload.Variant}; "
                + $"targetFormat={upload.ColorFormat}; slot={slot}; descriptor={source.Token}; descriptorKind={source.Kind}; "
                + $"address=0x{resource->Address:X}; extent={description.Width}x{description.Height}x{description.DepthOrArraySize}; "
                + $"storageFormat={description.Format}; viewFormat={viewFormat}; viewDimension={viewDimension}; mapping=0x{mapping:X}; "
                + $"layout=0x{description.Layout:X}; firstMip={firstMip}; viewMips={mips}; firstSlice={firstSlice}; viewSlices={slices}; "
                + $"gpuWriter={writerStatus}.");
        }
    }
}
