// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics.CodeAnalysis;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int DeferredDrawSkippedPreparation = 3;
    private const int DeferredDrawSkippedCompletion = 4;
    private static long _exploratoryTextureBackingReports;

    // Only explicit preflight refusals may unwind to the isolated draw router.
    // Never use this for a host map/submit failure, device removal, or invalid list phase.
    private sealed class DeferredDrawRefusal(string reason) : Exception(reason)
    {
    }

    [DoesNotReturn]
    private static void RefuseDeferredDraw(string reason)
    {
        if (!AllowIncompleteOperations)
        {
            Environment.FailFast($"[graphics] {reason}");
        }

        throw new DeferredDrawRefusal(reason);
    }

    private static void RefuseUnavailableProducer(string family, string reason)
    {
        if (!TryOmitUnavailableProducer(family, reason))
        {
            Environment.FailFast($"[graphics] {reason}");
        }
    }

    private static bool TryOmitUnavailableProducer(string family, string reason)
    {
        if (!AllowIncompleteOperations)
        {
            return false;
        }

        var count = IncompleteOperations.AddOrUpdate(family, 1, static (_, previous) => previous + 1);
        if (count <= 4 || (count & (count - 1)) == 0)
        {
            Console.Error.WriteLine($"[graphics] IRX-EXPLORATION {family} #{count} omitted before execution: {reason}. Output NOT produced.");
        }
        return true;
    }

    private static bool HasDeferredDraw(in MemoryBoundary boundary)
    {
        return boundary.Draw.HasValue || boundary.Rectangle.HasValue || boundary.Textured.HasValue ||
               boundary.PlanarColor.HasValue || boundary.IndexedUi.HasValue;
    }

    private static bool IsIsolatedDeferredDraw(in MemoryBoundary boundary)
    {
        var count = (boundary.Draw.HasValue ? 1 : 0) + (boundary.Rectangle.HasValue ? 1 : 0) +
                    (boundary.Textured.HasValue ? 1 : 0) + (boundary.PlanarColor.HasValue ? 1 : 0) +
                    (boundary.IndexedUi.HasValue ? 1 : 0);
        return count == 1 && !boundary.Write.HasValue && !boundary.Wait.HasValue &&
               !boundary.Copy.HasValue && boundary.Compute is null && boundary.EntityMaskInput is null &&
               boundary.MeshPreparation is null && !boundary.MeshComplete;
    }

    private static bool IsDeferredDrawCompletion(in MemoryBoundary boundary)
    {
        return boundary.Draw is { Complete: true } || boundary.Rectangle is { Complete: true } ||
               boundary.Textured is { Complete: true } || boundary.PlanarColor is { Complete: true } ||
               boundary.IndexedUi is { Complete: true };
    }

    private static object DeferredDrawIdentity(in MemoryBoundary boundary)
    {
        if (boundary.Draw is { } draw)
        {
            return draw.Upload;
        }
        if (boundary.Rectangle is { } rectangle)
        {
            return rectangle.Upload;
        }
        if (boundary.Textured is { } textured)
        {
            return textured.Upload;
        }
        if (boundary.PlanarColor is { } planar)
        {
            return planar.Upload;
        }
        if (boundary.IndexedUi is { } ui)
        {
            return ui.Upload;
        }
        throw new InvalidOperationException("Missing deferred draw identity.");
    }

    private static ref int DeferredDrawPhase(in MemoryBoundary boundary)
    {
        if (boundary.Draw is { } draw)
        {
            return ref draw.Upload.Phase;
        }
        if (boundary.Rectangle is { } rectangle)
        {
            return ref rectangle.Upload.Phase;
        }
        if (boundary.Textured is { } textured)
        {
            return ref textured.Upload.Phase;
        }
        if (boundary.PlanarColor is { } planar)
        {
            return ref planar.Upload.Phase;
        }
        if (boundary.IndexedUi is { } ui)
        {
            return ref ui.Upload.Phase;
        }
        throw new InvalidOperationException("Missing deferred draw phase.");
    }

    private static bool IsMatchingDeferredDrawPair(in MemoryBoundary preparation, in MemoryBoundary completion)
    {
        return IsIsolatedDeferredDraw(preparation) && IsIsolatedDeferredDraw(completion) &&
               !IsDeferredDrawCompletion(preparation) && IsDeferredDrawCompletion(completion) &&
               ReferenceEquals(DeferredDrawIdentity(preparation), DeferredDrawIdentity(completion));
    }

    private static bool IsSkippedDeferredDrawCompletion(in MemoryBoundary boundary)
    {
        return IsDeferredDrawCompletion(boundary) &&
               Volatile.Read(ref DeferredDrawPhase(boundary)) == DeferredDrawSkippedPreparation;
    }

    private static bool TryMarkDeferredDrawSkipped(in MemoryBoundary boundary)
    {
        return IsIsolatedDeferredDraw(boundary) && !IsDeferredDrawCompletion(boundary) &&
               Interlocked.CompareExchange(ref DeferredDrawPhase(boundary), DeferredDrawSkippedPreparation, 1) == 1;
    }

    private static void MarkDeferredDrawPreparationOmitted(ref int phase)
    {
        if (!AllowIncompleteOperations ||
            Interlocked.CompareExchange(ref phase, DeferredDrawSkippedPreparation, 1) != 1)
        {
            Environment.FailFast("[graphics] Cannot omit a draw outside its preparation phase.");
        }
    }

    private static bool CompleteSkippedDeferredDraw(ref int phase)
    {
        return Interlocked.CompareExchange(ref phase, DeferredDrawSkippedCompletion,
            DeferredDrawSkippedPreparation) == DeferredDrawSkippedPreparation;
    }

    private static void ExecuteRecoverableDrawBoundary(nint queue, in MemoryBoundary boundary,
        OrderedTextureUploads? ordered)
    {
        if (!IsIsolatedDeferredDraw(boundary))
        {
            Environment.FailFast("[graphics] Mixed deferred draw boundary is not supported.");
        }

        try
        {
            if (boundary.Draw is { } draw)
            {
                ExecuteVertexFetchDrawBoundary(queue, draw);
            }
            else if (boundary.Rectangle is { } rectangle)
            {
                ExecuteRectangleDrawBoundary(queue, rectangle, ordered);
            }
            else if (boundary.Textured is { } textured)
            {
                ExecuteTexturedDrawBoundary(queue, textured, ordered);
            }
            else if (boundary.PlanarColor is { } planar)
            {
                ExecutePlanarColorDrawBoundary(queue, planar, ordered);
            }
            else if (boundary.IndexedUi is { } ui)
            {
                ExecuteIndexedUiBoundary(queue, ui, ordered);
            }
        }
        catch (DeferredDrawRefusal refusal)
        {
            if (!AllowIncompleteOperations || !TryMarkDeferredDrawSkipped(boundary))
            {
                Environment.FailFast("[graphics] Deferred draw refused outside its preparation phase.", refusal);
            }

            var family = boundary.IndexedUi.HasValue ? "IndexedUi" : boundary.PlanarColor.HasValue ? "PlanarColor" :
                boundary.Textured.HasValue ? "TexturedDraw" : boundary.Rectangle.HasValue ? "RectangleDraw" : "VertexFetch";
            var count = IncompleteOperations.AddOrUpdate(family, 1, static (_, previous) => previous + 1);
            if (count <= 4 || (count & (count - 1)) == 0)
            {
                Console.Error.WriteLine($"[graphics] IRX-EXPLORATION {family} #{count} omitted: {refusal.Message}. Output NOT produced.");
            }
        }
        catch (Exception exception)
        {
            Environment.FailFast($"[graphics] Deferred draw submission failed: {exception.Message}", exception);
        }
    }
}
