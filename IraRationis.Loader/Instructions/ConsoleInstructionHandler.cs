// /*
//  * @file ConsoleInstructionHandler.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Loader\Instructions\ConsoleInstructionHandler.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IraRationis.Loader.Images;
using IraRationis.Loader.Instructions.Models;

namespace IraRationis.Loader.Instructions;

public sealed unsafe class ConsoleInstructionHandler : IDisposable
{
    private readonly delegate* unmanaged[Stdcall]<void> _disable;

    private bool _installed;

    public ConsoleInstructionHandler(
        IEnumerable<LoadedImage> images)
        : this(
            images: images,
            options: InstructionEmulationOptions.FromEnvironment())
    {
    }

    public ConsoleInstructionHandler(
        IEnumerable<LoadedImage> images,
        InstructionEmulationOptions options)
        : this(
            ranges: images
                .Select(
                    selector: image =>
                        new ConsoleInstructionHandlerImageRange(
                            start: image.BaseAddress,
                            end: checked(image.BaseAddress + image.Info.SizeOfImage)))
                .ToArray(),
            options: options)
    {
    }

    private ConsoleInstructionHandler(
        ConsoleInstructionHandlerImageRange[] ranges,
        InstructionEmulationOptions options)
    {
        var prepared = PreparedImageRanges.Normalize(originals: ranges);
        var nativeOptions = new NativeInstructionHandlerOptions(options: options);

        var path = Path.Combine(
            path1: AppContext.BaseDirectory,
            path2: "irx-native.dll");

        if (!File.Exists(path: path))
        {
            throw new FileNotFoundException(
                message: "Native VEH component not found. Build with the Visual Studio C++ workload installed.",
                fileName: path);
        }

        // Intentionally keep the native DLL loaded for the process lifetime.
        var module = NativeLibrary.Load(libraryPath: path);

        if (!NativeLibrary.TryGetExport(
                handle: module,
                name: "IrxInstallPreparedHandlerWithOptions",
                address: out var installAddress))
        {
            throw new EntryPointNotFoundException(
                message:
                $"Native VEH component is outdated: {path} does not export IrxInstallPreparedHandlerWithOptions. Rebuild and publish the managed and native components together.");
        }

        var install =
            (delegate* unmanaged[Stdcall]<ConsoleInstructionHandlerImageRange*, uint,
                ConsoleInstructionHandlerImageRange*, uint, NativeInstructionHandlerOptions*, uint>)installAddress;

        _disable = (delegate* unmanaged[Stdcall]<void>)NativeLibrary.GetExport(
            handle: module,
            name: "IrxDisableHandler");

        fixed (ConsoleInstructionHandlerImageRange* pointer = ranges)
        {
            fixed (ConsoleInstructionHandlerImageRange* index = prepared)
            {
                var error = install(
                    pointer,
                    (uint)ranges.Length,
                    index,
                    (uint)prepared.Length,
                    &nativeOptions);

                if (error != 0)
                {
                    throw new Win32Exception(
                        error: (int)error,
                        message: "Cannot register native CPU compatibility handler.");
                }
            }
        }

        _installed = true;
    }

    public void Dispose()
    {
        if (_installed)
        {
            _disable();

            _installed = false;
        }
    }

    public static void VerifyManagedExceptionDispatch()
    {
        PreparedImageRanges.Verify();

        // A non-executable dummy range: no instruction can be emulated by this probe.
        using var handler = new ConsoleInstructionHandler(
            ranges:
            [
                new ConsoleInstructionHandlerImageRange(
                    start: 1,
                    end: 2)
            ],
            options: new InstructionEmulationOptions());

        try
        {
            ThrowProbeException();
        }
        catch (InvalidOperationException exception) when (exception.Message == "VEH probe")
        {
            return;
        }

        throw new InvalidOperationException(message: "VEH probe did not catch the expected managed exception.");
    }

    [MethodImpl(methodImplOptions: MethodImplOptions.NoInlining)]
    private static void ThrowProbeException()
    {
        throw new InvalidOperationException(message: "VEH probe");
    }
}
