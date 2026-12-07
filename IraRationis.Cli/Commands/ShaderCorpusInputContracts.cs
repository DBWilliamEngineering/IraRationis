// SPDX-License-Identifier: GPL-3.0-or-later

namespace IraRationis.Cli.Commands;

internal static class ShaderCorpusInputContracts
{
    internal static int Execute(TextWriter report)
    {
        var root = Path.Combine(path1: Path.GetTempPath(), path2: $"irx-corpus-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path: root);
        try
        {
            var capture = Path.Combine(path1: root, path2: "capture");
            var subdirectory = Path.Combine(path1: capture, path2: "nested");
            Directory.CreateDirectory(path: subdirectory);
            var archive = Path.Combine(path1: root, path2: "archive.rpf");
            var stage = Path.Combine(path1: capture, path2: "stage.cdxil");
            var otherStage = Path.Combine(path1: subdirectory, path2: "other.DXBC");
            var nestedArchive = Path.Combine(path1: subdirectory, path2: "more.sgd5");
            var unrelated = Path.Combine(path1: capture, path2: "ignored.tsv");
            var output = Path.Combine(path1: root, path2: "result.tsv");
            foreach (var path in new[] { archive, stage, otherStage, nestedArchive, unrelated })
            {
                File.WriteAllBytes(path: path, bytes: [1, 2, 3]);
            }

            var plan = ShaderCorpusInputPlan.Discover(
                inputs: [archive, capture, stage, capture, subdirectory], reportPath: output,
                maximumFiles: 4, cancellationToken: CancellationToken.None);
            Require(plan.Direct.Length == 2 && plan.Archives.Length == 2, "Overlapping input paths were not deduplicated.");
            Require(plan.Direct.Contains(stage) && plan.Direct.Contains(otherStage), "Direct files missing.");
            Require(plan.Archives.Contains(archive) && plan.Archives.Contains(nestedArchive), "Archive files missing.");
            Require(!plan.Direct.Contains(unrelated) && !plan.Archives.Contains(unrelated), "Unrelated file admitted.");
            var scanned = new HashSet<string>(comparer: StringComparer.Ordinal);
            var count = plan.CountWorkItems(
                countArchive: path =>
                {
                    Require(scanned.Add(item: path), "Archive counted twice.");
                    return 3;
                }, maximumWorkItems: 8, cancellationToken: CancellationToken.None);
            Require(count == 8 && scanned.Count == 2, "Union work-item accounting failed.");
            Expect<InvalidDataException>(() => plan.CountWorkItems(_ => 3, 7, CancellationToken.None));
            Expect<InvalidDataException>(() => plan.CountWorkItems(_ => 0, 8, CancellationToken.None));
            Expect<InvalidDataException>(() => ShaderCorpusInputPlan.Discover([archive, capture], output, 3, CancellationToken.None));
            Expect<ArgumentException>(() => ShaderCorpusInputPlan.Discover([stage], stage, 4, CancellationToken.None));
            Expect<ArgumentException>(() => ShaderCorpusInputPlan.Discover([], output, 4, CancellationToken.None));
            var empty = Path.Combine(path1: root, path2: "empty");
            Directory.CreateDirectory(path: empty);
            Expect<InvalidDataException>(() => ShaderCorpusInputPlan.Discover([empty], output, 4, CancellationToken.None));
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Expect<OperationCanceledException>(() => ShaderCorpusInputPlan.Discover([capture], output, 4, cancellation.Token));
            Expect<OperationCanceledException>(() => plan.CountWorkItems(_ => 3, 8, cancellation.Token));
            var priority = plan.ReadPriority(report: TextWriter.Null, cancellationToken: CancellationToken.None);
            Require(priority("unknown") == 0, "Unobserved identities must have zero demand.");
            report.WriteLine(value: "Combined corpus path identity, discovery, budgets, cancellation and demand contracts passed.");
            return 0;
        }
        finally
        {
            Directory.Delete(path: root, recursive: true);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: message);
        }
    }

    private static void Expect<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }

        throw new InvalidOperationException(message: $"Expected {typeof(T).Name}.");
    }
}
