// /*
//  * @file SwapChainPresentation.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\ConsoleGraphicsDevice\Presentation\SwapChainPresentation.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Diagnostics.Models;
using IraRationis.Graphics.Presentation;
using IraRationis.Graphics.Presentation.Models;
using IraRationis.Graphics.Resources.Models;

namespace IraRationis.Graphics.ConsoleGraphicsDevice;

public static unsafe partial class ConsoleGraphicsDevice
{
    private const int WindowClientWidth = 1920;

    private const int WindowClientHeight = 1080;

    internal const int SwapChainBufferCount = 3;

    private static readonly Lock SwapChainPresentGate = new();

    private static readonly string? GuestWindowClassName =
        Environment.GetEnvironmentVariable(variable: "IRX_PRESENT_WINDOW_CLASS");
    private static readonly bool EnableSwapChain =
        Environment.GetEnvironmentVariable(variable: "IRX_PRESENT_SWAPCHAIN") != "0";
    private static readonly bool EnableWindowed1080 =
        Environment.GetEnvironmentVariable(variable: "IRX_PRESENT_WINDOWED_1080") != "0";

    private static nint _configuredWindow;

    private static int _windowWarnings;

    private static SwapChainPresenter? _swapChainPresenter;

    private static int _presentWarning;

    private static long _presentCount;

    internal static readonly Guid FactoryId = new(g: "50c83a1c-e072-4c48-87b0-3630fa36a6d0");

    internal static readonly Guid SwapChainId = new(g: "94d99bdb-f1f8-4ab0-b236-7da0170edab1");

