// /*
//  * @file HostCompletionFenceFenceTimeline.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Synchronization\HostCompletionFenceFenceTimeline.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using GraphicsDevice = IraRationis.Graphics.ConsoleGraphicsDevice.ConsoleGraphicsDevice;

namespace IraRationis.Graphics.Synchronization;

internal sealed unsafe class HostCompletionFenceFenceTimeline : IDisposable
{
    public readonly AutoResetEvent Completion = new(initialState: false);

    public readonly nint Device;

    public readonly nint Fence;

    public ulong Value;

    public HostCompletionFenceFenceTimeline(
        nint device)
    {
        Device = device;

        var iid = GraphicsDevice.FenceId;

        nint fence = 0;

        var resultCode =
            ((delegate* unmanaged[Stdcall]<nint, ulong, uint, Guid*, nint*, int>)GraphicsDevice.Slot(
                value: device,
                index: 36))(
                device,
                0,
                0,
                &iid,
                &fence);

        if (resultCode < 0 || fence == 0)
        {
            Environment.FailFast(message: $"[graphics] Completion fence creation failed: 0x{resultCode:X8}.");
        }

        Fence = fence;
    }

    public void Dispose()
    {
        Completion.Dispose();

        _ = GraphicsDevice.HostRelease(value: Fence);
    }
}
