// /*
//  * @file ProbeGpuPresenter.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Commands\ProbeGpuPresenter.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using IraRationis.Graphics.Media;
using IraRationis.Media.Playback;

namespace IraRationis.Cli.Commands;

internal sealed class ProbeGpuPresenter : IGpuVideoPresenter
{
    private readonly Nv12Presenter _presenter;

    public ProbeGpuPresenter(
        nint window,
        int width,
        int height,
        TextWriter report)
    {
        _presenter = new Nv12Presenter(
            window: window,
            width: width,
            height: height,
            report: report);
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
