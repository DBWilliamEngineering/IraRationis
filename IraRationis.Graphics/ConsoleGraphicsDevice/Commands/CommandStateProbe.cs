/*
 * @file CommandStateProbe.cs
 * @description Verifies argument capture through both console command-list vtables.
 * @author Damon William
 * @date 2026-12-04
 * @details Checks constant copies, independent compute and graphics bindings, descriptor strides, and reset cleanup.
 */

using System.Runtime.InteropServices;
using IraRationis.Graphics.Device.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private static void VerifyCommandStateAbi()
    {
        var callback = (delegate* unmanaged[Stdcall]<int>)((nint*)_allocatorTable)[AllocatorCallbackSlot];

        if (callback() != 0)
        {
            throw new InvalidOperationException("Allocator callback acceptance failed.");
        }

        VerifyCommandStateBindings(_listOld);
        VerifyCommandStateBindings(_listNew);

        Console.WriteLine(
            "[graphics-probe] Command-list state ABI passed for both layouts, including independent graphics and compute CBVs.");
    }

    private static void VerifyCommandStateBindings(nint tableAddress)
    {
        const int ProbeListBytes = 0x980;
        const uint ConstantParameter = 3;
        const uint ConstantOffset = 4;
        const uint ViewParameter = 2;
        const ulong ComputeAddress = 0x10000;
        const ulong GraphicsAddress = 0x20000;
        const ulong FirstTargetHandle = 0x30000;
        const ulong SecondTargetHandle = 0x30080;

        var list = (nint)NativeMemory.AllocZeroed(ProbeListBytes);
        var table = (nint*)tableAddress;

        try
        {
            ((GraphicsObjectHeader*)list)->Table = tableAddress;
            LiveObjects[list] = tableAddress;

            var setConstants =
                (delegate* unmanaged[Stdcall]<nint, uint, uint, uint*, uint, void>)table[ComputeRootConstantsSlot];

            var setConstant =
                (delegate* unmanaged[Stdcall]<nint, uint, uint, uint, void>)table[ComputeRootConstantSlot];

            var words = stackalloc uint[2] { 7, 9 };

            setConstants(list, ConstantParameter, 2, words, ConstantOffset);

            words[0] = 99;

            setConstant(list, ConstantParameter, 11, ConstantOffset + 1);

            var computeCbv =
                (delegate* unmanaged[Stdcall]<nint, uint, ulong, void>)table[ComputeRootCbvSlot];

            var graphicsCbv =
                (delegate* unmanaged[Stdcall]<nint, uint, ulong, void>)table[GraphicsRootCbvSlot];

            computeCbv(list, ViewParameter, ComputeAddress);
            graphicsCbv(list, ViewParameter, GraphicsAddress);

            var renderTargets =
                (delegate* unmanaged[Stdcall]<nint, uint, ulong*, int, ulong*, void>)table[RenderTargetsSlot];

            var firstTarget = FirstTargetHandle;

            renderTargets(list, 2, &firstTarget, 1, null);

            var state = StateFor(list);
            if (state.Compute.TryGetFirstConstant(ConstantParameter, out _) ||
                !state.Compute.TryGetConstants(ConstantParameter, (int)ConstantOffset, 2, out var recordedConstants) ||
                !recordedConstants.SequenceEqual([7U, 11U]) ||
                !state.Compute.Views.TryGetValue(ViewParameter, out var computeView)
                || computeView != (RootCbvKind, ComputeAddress) ||
                !state.Graphics.Views.TryGetValue(ViewParameter, out var graphicsView)
                || graphicsView != (RootCbvKind, GraphicsAddress) ||
                state.Targets is not [FirstTargetHandle, SecondTargetHandle])
            {
                throw new InvalidOperationException(
                    "Command list did not snapshot its stage arguments and target range correctly.");
            }

            ReleaseCommandState(list);

            if (CommandStates.ContainsKey(list))
            {
                throw new InvalidOperationException("Command state reset cleanup failed.");
            }
        }
        finally
        {
            ReleaseCommandState(list);

            _ = LiveObjects.TryRemove(list, out _);

            NativeMemory.Free((void*)list);
        }
    }
}
