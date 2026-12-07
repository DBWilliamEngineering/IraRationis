// SPDX-License-Identifier: GPL-3.0-or-later
using IraRationis.Graphics.Shaders.Models;

namespace IraRationis.Cli.Commands;

internal static class PipelineCorpusMergeContracts
{
    internal static int Verify(TextWriter output)
    {
        var directory = Path.Combine(Path.GetTempPath(), "irx-replay-contract-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var first = Path.Combine(directory, "first");
            var second = Path.Combine(directory, "second");
            var destination = Path.Combine(directory, "merged");
            Directory.CreateDirectory(Path.Combine(first, "guest-pipelines"));
            Directory.CreateDirectory(Path.Combine(second, "guest-pipelines"));
            var shader = new byte[] { 68, 88, 66, 67, 1, 2, 3 };
            var root = new byte[] { 1, 2, 3, 4 };
            var shaderIdentity = GuestPipelineDefinition.Identity(shader);
            var rootIdentity = GuestPipelineDefinition.Identity(root);
            var definition = new GuestPipelineDefinition(
                Compute: true,
                Stream: false,
                Complete: true,
                Extensions: 0,
                Root: rootIdentity,
                Stages: [new GuestStageReference(5, shaderIdentity)],
                State: [],
                Input: []);
            var bytes = definition.Encode();
            var identity = GuestPipelineDefinition.Identity(bytes);
            var filename = identity + ".irxguestpso";
            File.WriteAllBytes(Path.Combine(first, shaderIdentity + ".cdxil"), shader);
            File.WriteAllBytes(Path.Combine(second, shaderIdentity + ".cdxil"), shader);
            File.WriteAllBytes(Path.Combine(second, rootIdentity + ".root.bin"), root);
            File.WriteAllBytes(Path.Combine(first, "guest-pipelines", filename), bytes);
            File.WriteAllBytes(Path.Combine(second, "guest-pipelines", filename), bytes);
            using var report = new StringWriter();
            var result = PipelineCorpusMergeCommand.Execute([destination, first, second], report);
            var summary = report.ToString();
            Require(result == 0, "Merge failed.");
            Require(summary.Contains("unique-shader-containers=1", StringComparison.Ordinal), "Shader deduplication failed.");
            Require(summary.Contains("guest-definitions=1", StringComparison.Ordinal), "Pipeline deduplication failed.");
            Require(summary.Contains("duplicate-artifacts=2", StringComparison.Ordinal), "Duplicate accounting failed.");
            Require(summary.Contains("missing-dependency-definitions=0", StringComparison.Ordinal), "Cross-capture dependency resolution failed.");
            Require(File.Exists(Path.Combine(destination, shaderIdentity + ".cdxil")), "Shader not published.");
            Require(File.Exists(Path.Combine(destination, rootIdentity + ".root.bin")), "Root not published.");
            Require(File.Exists(Path.Combine(destination, "guest-pipelines", identity[..2], filename)), "Pipeline not published.");
            var incomplete = Path.Combine(directory, "incomplete");
            using var incompleteReport = new StringWriter();
            Require(PipelineCorpusMergeCommand.Execute([incomplete, first], incompleteReport) == 0, "Incomplete discovery must remain importable.");
            Require(incompleteReport.ToString().Contains("missing-dependency-definitions=1", StringComparison.Ordinal), "Missing dependency not reported.");
            File.WriteAllBytes(Path.Combine(second, shaderIdentity + ".cdxil"), [9, 8, 7]);
            var rejected = Path.Combine(directory, "rejected");
            try
            {
                PipelineCorpusMergeCommand.Execute([rejected, first, second], TextWriter.Null);
                throw new InvalidOperationException("Corrupt duplicate accepted.");
            }
            catch (InvalidDataException)
            {
                Require(!Directory.Exists(rejected), "Failed merge published a partial corpus.");
            }
            Require(!Directory.EnumerateDirectories(directory, ".irx-replay-*").Any(), "Failed merge leaked staging directory.");
            output.WriteLine("Pipeline replay corpus contracts passed.");
            return 0;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
