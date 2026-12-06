// /*
//  * @file PipelineStateIdentityTests.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Runtime.Tests\Contracts\PipelineStateIdentityTests.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using System.Buffers.Binary;
using IraRationis.Graphics.Shaders.Models;

namespace IraRationis.Runtime.Tests.Contracts;

internal static class PipelineStateIdentityTests
{
    internal static void Run()
    {
        const string expected = "B16CD535827E38638648A7E9E800758FB23B7C226FF56FDA68D5EEE4EBDF2FEE";
        var record = new byte[336];

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: record,
            value: 8);

        BinaryPrimitives.WriteUInt32LittleEndian(
            destination: record.AsSpan(start: 8),
            value: 1);

        uint[] fields = [0, 0, 2, 1, 1, 2, 1, 1, 4];

        for (var target = 0; target < 8; target++)
        {
            var start = 12 + target * 40;

            for (var field = 0; field < fields.Length; field++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(
                    destination: record.AsSpan(start: start + field * 4),
                    value: fields[field]);
            }
        }

        record[48] = 15;

        Require(
            condition: PipelineStateIdentity.CanonicalHash(
                kind: 8,
                bytes: record)
            == expected,
            description: "clean captured blend state");

        record
            .AsSpan(
                start: 249,
                length: 3)
            .Fill(value: 0x80);

        var snapshot = record.ToArray();

        Require(
            condition: PipelineStateIdentity.Matches(
                kind: 8,
                bytes: record,
                expected: expected),
            description: "observed padding variant");

        Require(
            condition: record
                .AsSpan()
                .SequenceEqual(other: snapshot),
            description: "original evidence preserved");

        for (var target = 0; target < 8; target++)
        {
            record
                .AsSpan(
                    start: 49 + target * 40,
                    length: 3)
                .Fill(value: (byte)(target + 1));
        }

        Require(
            condition: PipelineStateIdentity.Matches(
                kind: 8,
                bytes: record,
                expected: expected),
            description: "all eight padding slots normalized");

        record[248] = 1;

        Require(
            condition: !PipelineStateIdentity.Matches(
                kind: 8,
                bytes: record,
                expected: expected),
            description: "real write mask change rejected");

        record[248] = 0;
        record[20] = 3;

        Require(
            condition: !PipelineStateIdentity.Matches(
                kind: 8,
                bytes: record,
                expected: expected),
            description: "real blend factor change rejected");

        record[20] = 2;

        Require(
            condition: !PipelineStateIdentity.Matches(
                kind: 9,
                bytes: record,
                expected: expected),
            description: "unrecognized record kind unchanged");

        Require(
            condition: !PipelineStateIdentity.Matches(
                kind: 8,
                bytes: record.AsSpan(
                    start: 0,
                    length: 335),
                expected: expected),
            description: "truncated record rejected");

        Console.WriteLine(value: "R19.1 canonical PSO padding and semantic change contracts passed (CPU only).");
    }

    private static void Require(
        bool condition,
        string description)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message: $"Pipeline state identity contract failed: {description}.");
        }
    }
}
