// /*
//  * @file PreparedImageRanges.cs
//  * @path D:\Projects\Emulator\IraRationis\IraRationis.Loader\Instructions\PreparedImageRanges.cs
//  * @description Implements checked descriptor, buffer and LDS access over staged workgroup memory.
//  * @author Damon William
//  * @date 12-06-2026::16:12:40
//  */

using IraRationis.Loader.Instructions.Models;

namespace IraRationis.Loader.Instructions;

/// <summary>Normalizes guest image address intervals before entering the native fault handler.</summary>
internal static class PreparedImageRanges
{
    internal static ConsoleInstructionHandlerImageRange[] Normalize(
        ConsoleInstructionHandlerImageRange[] originals)
    {
        if (originals.Length is < 1 or > 256)
        {
            throw new ArgumentException(
                message: "Instruction handler image count outside ABI bounds.",
                paramName: nameof(originals));
        }

        var sorted = originals.ToArray();

        foreach (var range in sorted)
        {
            if (range.Start >= range.End)
            {
                throw new ArgumentException(
                    message: "Instruction handler image range is empty or reversed.",
                    paramName: nameof(originals));
            }
        }

        Array.Sort(
            array: sorted,
            comparison: static (left, right) => left.Start.CompareTo(value: right.Start));

        var count = 0;

        foreach (var range in sorted)
        {
            if (count != 0 && range.Start <= sorted[count - 1].End)
            {
                var previous = sorted[count - 1];

                sorted[count - 1] = new ConsoleInstructionHandlerImageRange(
                    start: previous.Start,
                    end: previous.End >= range.End
                        ? previous.End
                        : range.End);
            }
            else
            {
                sorted[count++] = range;
            }
        }

        return sorted[..count];
    }

    internal static void Verify()
    {
        ConsoleInstructionHandlerImageRange[] originals =
        [
            new(
                start: 30,
                end: 40),
            new(
                start: 10,
                end: 15),
            new(
                start: 14,
                end: 20),
            new(
                start: 20,
                end: 25),
            new(
                start: 12,
                end: 13),
            new(
                start: 50,
                end: 51)
        ];

        var snapshot = originals.ToArray();
        var result = Normalize(originals: originals);

        if (result.Length != 3
            || result[0].Start != 10
            || result[0].End != 25
            || result[1].Start != 30
            || result[1].End != 40
            || result[2].Start != 50
            || result[2].End != 51)
        {
            throw new InvalidOperationException(message: "Prepared image range union differs.");
        }

        for (var index = 0; index < originals.Length; index++)
        {
            if (originals[index].Start != snapshot[index].Start || originals[index].End != snapshot[index].End)
            {
                throw new InvalidOperationException(
                    message: "Original module identities changed during normalization.");
            }
        }

        for (nuint address = 0; address < 60; address++)
        {
            var originalContains = originals.Any(predicate: range => range.Start <= address && address < range.End);
            var preparedContains = result.Any(predicate: range => range.Start <= address && address < range.End);

            if (originalContains != preparedContains)
            {
                throw new InvalidOperationException(message: "Prepared image membership differs.");
            }
        }

        try
        {
            _ = Normalize(
                originals:
                [
                    new ConsoleInstructionHandlerImageRange(
                        start: 4,
                        end: 4)
                ]);
        }
        catch (ArgumentException)
        {
            return;
        }

        throw new InvalidOperationException(message: "Prepared image range accepted an empty interval.");
    }
}
