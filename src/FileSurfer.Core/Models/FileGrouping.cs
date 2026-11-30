using System;
using System.Globalization;

namespace FileSurfer.Core.Models;

/// <summary>
/// What the file list is grouped by (Explorer's View > Group by).
/// </summary>
public enum GroupBy
{
    None,
    Name,
    Date,
    Type,
    Size,
}

/// <summary>
/// A group an entry falls into: <see cref="Order"/> sorts groups, <see cref="Title"/> labels them.
/// </summary>
public readonly record struct GroupKey(int Order, string Title);

/// <summary>
/// Explorer's grouping buckets.
/// </summary>
public static class FileGrouping
{
    private const long KiB = 1024;
    private const long MiB = 1024 * KiB;
    private const long GiB = 1024 * MiB;

    /// <summary>
    /// Returns the group of an entry.
    /// </summary>
    /// <param name="groupBy">Grouping criterion (not <see cref="GroupBy.None"/>).</param>
    /// <param name="name">Entry name.</param>
    /// <param name="isDirectory">Whether the entry is a folder.</param>
    /// <param name="type">Type description shown in the Type column.</param>
    /// <param name="sizeB">Size in bytes; <see langword="null"/> for folders.</param>
    /// <param name="modified">Last modification time (local).</param>
    /// <param name="now">Current local time.</param>
    public static GroupKey KeyOf(
        GroupBy groupBy,
        string name,
        bool isDirectory,
        string type,
        long? sizeB,
        DateTime modified,
        DateTime now
    ) =>
        groupBy switch
        {
            GroupBy.Name => ByName(name),
            GroupBy.Date => ByDate(modified, now),
            GroupBy.Type => isDirectory ? new GroupKey(0, "File folder") : new GroupKey(1, type),
            GroupBy.Size => BySize(isDirectory, sizeB),
            _ => new GroupKey(0, string.Empty),
        };

    /// <summary>
    /// This PC's sections: user folders, then drives, then network locations.
    /// </summary>
    public static GroupKey ThisPcSection(DriveEntryInfo? drive) =>
        drive switch
        {
            null => new GroupKey(0, "Folders"),
            { IsNetwork: true } => new GroupKey(2, "Network locations"),
            _ => new GroupKey(1, "Devices and drives"),
        };

    private static GroupKey ByName(string name)
    {
        char first = name.Length > 0 ? char.ToUpperInvariant(name[0]) : '\0';
        return first switch
        {
            >= '0' and <= '9' => new GroupKey(0, "0 - 9"),
            >= 'A' and <= 'H' => new GroupKey(1, "A - H"),
            >= 'I' and <= 'P' => new GroupKey(2, "I - P"),
            >= 'Q' and <= 'Z' => new GroupKey(3, "Q - Z"),
            _ => new GroupKey(4, "Other"),
        };
    }

    // Explorer's relative date groups. Weeks start on the culture's first day of the week.
    private static GroupKey ByDate(DateTime modified, DateTime now)
    {
        DateTime today = now.Date;
        DateTime day = modified.Date;
        if (day > today)
            return new GroupKey(0, "Today"); // clock skew or future timestamps
        if (day == today)
            return new GroupKey(0, "Today");
        if (day == today.AddDays(-1))
            return new GroupKey(1, "Yesterday");

        DayOfWeek firstDay = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        int sinceWeekStart = ((int)today.DayOfWeek - (int)firstDay + 7) % 7;
        DateTime weekStart = today.AddDays(-sinceWeekStart);
        if (day >= weekStart)
            return new GroupKey(2, "Earlier this week");
        if (day >= weekStart.AddDays(-7))
            return new GroupKey(3, "Last week");

        DateTime monthStart = new(today.Year, today.Month, 1);
        if (day >= monthStart)
            return new GroupKey(4, "Earlier this month");
        if (day >= monthStart.AddMonths(-1))
            return new GroupKey(5, "Last month");
        if (day.Year == today.Year)
            return new GroupKey(6, "Earlier this year");

        return new GroupKey(7, "A long time ago");
    }

    private static GroupKey BySize(bool isDirectory, long? sizeB)
    {
        if (isDirectory || sizeB is not { } size)
            return new GroupKey(7, "Folders");

        return size switch
        {
            0 => new GroupKey(0, "Empty (0 KB)"),
            <= 16 * KiB => new GroupKey(1, "Tiny (0 - 16 KB)"),
            <= MiB => new GroupKey(2, "Small (16 KB - 1 MB)"),
            <= 128 * MiB => new GroupKey(3, "Medium (1 - 128 MB)"),
            <= GiB => new GroupKey(4, "Large (128 MB - 1 GB)"),
            <= 4 * GiB => new GroupKey(5, "Huge (1 - 4 GB)"),
            _ => new GroupKey(6, "Gigantic (> 4 GB)"),
        };
    }
}
