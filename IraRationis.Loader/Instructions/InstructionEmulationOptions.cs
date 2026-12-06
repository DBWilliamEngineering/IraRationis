// SPDX-License-Identifier: GPL-3.0-or-later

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

    public static InstructionEmulationOptions FromEnvironment(Func<string, string?>? readVariable = null)
    {
        readVariable ??= Environment.GetEnvironmentVariable;

        return new InstructionEmulationOptions(
            readVariable(BatchClzeroVariable) == EnabledValue,
            readVariable(ProfileInstructionsVariable) == EnabledValue,
            readVariable(ResidentPageQueriesVariable) == EnabledValue);
    }
}
