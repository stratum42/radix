namespace Radix.Runtime.Parallel;

/// <summary>Divides a sequence into explicit contiguous ranges.</summary>
internal static class DataPartitioner
{
    /// <summary>Creates contiguous ranges covering <paramref name="length"/> items.</summary>
    internal static PartitionRange[] CreateRanges(int length, int workerCount)
    {
        if (length < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(length));
        }

        if (workerCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(workerCount));
        }

        if (length == 0)
        {
            return [];
        }

        var partitions = Math.Min(length, workerCount);
        var ranges = new PartitionRange[partitions];
        var baseSize = length / partitions;
        var remainder = length % partitions;
        var start = 0;
        for (var i = 0; i < partitions; i++)
        {
            var size = baseSize + (i < remainder ? 1 : 0);
            ranges[i] = new PartitionRange(start, size);
            start += size;
        }

        return ranges;
    }
}

/// <summary>A contiguous range assigned to one data worker.</summary>
/// <param name="Start">The inclusive start index.</param>
/// <param name="Length">The number of items in the range.</param>
internal readonly record struct PartitionRange(int Start, int Length);