    // Configure the existing title window at its first PresentX, even if
    // no guest render target has yet been verified. Never resize GPU resources
    // or the swap-chain buffers to match the window: DXGI stretches the source.
    private static void ConfigureWindow()
    {
        using var stageTiming = BeginTiming(stage: GraphicsStage.WindowSetup);

        if (!EnableSwapChain || !EnableWindowed1080)
        {
            return;
        }

        lock (SwapChainPresentGate)
        {
            if (_configuredWindow != 0 && IsPresentationWindow(window: _configuredWindow) != 0)
            {
                return;
            }

            var window = FindWindow();

            if (window == 0)
            {
                return;
            }

            try
            {
                var style = unchecked((uint)(nuint)GetWindowLongPtr(
                    window: window,
                    index: -16));

                var exStyle = unchecked((uint)(nuint)GetWindowLongPtr(
                    window: window,
                    index: -20));

                var dpi = GetDpiForWindow(window: window);

                if (dpi == 0)
                {
                    dpi = 96;
                }

                var menu = GetMenu(window: window) != 0
                    ? 1
                    : 0;

                var bounds = new PresentationRect { Right = WindowClientWidth, Bottom = WindowClientHeight };

                if (AdjustWindowRectExForDpi(
                        rect: ref bounds,
                        style: style,
                        menu: menu,
                        exStyle: exStyle,
                        dpi: dpi)
                    == 0)
                {
                    ReportWindowFailure(reason: "could not determine window decorations");

                    return;
                }

                var extraWidth = Math.Max(
                    val1: 0,
                    val2: bounds.Right - bounds.Left - WindowClientWidth);

                var extraHeight = Math.Max(
                    val1: 0,
                    val2: bounds.Bottom - bounds.Top - WindowClientHeight);

                var info = new PresentationMonitorInfo { Size = (uint)sizeof(PresentationMonitorInfo) };

                var monitor = MonitorFromWindow(
                    window: window,
                    flags: 2);

                var hasWorkArea = monitor != 0
                    && GetMonitorInfo(
                        monitor: monitor,
                        info: ref info)
                    != 0;

                var clientWidth = WindowClientWidth;
                var clientHeight = WindowClientHeight;
                var workWidth = info.Work.Right - info.Work.Left;
                var workHeight = info.Work.Bottom - info.Work.Top;

                if (hasWorkArea)
                {
                    var availableWidth = workWidth - extraWidth;
                    var availableHeight = workHeight - extraHeight;

                    if (availableWidth <= 0 || availableHeight <= 0)
                    {
                        ReportWindowFailure(reason: "monitor work area is too small");

                        return;
                    }

                    var scale = Math.Min(
                        val1: 1.0,
                        val2: Math.Min(
                            val1: (double)availableWidth / WindowClientWidth,
                            val2: (double)availableHeight / WindowClientHeight));

                    clientWidth = Math.Max(
                        val1: 1,
                        val2: (int)Math.Floor(d: WindowClientWidth * scale));

                    clientHeight = Math.Max(
                        val1: 1,
                        val2: (int)Math.Floor(d: WindowClientHeight * scale));

                    bounds = new PresentationRect { Right = clientWidth, Bottom = clientHeight };

                    if (AdjustWindowRectExForDpi(
                            rect: ref bounds,
                            style: style,
                            menu: menu,
                            exStyle: exStyle,
                            dpi: dpi)
                        == 0)
                    {
                        ReportWindowFailure(reason: "could not adjust fitted client size");

                        return;
                    }
                }

                var width = bounds.Right - bounds.Left;
                var height = bounds.Bottom - bounds.Top;

                if (width <= 0 || height <= 0)
                {
                    ReportWindowFailure(reason: "invalid adjusted window size");

                    return;
                }

                // Do not wait for the guest's message thread or change its style,
                // focus, Z order, fullscreen state, or ownership.
                const uint noZOrder = 0x0004;
                const uint noActivate = 0x0010;
                const uint noOwnerZOrder = 0x0200;
                const uint asyncWindowPos = 0x4000;
                const uint noMove = 0x0002;

                var flags = noZOrder | noActivate | noOwnerZOrder | asyncWindowPos;

                var coordinateX = hasWorkArea
                    ? info.Work.Left + (workWidth - width) / 2
                    : 0;

                var coordinateY = hasWorkArea
                    ? info.Work.Top + (workHeight - height) / 2
                    : 0;

                if (!hasWorkArea)
                {
                    flags |= noMove;
                }

                if (SetWindowPos(
                        window: window,
                        after: 0,
                        coordinateX: coordinateX,
                        coordinateY: coordinateY,
                        width: width,
                        height: height,
                        flags: flags)
                    == 0)
                {
                    ReportWindowFailure(reason: "SetWindowPos rejected the resize request");

                    return;
                }

                _configuredWindow = window;

                Console.Error.WriteLine(
                    value:
                    $"[graphics] IRX-GFX-WINDOW-R19.1: REQUESTED client={clientWidth}x{clientHeight}, hwnd=0x{window:X}, dpi={dpi}; asynchronous resize, guest render extent unchanged.");
            }
            catch (Exception exception)
            {
                ReportWindowFailure(reason: exception.Message);
            }
        }
    }

    private static void ReportWindowFailure(
        string reason)
    {
        if (Interlocked.Increment(location: ref _windowWarnings) <= 3)
        {
            Console.Error.WriteLine(value: $"[graphics] IRX-GFX-WINDOW-R19.1: REFUSED: {reason}.");
        }
    }

