// /*
//  * @file CommandStateProbe.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Commands\CommandStateProbe.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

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
            throw new InvalidOperationException(message: "Allocator callback acceptance failed.");
        }

        VerifyCommandStateBindings(tableAddress: _listOld);
        VerifyCommandStateBindings(tableAddress: _listNew);

        Console.WriteLine(
            value:
            "[graphics-probe] Command-list state ABI passed for both layouts, including independent graphics and compute CBVs.");
    }

    private static void VerifyCommandStateBindings(
        nint tableAddress)
    {
        const int probeListBytes = 0x980;
        const uint constantParameter = 3;
        const uint constantOffset = 4;
        const uint viewParameter = 2;
        const ulong computeAddress = 0x10000;
        const ulong graphicsAddress = 0x20000;
        const ulong firstTargetHandle = 0x30000;
        const ulong secondTargetHandle = 0x30080;

        var list = (nint)NativeMemory.AllocZeroed(byteCount: probeListBytes);
        var table = (nint*)tableAddress;

        try
        {
            ((GraphicsObjectHeader*)list)->Table = tableAddress;
            LiveObjects[key: list] = tableAddress;

            var setConstants =
                (delegate* unmanaged[Stdcall]<nint, uint, uint, uint*, uint, void>)table[ComputeRootConstantsSlot];

            var setConstant =
                (delegate* unmanaged[Stdcall]<nint, uint, uint, uint, void>)table[ComputeRootConstantSlot];

            var words = stackalloc uint[2] { 7, 9 };

            setConstants(
                list,
                constantParameter,
                2,
                words,
                constantOffset);

            words[0] = 99;

            setConstant(
                list,
                constantParameter,
                11,
                constantOffset + 1);

            var computeCbv =
                (delegate* unmanaged[Stdcall]<nint, uint, ulong, void>)table[ComputeRootCbvSlot];

            var graphicsCbv =
                (delegate* unmanaged[Stdcall]<nint, uint, ulong, void>)table[GraphicsRootCbvSlot];

            computeCbv(
                list,
                viewParameter,
                computeAddress);

            graphicsCbv(
                list,
                viewParameter,
                graphicsAddress);

            var renderTargets =
                (delegate* unmanaged[Stdcall]<nint, uint, ulong*, int, ulong*, void>)table[RenderTargetsSlot];

            var firstTarget = firstTargetHandle;

            renderTargets(
                list,
                2,
                &firstTarget,
                1,
                null);

            var state = StateFor(self: list);

            if (state.Compute.TryGetFirstConstant(
                    slot: constantParameter,
                    value: out var _)
                || !state.Compute.TryGetConstants(
                    slot: constantParameter,
                    offset: (int)constantOffset,
                    count: 2,
                    words: out var recordedConstants)
                || !recordedConstants.SequenceEqual(other: [7U, 11U])
                || !state.Compute.Views.TryGetValue(
                    key: viewParameter,
                    value: out var computeView)
                || computeView != (RootCbvKind, computeAddress)
                || !state.Graphics.Views.TryGetValue(
                    key: viewParameter,
                    value: out var graphicsView)
                || graphicsView != (RootCbvKind, graphicsAddress)
                || state.Targets is not [firstTargetHandle, secondTargetHandle])
            {
                throw new InvalidOperationException(
                    message: "Command list did not snapshot its stage arguments and target range correctly.");
            }

            ReleaseCommandState(self: list);

            if (CommandStates.ContainsKey(key: list))
            {
                throw new InvalidOperationException(message: "Command state reset cleanup failed.");
            }
        }
        finally
        {
            ReleaseCommandState(self: list);

            _ = LiveObjects.TryRemove(
                key: list,
                value: out var _);

            NativeMemory.Free(ptr: (void*)list);
        }
    }
}
