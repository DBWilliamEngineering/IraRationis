// /*
//  * @file GuestPreviewWindow.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Presentation\GuestPreviewWindow.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.Graphics.Presentation.Models;
using IraRationis.Shaders.Diagnostics;
using GraphicsDevice = IraRationis.Graphics.ConsoleGraphicsDevice.ConsoleGraphicsDevice;

namespace IraRationis.Graphics.Presentation;

// Independent Win32 message pump; no WinForms, WPF, CLR reflection or extra native DLL.
// Own the window class and WM_PAINT lifecycle; the framebuffer remains unmodified.
internal static unsafe class GuestPreviewWindow
{
    private const string PreviewClassName = "IraRationis.GuestPreview.R181";

    private const string PreviewTitle = "IraRationis | Guest GPU Preview";

    private static GuestPreviewFrame? _latest;

    private static int _started;

    private static int _closed;

    private static long _displayed;

    private static int _visibleContentSeen;

    private static int _paintReported;

    private static int _textReported;

    private static int _paintFailureReported;

    private static readonly ManualResetEventSlim Ready = new(initialState: false);

    internal static void EnsureStarted()
    {
        if (Volatile.Read(location: ref _closed) != 0
            || Interlocked.CompareExchange(
                location1: ref _started,
                value: 1,
                comparand: 0)
            != 0)
        {
            return;
        }

        try
        {
            var thread = new Thread(start: Run) { IsBackground = true, Name = "IraRationis GPU preview" };

            thread.Start();
        }
        catch (Exception exception)
        {
            Volatile.Write(
                location: ref _closed,
                value: 1);

            Ready.Set();

            Console.Error.WriteLine(value: $"[graphics] R18 preview startup failed: {exception.Message}");
        }
    }

    internal static bool Publish(
        GuestPreviewFrame frame)
    {
        if (Volatile.Read(location: ref _closed) != 0)
        {
            return false;
        }

        Volatile.Write(
            location: ref _latest,
            value: frame);

        EnsureStarted();

        return Ready.Wait(timeout: TimeSpan.FromSeconds(seconds: 2)) && Volatile.Read(location: ref _closed) == 0;
    }

