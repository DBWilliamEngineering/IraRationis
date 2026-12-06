// /*
//  * @file Program.cs
//  * @path D:\Projects\Emulator\IraRationis\tests\startup-evidence\Program.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.Graphics.Diagnostics;
using IraRationis.Media.Playback;

namespace StartupEvidence.Contracts;

internal static class Program
{
    private static int Main()
    {
        TestTimeline();

        TestLogSampling();

        Console.WriteLine(value: "IRX-R50 CPU contracts passed.");

        return 0;
    }

    private static void TestTimeline()
    {
        var timeline = new HostFrameTimeline(count: 60);

        Require(
            condition: timeline.TrySelect(
                audioSeconds: 0,
                frame: out var first)
            && first == 0,
            message: "Opening frame");

        timeline.Record(accepted: true);

        Require(
            condition: !timeline.TrySelect(
                audioSeconds: 0.01,
                frame: out var _),
            message: "No duplicate opening frame");

        Require(
            condition: timeline.TrySelect(
                audioSeconds: 0.11,
                frame: out var later)
            && later == 3,
            message: "Clock catchup");

        timeline.Record(accepted: false);

        Require(
            condition: timeline.Presented == 1 && timeline.Skipped == 3,
            message: "Rejected and missed frames counted");

        Require(
            condition: !timeline.TrySelect(
                audioSeconds: 0.05,
                frame: out var _),
            message: "Clock regression cannot repeat frames");

        Require(
            condition: timeline.TrySelect(
                audioSeconds: 2,
                frame: out var last)
            && last == 59,
            message: "End clamped to last frame");

        timeline.Record(accepted: true);

        timeline.Finish();

        Require(
            condition: timeline.Presented == 2 && timeline.Skipped == 58,
            message: "Complete accounting");

        var complete = new HostFrameTimeline(count: 3);

        for (var index = 0; index < 3; index++)
        {
            Require(
                condition: complete.TrySelect(
                    audioSeconds: (index + 0.1) / 30,
                    frame: out var actual)
                && actual == index,
                message: "Sequential frame");

            complete.Record(accepted: true);
        }

        complete.Finish();

        Require(
            condition: complete.Presented == 3 && complete.Skipped == 0,
            message: "No dropped frames");

        var early = new HostFrameTimeline(count: 3);

        Require(
            condition: early.TrySelect(
                audioSeconds: 0,
                frame: out var _),
            message: "First frame selected");

        early.Record(accepted: true);

        early.Finish();

        Require(
            condition: early.Skipped == 2,
            message: "Early completion accounts for remaining frames");
    }

    private static void TestLogSampling()
    {
        var sampling = new GraphicsLogSampling(
            sampleGraphics: true,
            sampleListKinds: false,
            verbose: false);

        var emittedResources = 0;
        var emittedLists = 0;

        for (var index = 0; index < 4601; index++)
        {
            if (sampling.ShouldEmitResourceView())
            {
                emittedResources++;
            }
        }

        for (var index = 0; index < 625; index++)
        {
            if (sampling.ShouldEmitCommandList(
                    kind: 0,
                    sampledKindCount: out var _))
            {
                emittedLists++;
            }
        }

        Require(
            condition: emittedResources == 14,
            message: "Resource success samples");

        Require(
            condition: emittedLists == 11,
            message: "Command list success samples");

        Require(
            condition: sampling.FormatSummary()
            == "[performance] IRX-R50-LOG: resourceLines=4601; resourceEmitted=14; listLines=625; listEmitted=11.",
            message: "Sampling summary");

        var perKind = new GraphicsLogSampling(
            sampleGraphics: false,
            sampleListKinds: true,
            verbose: false);

        for (var index = 1; index <= 4; index++)
        {
            Require(
                condition: perKind.ShouldEmitCommandList(
                    kind: 0,
                    sampledKindCount: out var kindCount)
                && kindCount == index,
                message: "Command list kind initial samples");
        }

        Require(
            condition: !perKind.ShouldEmitCommandList(
                kind: 0,
                sampledKindCount: out var _),
            message: "Command list kind sample skipped");

        Require(
            condition: perKind.ShouldEmitCommandList(
                kind: 1,
                sampledKindCount: out var secondKindCount)
            && secondKindCount == 1,
            message: "Each command list kind has an independent sequence");

        Require(
            condition: perKind.ShouldEmitCommandList(
                kind: uint.MaxValue,
                sampledKindCount: out var unknownKindCount)
            && unknownKindCount == 0,
            message: "Unknown command list kinds avoid the per-kind counter");

        var verbose = new GraphicsLogSampling(
            sampleGraphics: true,
            sampleListKinds: true,
            verbose: true);

        Require(
            condition: !verbose.Enabled,
            message: "Verbose logging disables success sampling");

        for (var index = 0; index < 9; index++)
        {
            Require(
                condition: verbose.ShouldEmitResourceView()
                && verbose.ShouldEmitCommandList(
                    kind: 0,
                    sampledKindCount: out var kindCount)
                && kindCount == 0,
                message: "Verbose logging emits every original success message");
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
