// /*
//  * @file RuntimeMediaPresenter.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Media\RuntimeMediaPresenter.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using IraRationis.Graphics.Media;
using IraRationis.Media.Playback;

namespace IraRationis.Cli.Media;

internal sealed class RuntimeMediaPresenter : IGpuVideoPresenter
{
    private readonly Nv12Presenter _presenter;

    internal RuntimeMediaPresenter(
        nint window,
        int width,
        int height,
        MediaGpuContext context)
    {
        _presenter = new Nv12Presenter(
            window: window,
            width: width,
            height: height,
            report: Console.Out,
            sharedContext: context);
    }

    public bool Present(
        ReadOnlySpan<byte> nv12)
    {
        return _presenter.Present(nv12: nv12);
    }

    public void Dispose()
    {
        _presenter.Dispose();
    }
}