    private static void Run()
    {
        nint window = 0;

        try
        {
            if (sizeof(PreviewWindowClass) != 80 || sizeof(PreviewPaintStruct) != 72)
            {
                throw new InvalidOperationException(message: "R18.1 Win32 x64 window ABI size mismatch.");
            }

            var instance = GetModuleHandleW(name: 0);

            fixed (char* className = PreviewClassName)
            {
                var windowClass = new PreviewWindowClass
                {
                    Size = (uint)sizeof(PreviewWindowClass),
                    Style = 3, // CS_HREDRAW | CS_VREDRAW
                    Procedure = (nint)(delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nint>)&WindowProcedure,
                    Instance = instance,
                    Cursor = LoadCursorW(
                        instance: 0,
                        name: 32512), // IDC_ARROW
                    ClassName = (nint)className
                };

                if (RegisterClassExW(windowClass: &windowClass) == 0)
                {
                    Console.Error.WriteLine(
                        value:
                        $"[graphics] IRX-GFX-STATUS-R18.1: RegisterClassExW failed: Win32 {Marshal.GetLastPInvokeError()}.");

                    return;
                }
            }

            var statusOnly = GraphicsDevice.EnableStatusOnlyWindow;

            // Status-only windows are hidden until actual compiler work starts.
            // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW: never steal the title's focus.
            window = statusOnly
                ? CreateWindowExW(
                    exStyle: 0x08000080,
                    className: PreviewClassName,
                    title: "IraRationis | Shader & Pipeline Workbench",
                    style: 0x00CF0000,
                    coordinateX: 24,
                    coordinateY: 24,
                    width: 920,
                    height: 480,
                    parent: 0,
                    menu: 0,
                    instance: instance,
                    parameter: 0)
                : CreateWindowExW(
                    exStyle: 0,
                    className: PreviewClassName,
                    title: PreviewTitle,
                    style: 0x10CF0000,
                    coordinateX: int.MinValue,
                    coordinateY: int.MinValue,
                    width: 1280,
                    height: 760,
                    parent: 0,
                    menu: 0,
                    instance: instance,
                    parameter: 0);

            if (window == 0)
            {
                Console.Error.WriteLine(
                    value: $"[graphics] R16 preview window creation failed: Win32 {Marshal.GetLastPInvokeError()}.");

                return;
            }

            Ready.Set();

            Console.Error.WriteLine(
                value: statusOnly
                    ? "[graphics] IRX shader compiler status window ready (no GPU readback)."
                    : "[graphics] IRX-GFX-PREVIEW-R16: WINDOW READY (readback preview, not a swap chain).");

            Console.Error.WriteLine(
                value:
                $"[graphics] IRX-GFX-STATUS-R18.1: owned WM_PAINT window ready; startup overlay enabled={GraphicsDevice.EnableStartupStatus}.");

            string? previousCaption = null;

            long previousFrame = -1;
            long lastRefresh = 0;

            var statusVisible = false;

            while (IsWindow(window: window) != 0)
            {
                while (PeekMessageW(
                           message: out var message,
                           window: 0,
                           min: 0,
                           max: 0,
                           remove: 1)
                       != 0)
                {
                    if (message.Message == 0x12 || (message.Window == window && message.Message == 0x10))
                    {
                        return;
                    }

                    _ = TranslateMessage(message: ref message);

                    _ = DispatchMessageW(message: ref message);
                }

                if (statusOnly)
                {
                    if (!statusVisible)
                    {
                        _ = ShowWindow(
                            window: window,
                            command: 4); // SW_SHOWNOACTIVATE

                        statusVisible = true;
                    }
                }

                var frame = Volatile.Read(location: ref _latest);
                var caption = BuildCaption(frame: frame);

                var captionChanged = !string.Equals(
                    a: previousCaption,
                    b: caption,
                    comparisonType: StringComparison.Ordinal);

                if (captionChanged)
                {
                    if (SetWindowTextW(
                            window: window,
                            title: caption)
                        == 0)
                    {
                        ReportPaintFailure(operation: "SetWindowTextW");
                    }

                    previousCaption = caption;
                }

                var frameId = frame?.Id ?? 0;
                var now = Stopwatch.GetTimestamp();

                // The window procedure also handles OS-initiated repaints and resizing.
                // Refresh status even if no GPU frame has ever arrived.
                if (captionChanged
                    || frameId != previousFrame
                    || lastRefresh == 0
                    || Stopwatch.GetElapsedTime(
                            startingTimestamp: lastRefresh,
                            endingTimestamp: now)
                        .TotalMilliseconds
                    >= 250)
                {
                    if (InvalidateRect(
                            window: window,
                            rect: 0,
                            erase: 0)
                        == 0)
                    {
                        ReportPaintFailure(operation: "InvalidateRect");
                    }

                    _ = UpdateWindow(window: window);

                    previousFrame = frameId;

                    lastRefresh = now;
                }

                Thread.Sleep(millisecondsTimeout: 16);
            }
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(value: $"[graphics] R16 preview thread failed: {exception.Message}");
        }
        finally
        {
            if (window != 0 && IsWindow(window: window) != 0)
            {
                _ = DestroyWindow(window: window);
            }

            Volatile.Write(
                location: ref _closed,
                value: 1);

            Volatile.Write(
                location: ref _latest,
                value: null);

            Ready.Set();
        }
    }

    private static string BuildCaption(
        GuestPreviewFrame? frame)
    {
        if (!GraphicsDevice.EnableStartupStatus
            || (!GraphicsDevice.EnableStatusOnlyWindow && Volatile.Read(location: ref _visibleContentSeen) != 0))
        {
            return PreviewTitle;
        }

        var status = GraphicsDevice.StatusSnapshot();

        var phase = status.Active > 0
            ? "Host compiler active"
            : "Shader workbench";

        var title = GraphicsDevice.EnableStatusOnlyWindow
            ? "IraRationis | Workbench"
            : PreviewTitle;

        return
            $"{title} | {phase} | {status.Succeeded} OK / {status.Failed} failed / {status.Active} active | Frame {frame?.Id ?? 0}";
    }

