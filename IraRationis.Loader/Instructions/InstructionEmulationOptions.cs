// /*
//  * @file InstructionEmulationOptions.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Loader\Instructions\InstructionEmulationOptions.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.Loader.Instructions;

public sealed record InstructionEmulationOptions(
    bool BatchClzero = false,
    bool ProfileInstructions = false,
    bool ResidentPageQueries = false)
{
    private const string BatchClzeroVariable = "IRX_VEH_BATCH_CLZERO";

    private const string ProfileInstructionsVariable = "IRX_VEH_PROFILE";

    private const string ResidentPageQueriesVariable = "IRX_VEH_RESIDENT_PAGE_QUERY";

    private const string EnabledValue = "1";

    public static InstructionEmulationOptions FromEnvironment(
        Func<string, string?>? readVariable = null)
    {
        readVariable ??= Environment.GetEnvironmentVariable;

        return new InstructionEmulationOptions(
            BatchClzero: readVariable(arg: BatchClzeroVariable) == EnabledValue,
            ProfileInstructions: readVariable(arg: ProfileInstructionsVariable) == EnabledValue,
            ResidentPageQueries: readVariable(arg: ResidentPageQueriesVariable) == EnabledValue);
    }
}
