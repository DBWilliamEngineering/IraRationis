// /*
//  * @file RuntimeBridgeAbiPolicyTests.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\RuntimeBridge\RuntimeBridgeAbiPolicyTests.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.HLE.Runtime.Diagnostics;

namespace IraRationis.Runtime.Tests.RuntimeBridge;

internal static class RuntimeBridgeAbiPolicyTests
{
    internal static void Run()
    {
        const string modulePath = @"C:\Windows\System32\xgameruntime.dll";
        const string fingerprint = "38D212D8FC4F2723E2D0CAD88A0A78144D0E0CED9BCCE4A83468E7E90C6E88DF";

        var policy = new RuntimeBridgeAbiPolicy(
            modulePath: modulePath,
            fingerprint: fingerprint);

        var unverified = new RuntimeBridgeAbiPolicy(
            modulePath: modulePath,
            fingerprint: new string(
                c: '0',
                count: 64));

        var missing = new RuntimeBridgeAbiPolicy(
            modulePath: modulePath,
            fingerprint: "unavailable");

        nint module = 0x10000000;

        var exports = new (string Name, int Offset)[]
        {
            ("InitializeApiImpl", 0x17FB0),
            ("InitializeApiImplEx", 0x17FD0),
            ("InitializeApiImplEx2", 0x17FE0),
            ("QueryApiImpl", 0x185B0)
        };

        Require(
            condition: policy.Verified && !unverified.Verified && !missing.Verified,
            message: "Private-runtime observation must require the explicitly verified fingerprint.");

        var candidateDisabled = new RuntimeBridgeAbiPolicy(
            modulePath: modulePath,
            fingerprint: RuntimeBridgeAbiPolicy.Candidate9681Sha256);

        var candidate = new RuntimeBridgeAbiPolicy(
            modulePath: modulePath,
            fingerprint: RuntimeBridgeAbiPolicy.Candidate9681Sha256,
            enableCandidate9681: true);

        var unknownOptIn = new RuntimeBridgeAbiPolicy(
            modulePath: modulePath,
            fingerprint: new string(
                c: '0',
                count: 64),
            enableCandidate9681: true);

        var query = module + 0x185B0;

        Require(
            condition: !candidateDisabled.AdmittedForLocalServices
            && !candidate.Verified
            && candidate.AdmittedForLocalServices
            && !unknownOptIn.AdmittedForLocalServices,
            message: "The 9681 candidate requires explicit opt-in and does not become verified.");

        Require(
            condition: policy.CanBindLocalServices(
                modulePath: modulePath,
                module: module,
                export: "QueryApiImpl",
                target: query)
            && candidate.CanBindLocalServices(
                modulePath: modulePath,
                module: module,
                export: "QueryApiImpl",
                target: query)
            && !candidateDisabled.CanBindLocalServices(
                modulePath: modulePath,
                module: module,
                export: "QueryApiImpl",
                target: query)
            && !unknownOptIn.CanBindLocalServices(
                modulePath: modulePath,
                module: module,
                export: "QueryApiImpl",
                target: query)
            && !candidate.CanObserve(
                modulePath: modulePath,
                module: module,
                export: "QueryApiImpl",
                target: query),
            message: "Candidate admission permits only local binding, not verified private observation.");

        Require(
            condition: !candidate.CanBindLocalServices(
                modulePath: modulePath,
                module: module,
                export: "QueryApiImpl",
                target: query + 1)
            && !candidate.CanBindLocalServices(
                modulePath: @"C:\authored\xgameruntime.dll",
                module: module,
                export: "QueryApiImpl",
                target: query)
            && !candidate.CanBindLocalServices(
                modulePath: modulePath,
                module: module,
                export: "InitializeApiImpl",
                target: module + 0x17FB0),
            message: "Candidate admission preserves module path, query export and RVA checks.");

        foreach (var export in exports)
        {
            var target = module + export.Offset;

            Require(
                condition: policy.CanObserve(
                    modulePath: modulePath,
                    module: module,
                    export: export.Name,
                    target: target),
                message: "The verified runtime and exact export RVA must permit the corresponding private observer.");

            Require(
                condition: new RuntimeBridgeAbiPolicy(
                        modulePath: modulePath,
                        fingerprint: fingerprint.ToLowerInvariant())
                    .CanObserve(
                        modulePath: modulePath.ToUpperInvariant(),
                        module: module,
                        export: export.Name,
                        target: target),
                message: "Fingerprint and Windows path casing must not reject the same verified runtime.");

            Require(
                condition: !unverified.CanObserve(
                    modulePath: modulePath,
                    module: module,
                    export: export.Name,
                    target: target)
                && !missing.CanObserve(
                    modulePath: modulePath,
                    module: module,
                    export: export.Name,
                    target: target),
                message: "Unknown and unavailable runtime builds must retain their original exports.");

            Require(
                condition: !policy.CanObserve(
                    modulePath: @"C:\authored\xgameruntime.dll",
                    module: module,
                    export: export.Name,
                    target: target),
                message: "The same module name outside the captured System32 path must remain unwrapped.");

            Require(
                condition: !policy.CanObserve(
                    modulePath: modulePath,
                    module: module,
                    export: export.Name,
                    target: target + 1)
                && !policy.CanObserve(
                    modulePath: modulePath,
                    module: module,
                    export: export.Name,
                    target: module - 1),
                message: "An export with a mismatched or underflowing relative address must remain unwrapped.");

            Require(
                condition: !policy.CanObserve(
                    modulePath: modulePath,
                    module: 0,
                    export: export.Name,
                    target: target)
                && !policy.CanObserve(
                    modulePath: modulePath,
                    module: module,
                    export: export.Name,
                    target: 0),
                message: "Null module and export addresses must not satisfy private ABI verification.");

            Require(
                condition: !policy.CanObserve(
                    modulePath: modulePath,
                    module: module,
                    export: export.Name.ToLowerInvariant(),
                    target: target),
                message: "Private export names must retain case-sensitive symbol identity.");
        }

        foreach (var export in new[] { "XErrorReport", "UninitializeApiImpl", "XUserAddAsync", "Unknown" })
        {
            Require(
                condition: !policy.CanObserve(
                    modulePath: modulePath,
                    module: module,
                    export: export,
                    target: module + 0x17FB0),
                message: "Exports outside the verified private calling shapes must remain unwrapped.");
        }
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
