// SPDX-License-Identifier: GPL-3.0-or-later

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

    public ConsoleInstructionHandler(IEnumerable<LoadedImage> images)
        : this(images, InstructionEmulationOptions.FromEnvironment())
    {
    }

    public ConsoleInstructionHandler(IEnumerable<LoadedImage> images, InstructionEmulationOptions options)
        : this(images.Select(image =>
            new ConsoleInstructionHandlerImageRange(image.BaseAddress,
                checked(image.BaseAddress + image.Info.SizeOfImage))).ToArray(), options)
    {
    }

    private ConsoleInstructionHandler(ConsoleInstructionHandlerImageRange[] ranges, InstructionEmulationOptions options)
    {
        var prepared = PreparedImageRanges.Normalize(ranges);
        var nativeOptions = new NativeInstructionHandlerOptions(options);
        var path = Path.Combine(AppContext.BaseDirectory, "irx-native.dll");

        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                "Native VEH component not found. Build with the Visual Studio C++ workload installed.", path);
        }

        // Intentionally keep the native DLL loaded for the process lifetime.
        var module = NativeLibrary.Load(path);

        if (!NativeLibrary.TryGetExport(module, "IrxInstallPreparedHandlerWithOptions", out var installAddress))
        {
            throw new EntryPointNotFoundException(
                $"Native VEH component is outdated: {path} does not export IrxInstallPreparedHandlerWithOptions. Rebuild and publish the managed and native components together.");
        }

        var install =
            (delegate* unmanaged[Stdcall]<ConsoleInstructionHandlerImageRange*, uint,
                ConsoleInstructionHandlerImageRange*, uint, NativeInstructionHandlerOptions*, uint>)installAddress;

        _disable = (delegate* unmanaged[Stdcall]<void>)NativeLibrary.GetExport(module, "IrxDisableHandler");

        fixed (ConsoleInstructionHandlerImageRange* pointer = ranges)
        fixed (ConsoleInstructionHandlerImageRange* index = prepared)
        {
            var error = install(pointer, (uint)ranges.Length, index, (uint)prepared.Length, &nativeOptions);

            if (error != 0)
            {
                throw new Win32Exception((int)error, "Cannot register native CPU compatibility handler.");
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
        using var handler = new ConsoleInstructionHandler([new ConsoleInstructionHandlerImageRange(1, 2)],
            new InstructionEmulationOptions());

        try
        {
            ThrowProbeException();
        }
        catch (InvalidOperationException exception) when (exception.Message == "VEH probe")
        {
            return;
        }

        throw new InvalidOperationException("VEH probe did not catch the expected managed exception.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowProbeException()
    {
        throw new InvalidOperationException("VEH probe");
    }
}
