// /*
//  * @file Program.cs
//  * @path D:\Projects\Emulator\IraRationis\tests\versioned-upload\Program.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.Graphics.Resources;
using IraRationis.Graphics.Resources.Models;
using IraRationis.Graphics.Textures;

namespace VersionedUpload.Contracts;

internal static class Program
{
    private static int Main()
    {
        TestInitialAndPartialUpload();

        TestWritesDuringSubmission();

        TestCancellationAndInvalidTransitions();

        TestPitchedPlaneCopy();

        Console.WriteLine(value: "IRX-R51 CPU contracts passed.");

        return 0;
    }

    private static void TestInitialAndPartialUpload()
    {
        var buffer = new VersionedUploadBuffer(length: 16);
        var initial = Capture(buffer: buffer);

        Require(
            condition: initial.Offset == 0 && initial.Bytes.Length == 16,
            message: "Initial full upload");

        Require(
            condition: initial.Bytes.SequenceEqual(other: new byte[16]),
            message: "Initial zero contents");

        Require(
            condition: buffer.CompletedVersion == 0,
            message: "Initial host version unknown");

        Complete(
            buffer: buffer,
            snapshot: initial);

        Require(
            condition: buffer.Capture() is null,
            message: "Clean buffer skips upload");

        buffer.Write(
            offset: 4,
            source: [1, 2, 3]);

        var partial = Capture(buffer: buffer);

        Require(
            condition: partial.Offset == 4 && partial.Bytes.SequenceEqual(other: new byte[] { 1, 2, 3 }),
            message: "Exact partial upload");

        Require(
            condition: buffer.CompletedVersion == initial.Version,
            message: "Capture is not completion");

        Complete(
            buffer: buffer,
            snapshot: partial);

        buffer.Write(
            offset: 4,
            source: [1, 2, 3]);

        buffer.Write(
            offset: 16,
            source: []);

        Require(
            condition: buffer.Capture() is null,
            message: "Identical and empty writes do not upload");

        Require(
            condition: buffer.CompletedVersion == partial.Version,
            message: "Partial version completed");
    }

    private static void TestWritesDuringSubmission()
    {
        var buffer = new VersionedUploadBuffer(length: 16);
        var initial = Capture(buffer: buffer);

        buffer.MarkSubmitted(snapshot: initial);

        buffer.Write(
            offset: 5,
            source: [9]);

        Require(
            condition: initial.Bytes[index: 5] == 0,
            message: "Snapshot remains immutable after write");

        Require(
            condition: buffer.CompletedVersion == 0,
            message: "Submission does not complete version");

        buffer.CompleteAfterFenceWait(snapshot: initial);

        var next = Capture(buffer: buffer);

        Require(
            condition: next.Offset == 5 && next.Bytes.Length == 1 && next.Bytes[index: 0] == 9,
            message: "Late write stays dirty");

        Require(
            condition: next.Version > initial.Version,
            message: "Versions increase");

        Complete(
            buffer: buffer,
            snapshot: next);

        Require(
            condition: buffer.Capture() is null,
            message: "Late write acknowledged");
    }

