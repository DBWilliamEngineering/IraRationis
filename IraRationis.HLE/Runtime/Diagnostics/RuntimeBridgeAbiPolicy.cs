// /*
//  * @file RuntimeBridgeAbiPolicy.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.HLE\Runtime\Diagnostics\RuntimeBridgeAbiPolicy.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Security.Cryptography;

namespace IraRationis.HLE.Runtime.Diagnostics;

internal sealed class RuntimeBridgeAbiPolicy
{
    internal const string VerifiedSha256 = "38D212D8FC4F2723E2D0CAD88A0A78144D0E0CED9BCCE4A83468E7E90C6E88DF";

    // Export RVAs reported by the developer match 9656; private interfaces are not yet verified.
    internal const string Candidate9681Sha256 = "71D759205FB7991FE43B6C128D603DE2023DEF33C9399EDF3BEF5426F0010359";

    internal const string CandidateEnvironmentName = "IRX_RUNTIME_TEST_ABI_9681";

    private readonly bool _enableCandidate9681;

    private readonly string _modulePath;

    internal RuntimeBridgeAbiPolicy(
        string modulePath,
        string fingerprint,
        bool enableCandidate9681 = false)
    {
        _modulePath = modulePath;
        Fingerprint = fingerprint;
        _enableCandidate9681 = enableCandidate9681;
    }

    internal string Fingerprint
    {
        get;
    }

    internal bool Verified
    {
        get
        {
            return Fingerprint.Equals(
                value: VerifiedSha256,
                comparisonType: StringComparison.OrdinalIgnoreCase);
        }
    }

    internal bool Candidate9681Enabled
    {
        get
        {
            return _enableCandidate9681
                && Fingerprint.Equals(
                    value: Candidate9681Sha256,
                    comparisonType: StringComparison.OrdinalIgnoreCase);
        }
    }

    internal bool AdmittedForLocalServices
    {
        get
        {
            return Verified || Candidate9681Enabled;
        }
    }

    internal static RuntimeBridgeAbiPolicy Capture()
    {
        var path = Path.Combine(
            path1: Environment.SystemDirectory,
            path2: "xgameruntime.dll");

        try
        {
            using var file = new FileStream(
                path: path,
                mode: FileMode.Open,
                access: FileAccess.Read,
                share: FileShare.ReadWrite | FileShare.Delete);

            if (file.Length > 16 * 1024 * 1024)
            {
                return new RuntimeBridgeAbiPolicy(
                    modulePath: path,
                    fingerprint: "outsideDiagnosticSizeLimit");
            }

            // O(file bytes), once before guest execution; callbacks do not hash files.
            return new RuntimeBridgeAbiPolicy(
                modulePath: path,
                fingerprint: Convert.ToHexString(inArray: SHA256.HashData(source: file)),
                enableCandidate9681: Environment.GetEnvironmentVariable(variable: CandidateEnvironmentName) == "1");
        }
        catch
        {
            return new RuntimeBridgeAbiPolicy(
                modulePath: path,
                fingerprint: "unavailable");
        }
    }

    internal bool CanObserve(
        string modulePath,
        nint module,
        string export,
        nint target)
    {
        return Verified
            && MatchesExport(
                modulePath: modulePath,
                module: module,
                export: export,
                target: target);
    }

    internal bool CanBindLocalServices(
        string modulePath,
        nint module,
        string export,
        nint target)
    {
        return AdmittedForLocalServices
            && export == "QueryApiImpl"
            && MatchesExport(
                modulePath: modulePath,
                module: module,
                export: export,
                target: target);
    }

    private bool MatchesExport(
        string modulePath,
        nint module,
        string export,
        nint target)
    {
        var relativeAddress = ExportRva(export: export);

        return module != 0
            && target != 0
            && relativeAddress != 0
            && _modulePath.Equals(
                value: modulePath,
                comparisonType: StringComparison.OrdinalIgnoreCase)
            && (nuint)target >= (nuint)module
            && (nuint)target - (nuint)module == relativeAddress;
    }

    internal static nuint ExportRva(
        string export)
    {
        // These private x64 entry points were checked against host 10.0.26100.9656 and guest call sites.
        //TODO: Damon William William -> Revalidate the calling shapes and fingerprint before adding another host runtime build.
        return export switch
        {
            "InitializeApiImpl" => 0x17FB0,
            "InitializeApiImplEx" => 0x17FD0,
            "InitializeApiImplEx2" => 0x17FE0,
            "QueryApiImpl" => 0x185B0,
            var _ => 0
        };
    }
}
