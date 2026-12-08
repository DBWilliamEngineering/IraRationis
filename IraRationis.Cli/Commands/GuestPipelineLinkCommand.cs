using System.Security.Cryptography;
using IraRationis.Graphics.Shaders.Models;
using GraphicsDevice = IraRationis.Graphics.ConsoleGraphicsDevice.ConsoleGraphicsDevice;

namespace IraRationis.Cli.Commands;

/// <summary>Links captured guest definitions against verified local root/container identities and preparation reports.</summary>
internal static class GuestPipelineLinkCommand
{
    private const long MaximumBlobBytes = 64L * 1024 * 1024;

    private const int MaximumStatusRows = 131072;

    private const int LinkProgressInterval = 1024;

    internal static int Execute(
        string inventory,
        string preparationReport,
        TextWriter report,
        bool materializeStores = false,
        bool materializeRaster = false)
    {
        inventory = Path.GetFullPath(path: inventory);

        var directory = Path.Combine(
            path1: inventory,
            path2: "guest-pipelines");

        if (!Directory.Exists(path: directory))
        {
            report.WriteLine(
                value: "[guest-pipeline-link] No observed guest definitions. Capture title creation calls first.");

            return 3;
        }

        var materializeNative = materializeStores || materializeRaster;
        var status = ReadStatuses(report: preparationReport);
        var verified = new Dictionary<(string Hash, string Extension), bool>();
        var total = 0;
        var linked = 0;
        var prepared = 0;
        var invalid = 0;
        var missing = 0;
        var nativeReady = 0;
        var rasterReady = 0;
        var rasterRefused = 0;
        var vertexCandidates = new Dictionary<string, bool>(StringComparer.Ordinal);
        var pixelCandidates = new Dictionary<string, bool>(StringComparer.Ordinal);
        var nativeRefused = 0;
        report.WriteLine(value: "identity\tkind\tstages\tstatus");

        foreach (var path in Directory.EnumerateFiles(
                     path: directory,
                     searchPattern: "*.irxguestpso",
                     enumerationOptions: new EnumerationOptions
                     {
                         RecurseSubdirectories = true,
                         MaxRecursionDepth = 1,
                         AttributesToSkip = FileAttributes.ReparsePoint,
                         IgnoreInaccessible = false
                     }))
        {
            if (++total > GuestPipelineDefinition.MaximumDefinitions)
            {
                throw new InvalidDataException(message: "Guest pipeline link inventory exceeds capture bounds.");
            }

            try
            {
                var definition = GuestPipelineDefinition.Decode(data: GuestPipelineDefinition.ReadVerified(path: path));

                var root = Verify(
                    identity: definition.Root,
                    extension: ".root.bin");

                var dependencies = root;
                var ready = true;

                foreach (var stage in definition.Stages)
                {
                    dependencies &= Verify(
                        identity: stage.Container,
                        extension: ".cdxil");

                    ready &= status.TryGetValue(
                            key: stage.Container,
                            value: out var stageStatus)
                        && stageStatus == "bytecode-ready";
                }

                string state;

                if (!definition.Complete)
                {
                    state = "incomplete-guest-definition";
                    missing++;
                }
                else if (!dependencies)
                {
                    state = "missing-or-corrupt-dependency";
                    missing++;
                }
                else
                {
                    linked++;

                    if (ready)
                    {
                        prepared++;
                        state = "bytecode-dependencies-ready-host-link-not-validated";

                        // No guest stream or extension state is silently discarded.
                        // This materializer is only the compute store ABI supported by
                        // the live dispatch path. Graphics and mesh remain pending.
                        if (materializeStores && definition.Compute && !definition.Stream
                            && definition.Extensions == 0 && definition.Stages is [{ Stage: 0 } compute]
                            && definition.State.Length == 0 && definition.Input.Length == 0)
                        {
                            var result = GraphicsDevice.PrepareGuestStorePipeline(
                                ReadDependency(compute.Container, ".cdxil"),
                                ReadDependency(definition.Root, ".root.bin"), report);
                            if (result == "native-ready")
                            {
                                nativeReady++;
                                state = "native-store-pso-ready-live-binding-pending";
                            }
                            else if (result != "not-admitted")
                            {
                                nativeRefused++;
                                state = "native-store-pso-refused:" + result;
                            }
                        }
                    }
                    else
                    {
                        state = "guest-linked-translation-pending";
                    }

                    // Root-dependent vertex bytecode can only be compiled from the
                    // complete pair. Do not require the rootless corpus report to
                    // claim it ready before we attempt a real materialization.
                    if (materializeRaster && !definition.Compute && definition.Stream
                        && definition.Extensions == 0 && definition.Input.Length == 0
                        && definition.Stages is [{ Stage: 1 } vertex, { Stage: 2 } pixel]
                        && IsRasterCandidate(vertex.Container, vertexCandidates, true)
                        && IsRasterCandidate(pixel.Container, pixelCandidates, false))
                    {
                        var result = GraphicsDevice.PrepareGuestRasterPipeline(definition,
                            ReadDependency(vertex.Container, ".cdxil"),
                            ReadDependency(pixel.Container, ".cdxil"),
                            ReadDependency(definition.Root, ".root.bin"), report);
                        if (result == "native-ready")
                        {
                            rasterReady++;
                            if (!ready)
                            {
                                prepared++;
                            }
                            state = "native-raster-pso-ready-live-binding-pending";
                        }
                        else
                        {
                            rasterRefused++;
                            state = "native-raster-pso-refused:" + result;
                        }
                    }
                }

                report.WriteLine(
                    value:
                    $"{Path.GetFileNameWithoutExtension(path: path)}\t{(definition.Compute ? "compute" : "graphics")}\t{definition.Stages.Length}\t{state}");
            }
            catch (Exception exception) when (exception is InvalidDataException
                                                  or IOException
                                                  or UnauthorizedAccessException
                                                  or ArgumentException)
            {
                invalid++;

                report.WriteLine(
                    value:
                    $"{Path.GetFileNameWithoutExtension(path: path)}\tunknown\t0\tinvalid-definition:{exception.GetType().Name}");
            }

            if (total % LinkProgressInterval == 0)
            {
                report.WriteLine(
                    value:
                    $"[guest-pipeline-link] scanned={total}; guest-linked={linked}; bytecode-dependencies-ready={prepared}; missing={missing}; invalid={invalid}; native-PSOs={(materializeNative ? "partial-store-and-raster-materialization" : "not-measured")}");

                report.Flush();
            }
        }

        report.WriteLine(
            value:
            $"[guest-pipeline-link] observed={total}; guest-linked={linked}; bytecode-dependencies-ready={prepared}; missing={missing}; invalid={invalid}; native-PSOs={(materializeNative ? "partial-store-and-raster-materialization" : "not-measured")}; title-coverage=unknown");

        if (materializeStores)
        {
            report.WriteLine($"[guest-store-materialize] observed={total}; native-ready={nativeReady}; refused={nativeRefused}; other-pending={total - nativeReady - nativeRefused}; GPU-executed=not-measured");
        }

        if (materializeNative)
        {
            report.WriteLine($"[guest-raster-materialize] native-ready={rasterReady}; refused={rasterRefused}; GPU-executed=not-measured");
            report.WriteLine($"[guest-native-materialize] observed={total}; native-ready={nativeReady + rasterReady}; refused={nativeRefused + rasterRefused}; other-pending={total - nativeReady - rasterReady - nativeRefused - rasterRefused}; compute-ready={nativeReady}; raster-ready={rasterReady}; GPU-executed=not-measured");
        }
        return total > 0 && prepared == total && invalid == 0 && missing == 0
            && (!materializeNative || nativeReady + rasterReady == total)
            ? 0
            : 1;

        bool IsRasterCandidate(string identity, Dictionary<string, bool> candidates, bool vertex)
        {
            if (candidates.TryGetValue(identity, out var candidate))
            {
                return candidate;
            }
            var bytes = ReadDependency(identity, ".cdxil");
            candidate = vertex ? GraphicsDevice.IsGuestRasterVertexCandidate(bytes)
                : GraphicsDevice.IsGuestRasterPixelCandidate(bytes);
            candidates.Add(identity, candidate);
            return candidate;
        }

        byte[] ReadDependency(string identity, string extension)
        {
            // The first pass checks all references. Recheck the bytes actually handed
            // to the compiler, so replacement between verification and read is refused.
            var file = Path.Combine(inventory, identity + extension);
            using var input = File.OpenRead(file);
            if (input.Length is <= 0 or > MaximumBlobBytes)
            {
                throw new InvalidDataException("Guest dependency extent changed.");
            }
            var bytes = new byte[checked((int)input.Length)];
            input.ReadExactly(bytes);
            if (Convert.ToHexString(SHA256.HashData(bytes)) != identity)
            {
                throw new InvalidDataException("Guest dependency changed during materialization.");
            }
            return bytes;
        }

        bool Verify(
            string identity,
            string extension)
        {
            var key = (identity, extension);

            if (verified.TryGetValue(
                    key: key,
                    value: out var existing))
            {
                return existing;
            }

            var file = Path.Combine(
                path1: inventory,
                path2: identity + extension);

            var valid = false;

            if (File.Exists(path: file))
            {
                var info = new FileInfo(fileName: file);

                if (info.Length is > 0 and <= MaximumBlobBytes && (info.Attributes & FileAttributes.ReparsePoint) == 0)
                {
                    using var input = File.OpenRead(path: file);
                    valid = Convert.ToHexString(inArray: SHA256.HashData(source: input)) == identity;
                }
            }

            verified.Add(
                key: key,
                value: valid);

            return valid;
        }
    }

    private static Dictionary<string, string> ReadStatuses(
        string report)
    {
        var result = new Dictionary<string, string>(comparer: StringComparer.Ordinal);
        var rows = 0;

        foreach (var line in File.ReadLines(path: report))
        {
            if (++rows > MaximumStatusRows + 1)
            {
                throw new InvalidDataException(message: "Shader status report exceeds row budget.");
            }

            var fields = line.Split(
                separator: '\t',
                count: 3);

            if (fields.Length < 2 || fields[0].Length != 64)
            {
                continue;
            }

            var identity = Convert.ToHexString(inArray: Convert.FromHexString(s: fields[0]));

            if (!result.TryAdd(
                    key: identity,
                    value: fields[1]))
            {
                throw new InvalidDataException(message: "Duplicate shader identity in preparation report.");
            }
        }

        return result;
    }
}
