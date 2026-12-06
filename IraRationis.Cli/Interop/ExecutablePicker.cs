// /*
//  * @file ExecutablePicker.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Cli\Interop\ExecutablePicker.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:38
//  */

using System.Runtime.InteropServices;
using IraRationis.Cli.Interop.Models;

namespace IraRationis.Cli.Interop;

internal static unsafe partial class ExecutablePicker
{
    private const uint Explorer = 0x00080000;

    private const uint FileMustExist = 0x00001000;

    private const uint PathMustExist = 0x00000800;

    private const uint NoChangeDirectory = 0x00000008;

    private const int BufferLength = 32768;

    internal static string? Select()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(message: "Executable selection requires Windows.");
        }

        var buffer = new char[BufferLength];

        const string filter = "Executable files (*.exe)\0*.exe\0\0";
        const string title = "Ira Rationis | Select the title executable";

        fixed (char* file = buffer, filterPointer = filter, titlePointer = title)
        {
            var options = new OpenFileName
            {
                Size = (uint)sizeof(OpenFileName),
                Owner = 0,
                Instance = 0,
                Filter = filterPointer,
                CustomFilter = null,
                MaxCustomFilter = 0,
                FilterIndex = 1,
                File = file,
                MaxFile = BufferLength,
                FileTitle = null,
                MaxFileTitle = 0,
                InitialDirectory = null,
                Title = titlePointer,
                Flags = Explorer | FileMustExist | PathMustExist | NoChangeDirectory,
                FileOffset = 0,
                FileExtension = 0,
                DefaultExtension = null,
                CustomData = 0,
                Hook = 0,
                TemplateName = null,
                Reserved = 0,
                ReservedValue = 0,
                ExtendedFlags = 0
            };

            if (GetOpenFileNameW(options: &options) == 0)
            {
                var error = CommDlgExtendedError();

                return error != 0
                    ? throw new InvalidOperationException(message: $"Windows file selection failed (0x{error:X8}).")
                    : null;
            }

            var path = new string(value: file);

            if (!File.Exists(path: path)
                || !string.Equals(
                    a: Path.GetExtension(path: path),
                    b: ".exe",
                    comparisonType: StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException(message: "Select an existing executable file.");
            }

            return path;
        }
    }

    [LibraryImport(libraryName: "comdlg32.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial int GetOpenFileNameW(
        OpenFileName* options);

    [LibraryImport(libraryName: "comdlg32.dll"), DefaultDllImportSearchPaths(paths: DllImportSearchPath.System32)]
    private static partial uint CommDlgExtendedError();
}
