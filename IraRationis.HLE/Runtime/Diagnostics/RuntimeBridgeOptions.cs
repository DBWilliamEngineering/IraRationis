// /*
//  * @file RuntimeBridgeOptions.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Diagnostics\RuntimeBridgeOptions.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

namespace IraRationis.HLE.Runtime.Diagnostics;

public sealed record RuntimeBridgeOptions(
    bool Enabled = false,
    int PerOperationLimit = 128)
{
    public static RuntimeBridgeOptions FromEnvironment(
        Func<string, string?>? readVariable = null)
    {
        readVariable ??= Environment.GetEnvironmentVariable;

        return new RuntimeBridgeOptions(Enabled: readVariable(arg: "IRX_RUNTIME_BRIDGE_TRACE") == "1");
    }
}
