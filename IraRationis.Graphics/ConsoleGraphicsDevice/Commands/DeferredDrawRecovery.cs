// /*
//  * @file DeferredDrawRecovery.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Commands\DeferredDrawRecovery.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Diagnostics.CodeAnalysis;
using IraRationis.Graphics.Commands;
using IraRationis.Graphics.Commands.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static partial class ConsoleGraphicsDevice
{
    private const int DeferredDrawSkippedPreparation = 3;

    private const int DeferredDrawSkippedCompletion = 4;

    private static long _exploratoryTextureBackingReports;

    [DoesNotReturn]
    private static void RefuseDeferredDraw(
        string reason)
    {
        if (!AllowIncompleteOperations)
        {
            Environment.FailFast(message: $"[graphics] {reason}");
        }

        throw new DeferredDrawRefusal(reason: reason);
    }

    private static void RefuseUnavailableProducer(
        string family,
        string reason)
    {
        if (!TryOmitUnavailableProducer(
                family: family,
                reason: reason))
        {
            Environment.FailFast(message: $"[graphics] {reason}");
        }
    }

    private static bool TryOmitUnavailableProducer(
        string family,
        string reason)
    {
        if (!AllowIncompleteOperations)
        {
            return false;
        }

        var count = IncompleteOperations.AddOrUpdate(
            key: family,
            addValue: 1,
            updateValueFactory: static (_, previous) => previous + 1);

        if (count <= 4 || (count & (count - 1)) == 0)
        {
            Console.Error.WriteLine(
                value:
                $"[graphics] IRX-EXPLORATION {family} #{count} omitted before execution: {reason}. Output NOT produced.");
        }

        return true;
    }

    private static bool HasDeferredDraw(
        in MemoryBoundary boundary)
    {
        return boundary.Draw.HasValue
            || boundary.Rectangle.HasValue
            || boundary.Textured.HasValue
            || boundary.PlanarColor.HasValue
            || boundary.IndexedUi.HasValue;
    }

    private static bool IsIsolatedDeferredDraw(
        in MemoryBoundary boundary)
    {
        var count = (boundary.Draw.HasValue
                ? 1
                : 0)
            + (boundary.Rectangle.HasValue
                ? 1
                : 0)
            + (boundary.Textured.HasValue
                ? 1
                : 0)
            + (boundary.PlanarColor.HasValue
                ? 1
                : 0)
            + (boundary.IndexedUi.HasValue
                ? 1
                : 0);

        return count == 1
            && !boundary.Write.HasValue
            && !boundary.Wait.HasValue
            && !boundary.Copy.HasValue
            && boundary.Compute is null
            && boundary.EntityMaskInput is null
            && boundary.MeshPreparation is null
            && !boundary.MeshComplete;
    }

    private static bool IsDeferredDrawCompletion(
        in MemoryBoundary boundary)
    {
        return boundary.Draw is { Complete: true }
            || boundary.Rectangle is { Complete: true }
            || boundary.Textured is { Complete: true }
            || boundary.PlanarColor is { Complete: true }
            || boundary.IndexedUi is { Complete: true };
    }

    private static object DeferredDrawIdentity(
        in MemoryBoundary boundary)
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

        throw new InvalidOperationException(message: "Missing deferred draw identity.");
    }

    private static ref int DeferredDrawPhase(
        in MemoryBoundary boundary)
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

        throw new InvalidOperationException(message: "Missing deferred draw phase.");
    }

    private static bool IsMatchingDeferredDrawPair(
        in MemoryBoundary preparation,
        in MemoryBoundary completion)
    {
        return IsIsolatedDeferredDraw(boundary: preparation)
            && IsIsolatedDeferredDraw(boundary: completion)
            && !IsDeferredDrawCompletion(boundary: preparation)
            && IsDeferredDrawCompletion(boundary: completion)
            && ReferenceEquals(
                objA: DeferredDrawIdentity(boundary: preparation),
                objB: DeferredDrawIdentity(boundary: completion));
    }

    private static bool IsSkippedDeferredDrawCompletion(
        in MemoryBoundary boundary)
    {
        return IsDeferredDrawCompletion(boundary: boundary)
            && Volatile.Read(location: ref DeferredDrawPhase(boundary: boundary)) == DeferredDrawSkippedPreparation;
    }

    private static bool TryMarkDeferredDrawSkipped(
        in MemoryBoundary boundary)
    {
        return IsIsolatedDeferredDraw(boundary: boundary)
            && !IsDeferredDrawCompletion(boundary: boundary)
            && Interlocked.CompareExchange(
                location1: ref DeferredDrawPhase(boundary: boundary),
                value: DeferredDrawSkippedPreparation,
                comparand: 1)
            == 1;
    }

    private static void MarkDeferredDrawPreparationOmitted(
        ref int phase)
    {
        if (!AllowIncompleteOperations
            || Interlocked.CompareExchange(
                location1: ref phase,
                value: DeferredDrawSkippedPreparation,
                comparand: 1)
            != 1)
        {
            Environment.FailFast(message: "[graphics] Cannot omit a draw outside its preparation phase.");
        }
    }

    private static bool CompleteSkippedDeferredDraw(
        ref int phase)
    {
        return Interlocked.CompareExchange(
                location1: ref phase,
                value: DeferredDrawSkippedCompletion,
                comparand: DeferredDrawSkippedPreparation)
            == DeferredDrawSkippedPreparation;
    }

    private static void ExecuteRecoverableDrawBoundary(
        nint queue,
        in MemoryBoundary boundary,
        OrderedTextureUploads? ordered)
    {
        if (!IsIsolatedDeferredDraw(boundary: boundary))
        {
            Environment.FailFast(message: "[graphics] Mixed deferred draw boundary is not supported.");
        }

        try
        {
            if (boundary.Draw is { } draw)
            {
                ExecuteVertexFetchDrawBoundary(
                    queue: queue,
                    boundary: draw);
            }
            else if (boundary.Rectangle is { } rectangle)
            {
                ExecuteRectangleDrawBoundary(
                    queue: queue,
                    boundary: rectangle,
                    ordered: ordered);
            }
            else if (boundary.Textured is { } textured)
            {
                ExecuteTexturedDrawBoundary(
                    queue: queue,
                    boundary: textured,
                    ordered: ordered);
            }
            else if (boundary.PlanarColor is { } planar)
            {
                ExecutePlanarColorDrawBoundary(
                    queue: queue,
                    boundary: planar,
                    ordered: ordered);
            }
            else if (boundary.IndexedUi is { } ui)
            {
                ExecuteIndexedUiBoundary(
                    queue: queue,
                    boundary: ui,
                    ordered: ordered);
            }
        }
        catch (DeferredDrawRefusal refusal)
        {
            if (!AllowIncompleteOperations || !TryMarkDeferredDrawSkipped(boundary: boundary))
            {
                Environment.FailFast(
                    message: "[graphics] Deferred draw refused outside its preparation phase.",
                    exception: refusal);
            }

            var family = boundary.IndexedUi.HasValue
                ? "IndexedUi"
                : boundary.PlanarColor.HasValue
                    ? "PlanarColor"
                    : boundary.Textured.HasValue
                        ? "TexturedDraw"
                        : boundary.Rectangle.HasValue
                            ? "RectangleDraw"
                            : "VertexFetch";

            var count = IncompleteOperations.AddOrUpdate(
                key: family,
                addValue: 1,
                updateValueFactory: static (_, previous) => previous + 1);

            if (count <= 4 || (count & (count - 1)) == 0)
            {
                Console.Error.WriteLine(
                    value:
                    $"[graphics] IRX-EXPLORATION {family} #{count} omitted: {refusal.Message}. Output NOT produced.");
            }
        }
        catch (Exception exception)
        {
            Environment.FailFast(
                message: $"[graphics] Deferred draw submission failed: {exception.Message}",
                exception: exception);
        }
    }

    // Only explicit preflight refusals may unwind to the isolated draw router.
    // Never use this for a host map/submit failure, device removal, or invalid list phase.
    private sealed class DeferredDrawRefusal(
        string reason) : Exception(message: reason)
    {
    }
}