    private static bool TryPresentSwapChain(
        nint queue,
        nint target)
    {
        using var stageTiming = BeginTiming(stage: GraphicsStage.SwapChain);

        if (!EnableSwapChain
            || queue == 0
            || !IsResource(value: target)
            || GetResourceWriterQueue(resource: target) != queue)
        {
            return false;
        }

        lock (SwapChainPresentGate)
        {
            var resource = (ResourceObject*)target;
            var description = resource->Description;

            if (resource->HostResource == 0
                || description.Dimension != 3
                || description.Width is 0 or > 8192
                || description.Height is 0 or > 8192
                || description.DepthOrArraySize != 1
                || description.MipLevels != 1
                || description.SampleCount != 1
                || description.Format is not (28 or 87))
            {
                ReportPresentFailure(reason: "unsupported single-plane color resource");

                return false;
            }

            try
            {
                var width = checked((uint)description.Width);
                var height = description.Height;
                var presenter = _swapChainPresenter;

                if (presenter != null
                    && (presenter.Queue != queue || IsPresentationWindow(window: presenter.Window) == 0))
                {
                    ReportPresentFailure(reason: "presentation queue or window changed");

                    return false;
                }

                if (presenter != null
                    && !presenter.Matches(
                        width: width,
                        height: height,
                        format: description.Format))
                {
                    presenter.Resize(
                        width: width,
                        height: height,
                        format: description.Format);

                    Console.Error.WriteLine(
                        value: $"[graphics] IRX-PRESENT resized: {width}x{height}; format={description.Format}.");
                }

                if (presenter == null)
                {
                    var window = FindWindow();

                    if (window == 0)
                    {
                        ReportPresentFailure(
                            reason: "no unique visible title window; set IRX_PRESENT_WINDOW_CLASS to disambiguate");

                        return false;
                    }

                    presenter = new SwapChainPresenter(
                        window: window,
                        queue: queue,
                        width: width,
                        height: height,
                        format: description.Format);

                    _swapChainPresenter = presenter;

                    Console.Error.WriteLine(
                        value:
                        $"[graphics] IRX-GFX-PRESENT-R19: SwapChain READY hwnd=0x{window:X}, {width}x{height}, format={description.Format}, buffers={SwapChainBufferCount}, flipDiscard=True.");
                }

                // Bounded color-flow checks are enabled during development.
                // Unsampled frames stay on the GPU; disable tracing for timing.
                TraceColor(
                    queue: queue,
                    target: target,
                    stage: "PresentX");

                var started = Stopwatch.GetTimestamp();
                var resultCode = presenter.Present(source: resource->HostResource);

                RecordPresent(
                    resultCode: resultCode,
                    started: started,
                    completed: Stopwatch.GetTimestamp());

                if (resultCode < 0)
                {
                    ReportPresentFailure(reason: $"DXGI Present failed: 0x{resultCode:X8}");

                    return false;
                }

                var count = Interlocked.Increment(location: ref _presentCount);

                if (count <= 4 || (count & (count - 1)) == 0)
                {
                    Console.Error.WriteLine(
                        value:
                        $"[graphics] IRX-GFX-PRESENT-R19: ACCEPTED frame #{count}, HRESULT=0x{resultCode:X8}; GPU copy; content unverified.");

                    if (GetPresentationClientRect(
                            window: presenter.Window,
                            rect: out var client)
                        != 0)
                    {
                        Console.Error.WriteLine(
                            value:
                            $"[graphics] IRX-GFX-WINDOW-R19.1: OBSERVED client={client.Right - client.Left}x{client.Bottom - client.Top}, source={width}x{height}.");
                    }
                }

                return true;
            }
            catch (Exception exception)
            {
                ReportPresentFailure(reason: exception.Message);

                return false;
            }
        }
    }

    private static void ReportPresentFailure(
        string reason)
    {
        if (Interlocked.Increment(location: ref _presentWarning) <= 4)
        {
            Console.Error.WriteLine(value: $"[graphics] IRX-GFX-PRESENT-R19: REFUSED: {reason}.");
        }
    }