    private static void ReportPaintFailure(
        string operation)
    {
        if (Interlocked.Exchange(
                location1: ref _paintFailureReported,
                value: 1)
            == 0)
        {
            Console.Error.WriteLine(
                value: $"[graphics] IRX-GFX-STATUS-R18.1: {operation} failed (Win32/GDI paint operation).");
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WindowProcedure(
        nint window,
        uint message,
        nuint wParam,
        nint lParam)
    {
        try
        {
            switch (message)
            {
                // WM_ERASEBKGND: our paint handler owns the background.
                case 0x14:

                    return 1;

                // WM_PAINT
                case 0x0F:

                {
                    var paint = default(PreviewPaintStruct);

                    var deviceContext = BeginPaint(
                        window: window,
                        paint: &paint);

                    if (deviceContext == 0)
                    {
                        ReportPaintFailure(operation: "BeginPaint");

                        return 0;
                    }

                    try
                    {
                        if (Interlocked.Exchange(
                                location1: ref _paintReported,
                                value: 1)
                            == 0)
                        {
                            Console.Error.WriteLine(value: "[graphics] IRX-GFX-STATUS-R18.1: first WM_PAINT received.");
                        }

                        var frame = Volatile.Read(location: ref _latest);

                        if (Draw(
                                window: window,
                                deviceContext: deviceContext,
                                frame: frame)
                            && frame != null
                            && Interlocked.Exchange(
                                location1: ref _displayed,
                                value: frame.Id)
                            != frame.Id
                            && (frame.Id <= 4 || (frame.Id & (frame.Id - 1)) == 0))
                        {
                            Console.Error.WriteLine(
                                value:
                                $"[graphics] IRX-GFX-PREVIEW-R16: DISPLAYED frame #{frame.Id}, sampledNonBlack={frame.NonBlack}, source={(frame.Present ? "PresentX" : "intermediate draw")}.");
                        }
                    }
                    finally
                    {
                        _ = EndPaint(
                            window: window,
                            paint: &paint);
                    }

                    return 0;
                }
            }
        }
        catch (Exception exception)
        {
            // Do not let managed exceptions cross the unmanaged WNDPROC boundary.
            if (Interlocked.Exchange(
                    location1: ref _paintFailureReported,
                    value: 1)
                == 0)
            {
                Console.Error.WriteLine(
                    value: $"[graphics] IRX-GFX-STATUS-R18.1: paint handler failed: {exception.Message}");
            }

            return 0;
        }

        return DefWindowProcW(
            window: window,
            message: message,
            wParam: wParam,
            lParam: lParam);
    }

    private static bool Draw(
        nint window,
        nint deviceContext,
        GuestPreviewFrame? frame)
    {
        if (GetClientRect(
                window: window,
                rect: out var bounds)
            == 0
            || bounds.Right <= bounds.Left
            || bounds.Bottom <= bounds.Top)
        {
            return false;
        }

        var clientWidth = bounds.Right - bounds.Left;
        var clientHeight = bounds.Bottom - bounds.Top;

        if (PatBlt(
                deviceContext: deviceContext,
                coordinateX: 0,
                coordinateY: 0,
                width: clientWidth,
                height: clientHeight,
                operation: 0x00000042)
            == 0)
        {
            ReportPaintFailure(operation: "PatBlt");
        }

        var displayed = false;

        if (frame != null)
        {
            var scale = Math.Min(
                val1: (double)clientWidth / frame.Width,
                val2: (double)clientHeight / frame.Height);

            var width = Math.Max(
                val1: 1,
                val2: (int)(frame.Width * scale));

            var height = Math.Max(
                val1: 1,
                val2: (int)(frame.Height * scale));

            var coordinateX = (clientWidth - width) / 2;
            var coordinateY = (clientHeight - height) / 2;

            var info = new PreviewBitmapHeader
            {
                Size = 40,
                Width = frame.Width,
                Height = -frame.Height,
                Planes = 1,
                Bits = 32,
                ImageBytes = (uint)frame.Pixels.Length
            };

            _ = SetStretchBltMode(
                deviceContext: deviceContext,
                mode: 3);

            fixed (byte* pixels = frame.Pixels)
            {
                displayed = StretchDIBits(
                        deviceContext: deviceContext,
                        coordinateX: coordinateX,
                        coordinateY: coordinateY,
                        width: width,
                        height: height,
                        sourceX: 0,
                        sourceY: 0,
                        sourceWidth: frame.Width,
                        sourceHeight: frame.Height,
                        pixels: pixels,
                        header: &info,
                        usage: 0,
                        operation: 0x00CC0020)
                    > 0;
            }

            if (displayed
                && frame.NonBlack > 0
                && Interlocked.Exchange(
                    location1: ref _visibleContentSeen,
                    value: 1)
                == 0)
            {
                Console.Error.WriteLine(
                    value: "[graphics] IRX-GFX-STATUS-R18: non-black preview observed; startup overlay retired.");
            }
        }

        // Host-only decoration. Never mutate the readback or its statistics.
        // Retire permanently after visible content, including later intentional black frames.
        if (GraphicsDevice.EnableStartupStatus
            && Volatile.Read(location: ref _visibleContentSeen) == 0
            && (frame == null || frame.NonBlack == 0))
        {
            DrawStartupStatus(
                deviceContext: deviceContext,
                width: clientWidth,
                height: clientHeight,
                frame: frame);
        }

        return displayed;
    }

    private static void DrawStartupStatus(
        nint deviceContext,
        int width,
        int height,
        GuestPreviewFrame? frame)
    {
        var status = GraphicsDevice.StatusSnapshot();

        var left = Math.Max(
            val1: 12,
            val2: width / 12);

        var top = GraphicsDevice.EnableStatusOnlyWindow
            ? 16
            : Math.Max(
                val1: 12,
                val2: height / 3);

        var font = GetStockObject(index: 17); // DEFAULT_GUI_FONT, owned by GDI.

        var previous = font == 0
            ? 0
            : SelectObject(
                deviceContext: deviceContext,
                value: font);

        var background = SetBkMode(
            deviceContext: deviceContext,
            mode: 1); // TRANSPARENT

        var color = SetTextColor(
            deviceContext: deviceContext,
            color: 0x00E8E8E8);

        try
        {
            if (GraphicsDevice.EnableStatusOnlyWindow)
            {
                WriteStatusLine(
                    deviceContext: deviceContext,
                    coordinateX: 16,
                    coordinateY: top,
                    text: "IRARATIONIS | SHADER & PIPELINE WORKBENCH");

                var lines = ShaderWork.SnapshotLines(maximum: 12);

                for (var index = 0; index < lines.Length; index++)
                {
                    WriteStatusLine(
                        deviceContext: deviceContext,
                        coordinateX: 16,
                        coordinateY: top + 30 + index * 24,
                        text: lines[index]);
                }

                return;
            }

            var heading = status.Active > 0
                ? "Compiling shaders..."
                : "Waiting for visible guest output...";

            WriteStatusLine(
                deviceContext: deviceContext,
                coordinateX: left,
                coordinateY: top,
                text: "IRARATIONIS  |  FIRST LIGHT");

            WriteStatusLine(
                deviceContext: deviceContext,
                coordinateX: left,
                coordinateY: top + 30,
                text: heading);

            WriteStatusLine(
                deviceContext: deviceContext,
                coordinateX: left,
                coordinateY: top + 56,
                text:
                $"Host shader compilations: {status.Succeeded} succeeded / {status.Failed} failed / {status.Active} active");

            WriteStatusLine(
                deviceContext: deviceContext,
                coordinateX: left,
                coordinateY: top + 80,
                text: $"Attempts: {status.Started}  |  Latest profile: {status.Profile}");

            WriteStatusLine(
                deviceContext: deviceContext,
                coordinateX: left,
                coordinateY: top + 104,
                text: frame == null
                    ? "No guest frame received yet."
                    : $"Preview frame #{frame.Id}: no non-black sampled pixels.");

            WriteStatusLine(
                deviceContext: deviceContext,
                coordinateX: left,
                coordinateY: top + 128,
                text: GraphicsDevice.EnableStatusOnlyWindow
                    ? "Host compiler status only | No GPU readback"
                    : "Guest GPU preview  |  See console for detailed diagnostics.");
        }
        finally
        {
            if (color != uint.MaxValue)
            {
                _ = SetTextColor(
                    deviceContext: deviceContext,
                    color: color);
            }

            if (background != 0)
            {
                _ = SetBkMode(
                    deviceContext: deviceContext,
                    mode: background);
            }

            if (previous != 0 && previous != -1)
            {
                _ = SelectObject(
                    deviceContext: deviceContext,
                    value: previous);
            }
        }
    }

    private static void WriteStatusLine(
        nint deviceContext,
        int coordinateX,
        int coordinateY,
        string text)
    {
        if (TextOutW(
                deviceContext: deviceContext,
                coordinateX: coordinateX,
                coordinateY: coordinateY,
                text: text,
                count: text.Length)
            == 0)
        {
            ReportPaintFailure(operation: "TextOutW");
        }
        else if (Interlocked.Exchange(
                     location1: ref _textReported,
                     value: 1)
                 == 0)
        {
            Console.Error.WriteLine(value: "[graphics] IRX-GFX-STATUS-R18.1: first status text accepted by GDI.");
        }
    }

    [DllImport(
        dllName: "user32.dll",
        CharSet = CharSet.Unicode,
        ExactSpelling = true,
        SetLastError = true)]
    private static extern nint CreateWindowExW(
        uint exStyle,
        string className,
        string title,
        uint style,
        int coordinateX,
        int coordinateY,
        int width,
        int height,
        nint parent,
        nint menu,
        nint instance,
        nint parameter);

    [DllImport(
        dllName: "user32.dll",
        ExactSpelling = true)]
    private static extern int ShowWindow(
        nint window,
        int command);

    [DllImport(
        dllName: "user32.dll",
        ExactSpelling = true)]
    private static extern int IsWindow(
        nint window);

    [DllImport(
        dllName: "user32.dll",
        ExactSpelling = true)]
    private static extern int DestroyWindow(
        nint window);

    [DllImport(
        dllName: "user32.dll",
        ExactSpelling = true)]
    private static extern int PeekMessageW(
        out PreviewWindowMessage message,
        nint window,
        uint min,
        uint max,
        uint remove);

    [DllImport(
        dllName: "user32.dll",
        ExactSpelling = true)]
    private static extern int TranslateMessage(
        ref PreviewWindowMessage message);

    [DllImport(
        dllName: "user32.dll",
        ExactSpelling = true)]
    private static extern nint DispatchMessageW(
        ref PreviewWindowMessage message);

    [DllImport(
        dllName: "user32.dll",
        ExactSpelling = true)]
    private static extern int GetClientRect(
        nint window,
        out PreviewWindowRect rect);

    [DllImport(
        dllName: "kernel32.dll",
        ExactSpelling = true)]
    private static extern nint GetModuleHandleW(
        nint name);

    [DllImport(
        dllName: "user32.dll",
        ExactSpelling = true)]
    private static extern nint LoadCursorW(
        nint instance,
        nint name);

    [DllImport(
        dllName: "user32.dll",
        ExactSpelling = true,
        SetLastError = true)]
    private static extern ushort RegisterClassExW(
        PreviewWindowClass* windowClass);

    [DllImport(
        dllName: "user32.dll",
        ExactSpelling = true)]
    private static extern nint DefWindowProcW(
        nint window,
        uint message,
        nuint wParam,
        nint lParam);

    [DllImport(
        dllName: "user32.dll",
        ExactSpelling = true)]
    private static extern nint BeginPaint(
        nint window,
        PreviewPaintStruct* paint);

    [DllImport(
        dllName: "user32.dll",
        ExactSpelling = true)]
    private static extern int EndPaint(
        nint window,
        PreviewPaintStruct* paint);

    [DllImport(
        dllName: "user32.dll",
        ExactSpelling = true)]
    private static extern int InvalidateRect(
        nint window,
        nint rect,
        int erase);

    [DllImport(
        dllName: "user32.dll",
        ExactSpelling = true)]
    private static extern int UpdateWindow(
        nint window);

    [DllImport(
        dllName: "user32.dll",
        CharSet = CharSet.Unicode,
        ExactSpelling = true)]
    private static extern int SetWindowTextW(
        nint window,
        string title);

    [DllImport(
        dllName: "gdi32.dll",
        ExactSpelling = true)]
    private static extern nint GetStockObject(
        int index);

    [DllImport(
        dllName: "gdi32.dll",
        ExactSpelling = true)]
    private static extern nint SelectObject(
        nint deviceContext,
        nint value);

    [DllImport(
        dllName: "gdi32.dll",
        ExactSpelling = true)]
    private static extern int SetBkMode(
        nint deviceContext,
        int mode);

    [DllImport(
        dllName: "gdi32.dll",
        ExactSpelling = true)]
    private static extern uint SetTextColor(
        nint deviceContext,
        uint color);

    [DllImport(
        dllName: "gdi32.dll",
        CharSet = CharSet.Unicode,
        ExactSpelling = true)]
    private static extern int TextOutW(
        nint deviceContext,
        int coordinateX,
        int coordinateY,
        string text,
        int count);

    [DllImport(
        dllName: "gdi32.dll",
        ExactSpelling = true)]
    private static extern int PatBlt(
        nint deviceContext,
        int coordinateX,
        int coordinateY,
        int width,
        int height,
        uint operation);

    [DllImport(
        dllName: "gdi32.dll",
        ExactSpelling = true)]
    private static extern int SetStretchBltMode(
        nint deviceContext,
        int mode);

    [DllImport(
        dllName: "gdi32.dll",
        ExactSpelling = true)]
    private static extern int StretchDIBits(
        nint deviceContext,
        int coordinateX,
        int coordinateY,
        int width,
        int height,
        int sourceX,
        int sourceY,
        int sourceWidth,
        int sourceHeight,
        void* pixels,
        PreviewBitmapHeader* header,
        uint usage,
        uint operation);
}