    private static void TestCancellationAndInvalidTransitions()
    {
        var buffer = new VersionedUploadBuffer(length: 16);
        var initial = Capture(buffer: buffer);

        Complete(
            buffer: buffer,
            snapshot: initial);

        buffer.Write(
            offset: 2,
            source: [7]);

        var cancelled = Capture(buffer: buffer);

        buffer.Write(
            offset: 8,
            source: [9]);

        buffer.Cancel(snapshot: cancelled);

        var retry = Capture(buffer: buffer);

        Require(
            condition: retry.Offset == 2 && retry.Bytes.Length == 7,
            message: "Cancelled and newer ranges coalesce");

        Require(
            condition: retry.Bytes[index: 0] == 7 && retry.Bytes[^1] == 9,
            message: "Retry retains latest contents");

        Expect<InvalidOperationException>(action: () => buffer.MarkSubmitted(snapshot: cancelled));

        Expect<InvalidOperationException>(action: () => buffer.CompleteAfterFenceWait(snapshot: retry));

        Expect<InvalidOperationException>(action: () => buffer.Capture());

        Expect<ArgumentOutOfRangeException>(
            action: () => buffer.Write(
                offset: -1,
                source: [1]));

        Expect<ArgumentOutOfRangeException>(
            action: () => buffer.Write(
                offset: 16,
                source: [1]));

        var foreign = new VersionedUploadBuffer(length: 16);
        var foreignSnapshot = Capture(buffer: foreign);

        Expect<InvalidOperationException>(action: () => buffer.MarkSubmitted(snapshot: foreignSnapshot));

        foreign.Cancel(snapshot: foreignSnapshot);

        buffer.MarkSubmitted(snapshot: retry);

        Expect<InvalidOperationException>(action: () => buffer.MarkSubmitted(snapshot: retry));

        Expect<InvalidOperationException>(action: () => buffer.Cancel(snapshot: retry));

        buffer.CompleteAfterFenceWait(snapshot: retry);

        Expect<InvalidOperationException>(action: () => buffer.CompleteAfterFenceWait(snapshot: retry));

        Require(
            condition: buffer.Capture() is null,
            message: "Retry completes all dirty ranges");
    }

    private static void TestPitchedPlaneCopy()
    {
        const int width = 320;
        const int lumaRows = 180;
        const int chromaRows = lumaRows / 2;
        const int pitch = 512;
        const int chromaOffset = pitch * lumaRows;

        var luma = new byte[width * lumaRows];
        var chroma = new byte[width * chromaRows];
        var upload = new byte[pitch * (lumaRows + chromaRows)];

        Array.Fill(
            array: luma,
            value: (byte)0x11);

        Array.Fill(
            array: chroma,
            value: (byte)0x22);

        Array.Fill(
            array: upload,
            value: (byte)0xCC);

        PitchedPlaneCopy.Copy(
            source: luma,
            sourceStride: width,
            destination: upload,
            destinationOffset: 0,
            destinationStride: pitch,
            rowBytes: width,
            rows: lumaRows);

        PitchedPlaneCopy.Copy(
            source: chroma,
            sourceStride: width,
            destination: upload,
            destinationOffset: chromaOffset,
            destinationStride: pitch,
            rowBytes: width,
            rows: chromaRows);

        Require(
            condition: upload[0] == 0x11 && upload[chromaOffset] == 0x22,
            message: "Planes copied independently");

        Require(
            condition: upload[width] == 0xCC && upload[chromaOffset + width] == 0xCC,
            message: "Padding preserved");

        Require(
            condition: upload[^1] == 0xCC && upload[upload.Length - pitch + width - 1] == 0x22,
            message: "Final chroma row copied without touching padding");

        var before = upload.ToArray();

        Expect<ArgumentException>(
            action: () =>
                PitchedPlaneCopy.Copy(
                    source: chroma,
                    sourceStride: width,
                    destination: upload,
                    destinationOffset: chromaOffset,
                    destinationStride: pitch,
                    rowBytes: width,
                    rows: lumaRows));

        Expect<ArgumentException>(
            action: () =>
                PitchedPlaneCopy.Copy(
                    source: chroma,
                    sourceStride: width,
                    destination: upload,
                    destinationOffset: upload.Length,
                    destinationStride: pitch,
                    rowBytes: width,
                    rows: chromaRows));

        Require(
            condition: upload
                .AsSpan()
                .SequenceEqual(other: before),
            message: "Invalid copies do not partially modify upload memory");
    }

    private static VersionedUploadBufferSnapshot Capture(
        VersionedUploadBuffer buffer)
    {
        return buffer.Capture() ?? throw new InvalidOperationException(message: "Expected dirty snapshot.");
    }

    private static void Complete(
        VersionedUploadBuffer buffer,
        VersionedUploadBufferSnapshot snapshot)
    {
        buffer.MarkSubmitted(snapshot: snapshot);

        buffer.CompleteAfterFenceWait(snapshot: snapshot);
    }

    private static void Expect<TException>(
        Action action) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException(message: $"Expected {typeof(TException).Name}.");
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