    private static nint FindWindow()
    {
        var candidates = new WindowCandidates();

        _ = EnumWindows(
            callback: &VisitWindow,
            argument: (nint)(&candidates));

        return candidates.Count == 1
            ? candidates.Window
            : 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int VisitWindow(
        nint window,
        nint argument)
    {
        try
        {
            _ = GetWindowThreadProcessId(
                window: window,
                process: out var process);

            if (process != (uint)Environment.ProcessId
                || IsWindowVisible(window: window) == 0
                || GetWindow(
                    window: window,
                    command: 4)
                != 0
                || (GetWindowLongPtr(
                        window: window,
                        index: -20)
                    & 0x80)
                != 0
                || GetPresentationClientRect(
                    window: window,
                    rect: out var rect)
                == 0
                || rect.Right <= rect.Left
                || rect.Bottom <= rect.Top)
            {
                return 1;
            }

            var className = stackalloc char[512];

            var length = GetClassName(
                window: window,
                className: className,
                length: 512);

            if (length <= 0)
            {
                return 1;
            }

            var name = new ReadOnlySpan<char>(
                pointer: className,
                length: length);

            if (name.StartsWith(
                    value: "IraRationis.GuestPreview",
                    comparisonType: StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(value: GuestWindowClassName)
                    && !name.Equals(
                        other: GuestWindowClassName.AsSpan(),
                        comparisonType: StringComparison.Ordinal)))
            {
                return 1;
            }

            var candidates = (WindowCandidates*)argument;

            candidates->Count++;

            candidates->Window = window;

            return 1;
        }
        catch
        {
            return 1;
        }
    }

    [DllImport(
        dllName: "dxgi.dll",
        EntryPoint = "CreateDXGIFactory2",
        ExactSpelling = true)]
    internal static extern int CreateDxgiFactory(
        uint flags,
        Guid* iid,
        nint* factory);

    [DllImport(
        dllName: "user32.dll",
        EntryPoint = "EnumWindows",
        ExactSpelling = true)]
    private static extern int EnumWindows(
        delegate* unmanaged[Stdcall]<nint, nint, int> callback,
        nint argument);

    [DllImport(
        dllName: "user32.dll",
        EntryPoint = "GetWindowThreadProcessId",
        ExactSpelling = true)]
    internal static extern uint GetWindowThreadProcessId(
        nint window,
        out uint process);

    [DllImport(
        dllName: "user32.dll",
        EntryPoint = "IsWindowVisible",
        ExactSpelling = true)]
    private static extern int IsWindowVisible(
        nint window);

    [DllImport(
        dllName: "user32.dll",
        EntryPoint = "IsWindow",
        ExactSpelling = true)]
    internal static extern int IsPresentationWindow(
        nint window);

    [DllImport(
        dllName: "user32.dll",
        EntryPoint = "GetWindow",
        ExactSpelling = true)]
    private static extern nint GetWindow(
        nint window,
        uint command);

    [DllImport(
        dllName: "user32.dll",
        EntryPoint = "GetWindowLongPtrW",
        ExactSpelling = true)]
    private static extern nint GetWindowLongPtr(
        nint window,
        int index);

    [DllImport(
        dllName: "user32.dll",
        EntryPoint = "GetClientRect",
        ExactSpelling = true)]
    private static extern int GetPresentationClientRect(
        nint window,
        out PresentationRect rect);

    [DllImport(
        dllName: "user32.dll",
        EntryPoint = "GetClassNameW",
        ExactSpelling = true)]
    private static extern int GetClassName(
        nint window,
        char* className,
        int length);

    [DllImport(
        dllName: "user32.dll",
        EntryPoint = "GetDpiForWindow",
        ExactSpelling = true)]
    private static extern uint GetDpiForWindow(
        nint window);

    [DllImport(
        dllName: "user32.dll",
        EntryPoint = "GetMenu",
        ExactSpelling = true)]
    private static extern nint GetMenu(
        nint window);

    [DllImport(
        dllName: "user32.dll",
        EntryPoint = "AdjustWindowRectExForDpi",
        ExactSpelling = true)]
    private static extern int AdjustWindowRectExForDpi(
        ref PresentationRect rect,
        uint style,
        int menu,
        uint exStyle,
        uint dpi);

    [DllImport(
        dllName: "user32.dll",
        EntryPoint = "MonitorFromWindow",
        ExactSpelling = true)]
    private static extern nint MonitorFromWindow(
        nint window,
        uint flags);

    [DllImport(
        dllName: "user32.dll",
        EntryPoint = "GetMonitorInfoW",
        ExactSpelling = true)]
    private static extern int GetMonitorInfo(
        nint monitor,
        ref PresentationMonitorInfo info);

    [DllImport(
        dllName: "user32.dll",
        EntryPoint = "SetWindowPos",
        ExactSpelling = true)]
    private static extern int SetWindowPos(
        nint window,
        nint after,
        int coordinateX,
        int coordinateY,
        int width,
        int height,
        uint flags);
}
