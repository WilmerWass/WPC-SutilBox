using System;
using System.Collections.Generic;
using System.IO;

namespace Wpc_SutilBox.Models;

public enum CleanupSubMode
{
    Standard,
    Expert,
    Downloads,
    Duplicates
}

public enum DownloadsAgeFilter
{
    OneDay,
    OneWeek,
    OneMonth,
    OneYear
}

public enum DuplicateRetentionRule
{
    Manual,
    KeepNewest,
    KeepOldest
}

public sealed class ExpertCleanupSelection
{
    public bool IncludeUserTemp { get; set; }
    public bool IncludeWindowsTemp { get; set; }
    public bool IncludePrefetch { get; set; }
    public bool IncludeLogsAndDumps { get; set; }
    public bool IncludeOrphanFolders { get; set; }

    public bool HasAnySelected =>
        IncludeUserTemp || IncludeWindowsTemp || IncludePrefetch || IncludeLogsAndDumps || IncludeOrphanFolders;
}

public sealed class CleanupExecutionSummary
{
    public long BytesFreed { get; init; }
    public int DeletedCount { get; init; }
    public int SkippedCount { get; init; }
    public int FailedCount { get; init; }
    public bool UsedRecycleBin { get; init; }
    public bool WasCancelled { get; init; }
    public IReadOnlyList<CleanupFileResult> SkippedOrFailedItems { get; init; } = Array.Empty<CleanupFileResult>();

    public string FormattedBytesFreed => DiskFolderEntry.FormatBytes(BytesFreed);
    public string ModeLabel => UsedRecycleBin ? "Papelera de reciclaje" : "Borrado permanente";
    public int OmittedTotal => SkippedCount + FailedCount;
}

public static class DownloadsAgeFilterExtensions
{
    public static TimeSpan ToAgeThreshold(this DownloadsAgeFilter filter) => filter switch
    {
        DownloadsAgeFilter.OneDay => TimeSpan.FromDays(1),
        DownloadsAgeFilter.OneWeek => TimeSpan.FromDays(7),
        DownloadsAgeFilter.OneMonth => TimeSpan.FromDays(30),
        DownloadsAgeFilter.OneYear => TimeSpan.FromDays(365),
        _ => TimeSpan.FromDays(30)
    };

    public static string ToDisplayLabel(this DownloadsAgeFilter filter) => filter switch
    {
        DownloadsAgeFilter.OneDay => "Más de 1 día",
        DownloadsAgeFilter.OneWeek => "Más de 1 semana",
        DownloadsAgeFilter.OneMonth => "Más de 1 mes",
        DownloadsAgeFilter.OneYear => "Más de 1 año",
        _ => "Más de 1 mes"
    };
}
