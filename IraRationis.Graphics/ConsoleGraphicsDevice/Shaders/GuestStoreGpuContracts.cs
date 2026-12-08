using IraRationis.Shaders.Compute.Models;
using IraRationis.Shaders.Native.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyGuestStoreGpuContracts(nint queue)
    {
        var raw = new NativeResourceBinding(3, 3, 0, 0, 1, 4, 0, 0);
        var typed = raw with { ShapeOrStride = 4 };
        var structured = raw with { ShapeOrStride = 16 };
        VerifyGuestStoreGpuFixture(queue, new NativeBufferStorePlan(raw, false, false, 2, 0, uint.MaxValue, 0, 0)
        {
            ByteOffset = 4
        }, 1, 0, 32, [1, 2], "raw-offset");
        VerifyGuestStoreGpuFixture(queue, new NativeBufferStorePlan(raw, false, false, 2, 7, 9, 0, 0)
        {
            RelocatedScalarTable = true,
            ScalarStoreOffsets = [0, 12, 24],
            ScalarStores = [new NativeScalarStore(0, 2, 7, 9, 0, 0),
                new NativeScalarStore(12, 1, uint.MaxValue, 0, 0, 0),
                new NativeScalarStore(24, 2, 23, 42, 0, 0)]
        }, 1, 0, 32, [0, 2, 3, 1, 6, 2], "heterogeneous");
        VerifyGuestStoreGpuFixture(queue, new NativeBufferStorePlan(typed, false, true, 1, 0, 0, 0, 0),
            1, 0, 32, [0, 1], "typed-scalar");
        VerifyGuestStoreGpuFixture(queue, new NativeBufferStorePlan(typed, true, true, 1, 0, 0, 0, 0),
            2, 77, 128, [0, 77], "typed-count");
        VerifyGuestStoreGpuFixture(queue, new NativeBufferStorePlan(raw, true, false, 2, 7, 9, 0, 0)
        {
            Strided = true
        }, 2, 8, 256, [0, 256], "raw-contiguous");
        var fixedPlan = new NativeBufferStorePlan(structured, true, false, 2, 7, 9, 0, 0)
        {
            Strided = true,
            FixedIndexedGroupWidth = 32
        };
        var expectedRuns = new int[64];
        for (var index = 0; index < 32; index++)
        {
            expectedRuns[index * 2] = index * 4;
            expectedRuns[index * 2 + 1] = 2;
        }
        VerifyGuestStoreGpuFixture(queue, fixedPlan, 1, 16, 126, expectedRuns, "structured-wave32");
        if (NativeStoreDispatch.TryCreate(fixedPlan, 1, 16, 125, out var _)
            || NativeStoreDispatch.TryCreate(fixedPlan, 0, 16, 128, out var _)
            || NativeStoreDispatch.TryCreate(fixedPlan, 1, 12, 128, out var _)
            || NativeStoreDispatch.TryCreate(fixedPlan, 65535, 16, int.MaxValue, out var _))
        {
            throw new InvalidOperationException("Guest store GPU invalid extent admitted.");
        }
        Console.WriteLine("[graphics-probe] Guest store PSO acquisition, six real dispatches, exact readback and sparse publication geometry passed (authored inputs).");
    }

    private static void VerifyGuestStoreGpuFixture(nint queue, NativeBufferStorePlan plan, uint groups, uint argument,
        int viewWords, ReadOnlySpan<int> expectedRuns, string name)
    {
        if (!NativeStoreDispatch.TryCreate(plan, groups, argument, viewWords, out var dispatch) || dispatch is null)
        {
            throw new InvalidOperationException($"Guest store geometry refused: {name}.");
        }
        var poison = new uint[dispatch.StagingWords];
        dispatch.InitializePoison(poison);
        if (dispatch.VerifyReadback(poison))
        {
            throw new InvalidOperationException($"Guest store poison falsely accepted: {name}.");
        }
        var effect = 0;
        var cursor = 0;
        while (dispatch.TryNextRun(ref effect, out var first, out var count))
        {
            if (cursor > expectedRuns.Length - 2 || first != expectedRuns[cursor++] || count != expectedRuns[cursor++])
            {
                throw new InvalidOperationException($"Guest store publication range mismatch: {name}.");
            }
        }
        if (cursor != expectedRuns.Length)
        {
            throw new InvalidOperationException($"Guest store publication range missing: {name}.");
        }
        lock (HostResourceGate)
        {
            var pipeline = AcquireGuestStorePipeline(dispatch.Kernel, Console.Error)
                ?? throw new InvalidOperationException($"Guest store GPU PSO refused: {name}.");
            var reused = AcquireGuestStorePipeline(dispatch.Kernel, Console.Error);
            if (!ReferenceEquals(pipeline, reused))
            {
                throw new InvalidOperationException($"Guest store pipeline acquisition missed: {name}.");
            }
            var result = RunGuestStoreGpu(queue, pipeline, dispatch);
            var firstEffect = dispatch.Effect(0);
            var index = checked((int)(firstEffect.Offset / sizeof(uint)));
            result.Words[index] ^= uint.MaxValue;
            if (dispatch.VerifyReadback(result.Words))
            {
                throw new InvalidOperationException($"Guest store corrupted output accepted: {name}.");
            }
            result.Words[index] ^= uint.MaxValue;
            // Independently prove that a padding write is not accepted.
            if (dispatch.StagingWords > dispatch.WrittenExtent)
            {
                result.Words[^1] ^= uint.MaxValue;
                if (dispatch.VerifyReadback(result.Words))
                {
                    throw new InvalidOperationException($"Guest store structured padding corruption accepted: {name}.");
                }
            }
        }
    }
}
