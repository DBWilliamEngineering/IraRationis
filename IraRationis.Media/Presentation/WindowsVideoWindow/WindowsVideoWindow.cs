// /*
//  * @file WindowsVideoWindow.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Media\Presentation\WindowsVideoWindow\WindowsVideoWindow.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.Media.Presentation.Models;

namespace IraRationis.Media.Presentation.WindowsVideoWindow;

/// <summary>Thread-affine Win32 software presenter for decoded BGRA frames.</summary>
internal sealed unsafe partial class WindowsVideoWindow : IDisposable
{
    private readonly string _className = $"IRX-Media-{Guid.NewGuid():N}";

    private readonly int _height;

    private readonly nint _instance;

    private readonly int _width;

    private bool _registered;

    private nint _window;

    internal WindowsVideoWindow(
        int width,
        int height)
    {
        _width = width;

        _height = height;

        _instance = GetModuleHandle(name: null);

        fixed (char* name = _className)
        {
            var windowClass = new VideoWindowClass
            {
                Procedure = (nint)(delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nint>)&WindowProc,
                Instance = _instance,
                ClassName = (nint)name
            };

            if (RegisterClass(windowClass: &windowClass) == 0)
            {
                throw new Win32Exception(error: Marshal.GetLastPInvokeError());
            }
        }

        _registered = true;

        try
        {
            _window = CreateWindowEx(
                exStyle: 0,
                className: _className,
                title: "Ira Rationis | Media playback",
                style: 0x10CF0000,
                coordinateX: unchecked((int)0x80000000),
                coordinateY: unchecked((int)0x80000000),
                width: 960,
                height: 580,
                parent: 0,
                menu: 0,
                instance: _instance,
                param: 0);

            if (_window == 0)
            {
                throw new Win32Exception(error: Marshal.GetLastPInvokeError());
            }
        }
        catch
        {
            Dispose();

            throw;
        }
    }

    public void Dispose()
    {
        if (_window != 0)
        {
            DestroyWindow(hwnd: _window);

            _window = 0;
        }

        if (_registered)
        {
            UnregisterClass(
                name: _className,
                instance: _instance);

            _registered = false;
        }
    }

    internal bool Pump()
    {
        while (PeekMessage(
                   message: out var message,
                   hwnd: _window,
                   min: 0,
                   max: 0,
                   remove: 1)
               != 0)
        {
            if (message.Message is 0x0010 or 0x0012 || (message.Message == 0x0100 && message.WParam == 27))
            {
                return false;
            }

            TranslateMessage(message: &message);

            DispatchMessage(message: &message);
        }

        return IsWindow(hwnd: _window) != 0;
    }

