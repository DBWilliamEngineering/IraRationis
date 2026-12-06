// /*
//  * @file IGpuVideoPresenter.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Playback\IGpuVideoPresenter.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Media.Playback;

/// <summary>Host-owned presentation contract; implementations must not retain borrowed frame bytes.</summary>
public interface IGpuVideoPresenter : IDisposable
{
    bool Present(
        ReadOnlySpan<byte> nv12);
}
