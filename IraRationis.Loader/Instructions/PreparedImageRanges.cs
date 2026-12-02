// SPDX-License-Identifier: GPL-3.0-or-later

using IraRationis.Loader.Instructions.Models;

namespace IraRationis.Loader.Instructions;

/// <summary>Normalizes guest image address intervals before entering the native fault handler.</summary>
internal static class PreparedImageRanges
{
    internal static ConsoleInstructionHandlerImageRange[] Normalize(ConsoleInstructionHandlerImageRange[] originals)
    {
        if (originals.Length is < 1 or > 256)
        {
            throw new ArgumentException("Instruction handler image count outside ABI bounds.", nameof(originals));
        }

        var sorted = originals.ToArray();

        foreach (var range in sorted)
        {
            if (range.Start >= range.End)
            {
                throw new ArgumentException("Instruction handler image range is empty or reversed.", nameof(originals));
            }
        }

        Array.Sort(sorted, static (left, right) => left.Start.CompareTo(right.Start));
        var count = 0;

        foreach (var range in sorted)
        {
            if (count != 0 && range.Start <= sorted[count - 1].End)
            {
                var previous = sorted[count - 1];
                sorted[count - 1] = new ConsoleInstructionHandlerImageRange(previous.Start,
                    previous.End >= range.End ? previous.End : range.End);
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
            [new(30, 40), new(10, 15), new(14, 20), new(20, 25), new(12, 13), new(50, 51)];
        var snapshot = originals.ToArray();
        var result = Normalize(originals);

        if (result.Length != 3 || result[0].Start != 10 || result[0].End != 25 ||
            result[1].Start != 30 || result[1].End != 40 || result[2].Start != 50 || result[2].End != 51)
        {
            throw new InvalidOperationException("Prepared image range union differs.");
        }

        for (var index = 0; index < originals.Length; index++)
        {
            if (originals[index].Start != snapshot[index].Start || originals[index].End != snapshot[index].End)
            {
                throw new InvalidOperationException("Original module identities changed during normalization.");
            }
        }

        for (nuint address = 0; address < 60; address++)
        {
            var originalContains = originals.Any(range => range.Start <= address && address < range.End);
            var preparedContains = result.Any(range => range.Start <= address && address < range.End);

            if (originalContains != preparedContains)
            {
                throw new InvalidOperationException("Prepared image membership differs.");
            }
        }

        try
        {
            _ = Normalize([new ConsoleInstructionHandlerImageRange(4, 4)]);
        }
        catch (ArgumentException)
        {
            return;
        }

        throw new InvalidOperationException("Prepared image range accepted an empty interval.");
    }
}