    internal bool Draw(
        ReadOnlySpan<byte> pixels)
    {
        if (GetClientRect(
                hwnd: _window,
                rect: out var rect)
            == 0)
        {
            throw new Win32Exception(error: Marshal.GetLastPInvokeError());
        }

        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;

        if (width <= 0 || height <= 0 || IsIconic(hwnd: _window) != 0)
        {
            return false;
        }

        var scale = Math.Min(
            val1: width / (double)_width,
            val2: height / (double)_height);

        var scaledWidth = Math.Max(
            val1: 1,
            val2: (int)(_width * scale));

        var scaledHeight = Math.Max(
            val1: 1,
            val2: (int)(_height * scale));

        var coordinateX = (width - scaledWidth) / 2;
        var coordinateY = (height - scaledHeight) / 2;
        var deviceContext = GetDc(hwnd: _window);

        if (deviceContext == 0)
        {
            throw new Win32Exception(error: Marshal.GetLastPInvokeError());
        }

        try
        {
            // Clear only the letterbox bars, not the video rectangle.
            if (coordinateX > 0 || width - coordinateX - scaledWidth > 0)
            {
                PatBlt(
                    deviceContext: deviceContext,
                    coordinateX: 0,
                    coordinateY: 0,
                    width: coordinateX,
                    height: height,
                    rop: 0x42);

                PatBlt(
                    deviceContext: deviceContext,
                    coordinateX: coordinateX + scaledWidth,
                    coordinateY: 0,
                    width: width - coordinateX - scaledWidth,
                    height: height,
                    rop: 0x42);
            }

            if (coordinateY > 0 || height - coordinateY - scaledHeight > 0)
            {
                PatBlt(
                    deviceContext: deviceContext,
                    coordinateX: 0,
                    coordinateY: 0,
                    width: width,
                    height: coordinateY,
                    rop: 0x42);

                PatBlt(
                    deviceContext: deviceContext,
                    coordinateX: 0,
                    coordinateY: coordinateY + scaledHeight,
                    width: width,
                    height: height - coordinateY - scaledHeight,
                    rop: 0x42);
            }

            var info = new VideoBitmapHeader
                { Size = 40, Width = _width, Height = -_height, Planes = 1, BitCount = 32 };

            fixed (byte* data = pixels)
            {
                var lines = StretchDiBits(
                    deviceContext: deviceContext,
                    coordinateX: coordinateX,
                    coordinateY: coordinateY,
                    width: scaledWidth,
                    height: scaledHeight,
                    sourceX: 0,
                    sourceY: 0,
                    sourceWidth: _width,
                    sourceHeight: _height,
                    data: data,
                    info: &info,
                    usage: 0,
                    rop: 0x00CC0020);

                if (lines == 0 || lines == -1)
                {
                    throw new InvalidOperationException(message: "StretchDIBits failed.");
                }
            }

            return true;
        }
        finally
        {
            ReleaseDc(
                hwnd: _window,
                deviceContext: deviceContext);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WindowProc(
        nint hwnd,
        uint message,
        nuint wParam,
        nint lParam)
    {
        return message == 0x0014
            ? 1
            : DefWindowProc(
                hwnd: hwnd,
                message: message,
                wParam: wParam,
                lParam: lParam);
    }

    [LibraryImport(
         libraryName: "kernel32.dll",
         EntryPoint = "GetModuleHandleW",
         SetLastError = true,
         StringMarshalling = StringMarshalling.Utf16), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nint GetModuleHandle(
        string? name);

    [LibraryImport(
         libraryName: "user32.dll",
         EntryPoint = "RegisterClassW",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial ushort RegisterClass(
        VideoWindowClass* windowClass);

    [LibraryImport(
         libraryName: "user32.dll",
         EntryPoint = "UnregisterClassW",
         SetLastError = true,
         StringMarshalling = StringMarshalling.Utf16), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int UnregisterClass(
        string name,
        nint instance);

    [LibraryImport(
         libraryName: "user32.dll",
         EntryPoint = "CreateWindowExW",
         SetLastError = true,
         StringMarshalling = StringMarshalling.Utf16), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nint CreateWindowEx(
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
        nint param);

    [LibraryImport(
         libraryName: "user32.dll",
         EntryPoint = "DefWindowProcW",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nint DefWindowProc(
        nint hwnd,
        uint message,
        nuint wParam,
        nint lParam);

    [LibraryImport(
         libraryName: "user32.dll",
         EntryPoint = "PeekMessageW",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int PeekMessage(
        out VideoWindowMessage message,
        nint hwnd,
        uint min,
        uint max,
        uint remove);

    [LibraryImport(
         libraryName: "user32.dll",
         EntryPoint = "TranslateMessage",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int TranslateMessage(
        VideoWindowMessage* message);

    [LibraryImport(
         libraryName: "user32.dll",
         EntryPoint = "DispatchMessageW",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nint DispatchMessage(
        VideoWindowMessage* message);

    [LibraryImport(
         libraryName: "user32.dll",
         EntryPoint = "IsWindow",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int IsWindow(
        nint hwnd);

    [LibraryImport(
         libraryName: "user32.dll",
         EntryPoint = "IsIconic",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int IsIconic(
        nint hwnd);

    [LibraryImport(
         libraryName: "user32.dll",
         EntryPoint = "GetClientRect",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int GetClientRect(
        nint hwnd,
        out VideoWindowRect rect);

    [LibraryImport(
         libraryName: "user32.dll",
         EntryPoint = "GetDC",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial nint GetDc(
        nint hwnd);

    [LibraryImport(
         libraryName: "user32.dll",
         EntryPoint = "ReleaseDC",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int ReleaseDc(
        nint hwnd,
        nint deviceContext);

    [LibraryImport(
         libraryName: "user32.dll",
         EntryPoint = "DestroyWindow",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int DestroyWindow(
        nint hwnd);

    [LibraryImport(
         libraryName: "gdi32.dll",
         EntryPoint = "PatBlt",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int PatBlt(
        nint deviceContext,
        int coordinateX,
        int coordinateY,
        int width,
        int height,
        uint rop);

    [LibraryImport(
         libraryName: "gdi32.dll",
         EntryPoint = "StretchDIBits",
         SetLastError = true), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int StretchDiBits(
        nint deviceContext,
        int coordinateX,
        int coordinateY,
        int width,
        int height,
        int sourceX,
        int sourceY,
        int sourceWidth,
        int sourceHeight,
        byte* data,
        VideoBitmapHeader* info,
        uint usage,
        uint rop);
}
