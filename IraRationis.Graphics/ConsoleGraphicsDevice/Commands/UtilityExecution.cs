// SPDX-License-Identifier: GPL-3.0-or-later

using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Diagnostics.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int MaximumIdleUtilityContexts = 8;
    private const ulong MaximumIdleUtilityBytes = 64UL << 20;
    private static readonly bool UtilityPoolingEnabled =
        Environment.GetEnvironmentVariable("IRX_RUNTIME_UTILITY_POOL") != "0";
    private static readonly bool EnableOrderedTextureUploads =
        Environment.GetEnvironmentVariable("IRX_ORDERED_TEXTURE_UPLOADS") == "1";
    private static readonly bool EnableBatchedTextureUploads =
        Environment.GetEnvironmentVariable("IRX_BATCH_TEXTURE_UPLOADS") == "1";
    private static readonly bool EnableOrderedLutDispatch =
        Environment.GetEnvironmentVariable("IRX_ORDERED_LUT_DISPATCH") == "1";
    private static long _lutSegmentFencesReused;
    private static long _lutFallbackFences;
    private static long _orderedTextureUploads;
    private static long _textureUploadSubmitsSaved;
    private static readonly Lock UtilityPoolGate = new();
    private static readonly List<UtilityContext> IdleUtilityContexts = new();
    private static ulong _idleUtilityBytes;
    internal static long UtilityCreated, UtilityReused, UtilityUploadBytes, UtilityUploadSkipped;

    internal static void RecordTextureUploadSubmitsSaved(int saved)
    {
        if (saved > 0)
        {
            Interlocked.Add(ref _textureUploadSubmitsSaved, saved);
        }
    }

    internal static void ReportOrderedTextureUploads(int count)
    {
        var total = Interlocked.Add(ref _orderedTextureUploads, count);

        if (total <= 8 || (total & (total - 1)) == 0 || total % 256 < count)
        {
            Console.Error.WriteLine($"[graphics] IRX-R76-ORDERED-UPLOAD: completed={total}; lastBatch={count}.");
        }
    }

    internal static void ReportOrderedLutDispatch(string completionMessage, bool reusedSegmentFence)
    {
        if (reusedSegmentFence)
        {
            Interlocked.Increment(ref _lutSegmentFencesReused);
        }
        else
        {
            Interlocked.Increment(ref _lutFallbackFences);
        }

        TraceGraphicsSuccess(completionMessage);
    }

    private static bool SubmitLutDispatch(nint queue, OrderedTextureUploads? ordered, UtilityContext utility,
        string completionMessage)
    {
        if (ordered is null)
        {
            utility.SubmitAndWait(queue);

            return false;
        }

        ordered.SubmitLutDispatch(utility, completionMessage);

        return true;
    }

    // Only completed DIRECT utility work is pooled. Never use this for a guest-owned
    // allocator, a deferred command list, or a resource with unproven GPU completion.
    internal static UtilityContext AcquireUtilityContext(ulong uploadBytes, uint descriptorCount,
        bool versioned = false)
    {
        if (_host == null || descriptorCount > 64 || uploadBytes > MaximumHostResourceBytes ||
            (versioned && (uploadBytes == 0 || uploadBytes > 16UL * 1024 * 1024)))
        {
            throw new ArgumentOutOfRangeException(nameof(uploadBytes), "Invalid utility context request.");
        }

        var device = (nint)_host;
        var owner = Environment.CurrentManagedThreadId;
        UtilityContext? context = null;

        lock (UtilityPoolGate)
        {
            for (var index = IdleUtilityContexts.Count - 1; index >= 0; index--)
            {
                var candidate = IdleUtilityContexts[index];

                if (candidate.Device != device || candidate.UploadBytes != uploadBytes ||
                    candidate.DescriptorCount != descriptorCount || candidate.Versioned != versioned ||
                    (versioned && candidate.Owner != owner))
                {
                    continue;
                }

                IdleUtilityContexts.RemoveAt(index);

                _idleUtilityBytes -= candidate.UploadBytes;

                context = candidate;

                break;
            }
        }

        if (context is null)
        {
            using var allocationTiming = BeginTiming(GraphicsStage.AllocateUtilityContext);

            context = new UtilityContext(device, uploadBytes, descriptorCount, versioned);

            Interlocked.Increment(ref UtilityCreated);
        }
        else
        {
            try
            {
                context.Reset();
            }
            catch
            {
                context.Destroy();

                throw;
            }

            Interlocked.Increment(ref UtilityReused);
        }

        return context;
    }

    internal static void ReturnUtilityContext(UtilityContext context)
    {
        UtilityContext? oldest = null;
        var retained = false;

        lock (UtilityPoolGate)
        {
            if (UtilityPoolingEnabled && context.Device == (nint)_host
                                      && context.UploadBytes <= MaximumIdleUtilityBytes)
            {
                if (!HasRoomForUtilityContext(context.UploadBytes) && IdleUtilityContexts.Count != 0 &&
                    context.UploadBytes <= MaximumIdleUtilityBytes - _idleUtilityBytes
                    + IdleUtilityContexts[0].UploadBytes)
                {
                    oldest = IdleUtilityContexts[0];
                    IdleUtilityContexts.RemoveAt(0);
                    _idleUtilityBytes -= oldest.UploadBytes;
                }

                if (HasRoomForUtilityContext(context.UploadBytes))
                {
                    IdleUtilityContexts.Add(context);
                    _idleUtilityBytes += context.UploadBytes;
                    retained = true;
                }
            }
        }

        oldest?.Destroy();

        if (!retained)
        {
            context.Destroy();
        }
    }

    private static bool HasRoomForUtilityContext(ulong uploadBytes)
    {
        return IdleUtilityContexts.Count < MaximumIdleUtilityContexts &&
               uploadBytes <= MaximumIdleUtilityBytes - _idleUtilityBytes;
    }

    private static void ReportUtilityExecution()
    {
        TraceGraphicsSuccess($"[graphics] IRX-R53-UTILITY: created={Interlocked.Read(ref UtilityCreated)}; " +
                             $"reused={Interlocked.Read(ref UtilityReused)}; " +
                             $"versionedUploadBytes={Interlocked.Read(ref UtilityUploadBytes)}; " +
                             $"unchangedUploads={Interlocked.Read(ref UtilityUploadSkipped)}.");
    }
}
