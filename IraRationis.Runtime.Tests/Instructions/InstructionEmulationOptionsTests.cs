// /*
//  * @file InstructionEmulationOptionsTests.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Instructions\InstructionEmulationOptionsTests.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;
using IraRationis.Loader.Instructions;
using IraRationis.Loader.Instructions.Models;

namespace IraRationis.Runtime.Tests.Instructions;

internal static class InstructionEmulationOptionsTests
{
    internal static void Run()
    {
        Require(
            condition: InstructionEmulationOptions.FromEnvironment(readVariable: _ => null)
            == new InstructionEmulationOptions(),
            message: "Instruction emulation options must default to disabled.");

        foreach (var disabledValue in new[] { string.Empty, "0", "true", "01", "1 ", " 1" })
        {
            Require(
                condition: InstructionEmulationOptions.FromEnvironment(readVariable: _ => disabledValue)
                == new InstructionEmulationOptions(),
                message: "Instruction emulation switches must require the exact value 1.");
        }

        for (var expectedFlags = 0U; expectedFlags < 8; expectedFlags++)
        {
            var variables = new Dictionary<string, string?>
            {
                [key: "IRX_VEH_BATCH_CLZERO"] = (expectedFlags & 1) != 0
                    ? "1"
                    : null,
                [key: "IRX_VEH_PROFILE"] = (expectedFlags & 2) != 0
                    ? "1"
                    : null,
                [key: "IRX_VEH_RESIDENT_PAGE_QUERY"] = (expectedFlags & 4) != 0
                    ? "1"
                    : null
            };

            var options = InstructionEmulationOptions.FromEnvironment(readVariable: name => variables[key: name]);
            var nativeOptions = new NativeInstructionHandlerOptions(options: options);

            Require(
                condition: nativeOptions.Size == 8 && nativeOptions.Flags == expectedFlags,
                message: "Instruction emulation switches must remain independent in the native ABI.");
        }

        Require(
            condition: Marshal.SizeOf<NativeInstructionHandlerOptions>() == 8
            && Marshal.OffsetOf<NativeInstructionHandlerOptions>(
                fieldName: nameof(NativeInstructionHandlerOptions.Size))
            == 0
            && Marshal.OffsetOf<NativeInstructionHandlerOptions>(
                fieldName: nameof(NativeInstructionHandlerOptions.Flags))
            == 4,
            message: "Native instruction handler options must use the 8-byte ABI.");

        Require(
            condition: Marshal.SizeOf<WritableCacheLineProbeResult>() == 32,
            message: "Writable cache-line probe results must use the 32-byte ABI.");

        var resultFields = new[]
        {
            nameof(WritableCacheLineProbeResult.Size),
            nameof(WritableCacheLineProbeResult.Cleared),
            nameof(WritableCacheLineProbeResult.ResidentPageQueries),
            nameof(WritableCacheLineProbeResult.ResidentPageHits),
            nameof(WritableCacheLineProbeResult.RegionQueries),
            nameof(WritableCacheLineProbeResult.AccessFaulted),
            nameof(WritableCacheLineProbeResult.ValidatedEnd)
        };

        for (var fieldIndex = 0; fieldIndex < resultFields.Length; fieldIndex++)
        {
            Require(
                condition: Marshal.OffsetOf<WritableCacheLineProbeResult>(fieldName: resultFields[fieldIndex])
                == fieldIndex * 4,
                message: $"Unexpected native probe result offset: {resultFields[fieldIndex]}.");
        }

        Console.WriteLine(value: "Instruction emulation options and native probe ABI contracts passed.");
    }

    private static void Require(
        bool condition,
        string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: message);
        }
    }
}
