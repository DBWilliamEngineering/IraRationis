// /*
//  * @file DisruptiveRuntimeBridgeWriter.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\RuntimeBridge\DisruptiveRuntimeBridgeWriter.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Runtime.InteropServices;
using System.Text;

namespace IraRationis.Runtime.Tests.RuntimeBridge;

internal sealed class DisruptiveRuntimeBridgeWriter(
    bool throwOnWrite) : TextWriter
{
    internal int Writes
    {
        get;

        private set;
    }

    internal bool ThrowOnWrite
    {
        get;

        set;
    } = throwOnWrite;

    public override Encoding Encoding
    {
        get
        {
            return Encoding.UTF8;
        }
    }

    public override void WriteLine(
        string? value)
    {
        Writes++;
        Marshal.SetLastPInvokeError(error: 809);
        Marshal.SetLastSystemError(error: 919);

        if (ThrowOnWrite)
        {
            throw new IOException(message: "Authored runtime bridge diagnostic sink failure.");
        }
    }
}
