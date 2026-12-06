// /*
//  * @file PresentationProbeWindow.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Graphics\Presentation\PresentationProbeWindow.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:39
//  */

/*
 * @file        PresentationProbeWindow.cs
 * @description Owns the synthetic presentation probe window on the calling thread.
 * @author      Damon William
 * @date        2026-11-27
 *
 * See the repository license and attribution notices.
 */

using System.Runtime.InteropServices;
using TerraFX.Interop.Windows;
using Win32 = TerraFX.Interop.Windows.Windows;

namespace IraRationis.Graphics.Presentation;

internal sealed unsafe class PresentationProbeWindow : IDisposable
{
    private const string ClassName = "IrxPresentationProbe";

    private const string Title = "Ira Rationis | First Light | Synthetic frame probe";

    private const int SystemArrowCursorId = 32512;

    private const int DefaultWindowCoordinate = int.MinValue;

    private HINSTANCE _instance;

    private bool _ownsClass;

    internal HWND Handle
    {
        get;

        private set;
    }

    internal bool IsOpen
    {
        get
        {
            return Handle != default(HWND) && Win32.IsWindow(hWnd: Handle);
        }
    }

    public void Dispose()
    {
        if (IsOpen)
        {
            _ = Win32.DestroyWindow(hWnd: Handle);
        }

        Handle = default(HWND);

        if (_ownsClass)
        {
            fixed (char* className = ClassName)
            {
                _ = Win32.UnregisterClassW(
                    lpClassName: className,
                    hInstance: _instance);
            }

            _ownsClass = false;
        }
    }

    internal int Create(
        int width,
        int height)
    {
        _instance = Win32.GetModuleHandleW(lpModuleName: null);

        fixed (char* className = ClassName, title = Title)
        {
            var windowClass = new WNDCLASSW
            {
                lpfnWndProc = &WindowProcedure,
                hInstance = _instance,
                hCursor = Win32.LoadCursorW(
                    hInstance: default(HINSTANCE),
                    lpCursorName: (char*)SystemArrowCursorId),
                lpszClassName = className
            };

            _ownsClass = RegisterClassW(windowClass: &windowClass) != 0;

            if (!_ownsClass)
            {
                var error = (uint)Marshal.GetLastPInvokeError();

                if (error != ERROR.ERROR_CLASS_ALREADY_EXISTS)
                {
                    return Win32.HRESULT_FROM_WIN32(x: error);
                }
            }

            const uint style = WS.WS_OVERLAPPED | WS.WS_CAPTION | WS.WS_SYSMENU | WS.WS_MINIMIZEBOX;
            var dimensions = new RECT { right = width, bottom = height };

            _ = Win32.AdjustWindowRect(
                lpRect: &dimensions,
                dwStyle: style,
                bMenu: false);

            Handle = CreateWindowExW(
                extendedStyle: 0,
                className: className,
                title: title,
                style: style,
                coordinateX: DefaultWindowCoordinate,
                coordinateY: DefaultWindowCoordinate,
                width: dimensions.right - dimensions.left,
                height: dimensions.bottom - dimensions.top,
                parent: default(HWND),
                menu: default(HMENU),
                instance: _instance,
                parameter: null);

            if (Handle == default(HWND))
            {
                return Marshal.GetHRForLastWin32Error();
            }
        }

        _ = Win32.ShowWindow(
            hWnd: Handle,
            nCmdShow: SW.SW_SHOW);

        return 0;
    }

    internal void ProcessMessages()
    {
        var message = default(MSG);

        while (Win32.PeekMessageW(
                   lpMsg: &message,
                   hWnd: default(HWND),
                   wMsgFilterMin: 0,
                   wMsgFilterMax: 0,
                   wRemoveMsg: PM.PM_REMOVE))
        {
            _ = Win32.TranslateMessage(lpMsg: &message);
            _ = Win32.DispatchMessageW(lpMsg: &message);
        }
    }

    [UnmanagedCallersOnly]
    private static LRESULT WindowProcedure(
        HWND window,
        uint message,
        WPARAM wordParameter,
        LPARAM longParameter)
    {
        if (message == WM.WM_CLOSE)
        {
            _ = Win32.DestroyWindow(hWnd: window);

            return default(LRESULT);
        }

        return Win32.DefWindowProcW(
            hWnd: window,
            Msg: message,
            wParam: wordParameter,
            lParam: longParameter);
    }

    [DllImport(
         dllName: "user32.dll",
         ExactSpelling = true,
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static extern ushort RegisterClassW(
        WNDCLASSW* windowClass);

    [DllImport(
         dllName: "user32.dll",
         ExactSpelling = true,
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static extern HWND CreateWindowExW(
        uint extendedStyle,
        char* className,
        char* title,
        uint style,
        int coordinateX,
        int coordinateY,
        int width,
        int height,
        HWND parent,
        HMENU menu,
        HINSTANCE instance,
        void* parameter);
}
