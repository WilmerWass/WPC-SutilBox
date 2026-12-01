using System;
using System.Collections.Generic;
using System.IO;

namespace Wpc_SutilBox.Models;

public sealed record StorageVolumeInfo(string Name, string Label, string FileSystem, long TotalBytes, long AvailableBytes)
{
    public long UsedBytes => Math.Max(0, TotalBytes - AvailableBytes);
    public double UsedPercentage => TotalBytes > 0 ? Math.Round(UsedBytes * 100.0 / TotalBytes, 1) : 0;
    public string FormattedAvailable => FormatGb(AvailableBytes);
    public string FormattedTotal => FormatGb(TotalBytes);

    private static string FormatGb(long bytes)
    {
        if (bytes <= 0) return "0 GB";
        double gb = bytes / (1024.0 * 1024.0 * 1024.0);
        return gb >= 1.0 ? $"{gb:F1} GB" : $"{bytes / (1024.0 * 1024.0):F0} MB";
    }
}

public sealed class StorageSnapshotNode
{
    public StorageSnapshotNode(string path, bool isDirectory, long sizeBytes, DateTime? lastWriteTimeUtc)
    {
        Path = path;
        IsDirectory = isDirectory;
        SizeBytes = sizeBytes;
        LastWriteTimeUtc = lastWriteTimeUtc;
    }

    public string Path { get; }
    public bool IsDirectory { get; }
    public long SizeBytes { get; internal set; }
    public DateTime? LastWriteTimeUtc { get; }
    public string Name => System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(Path));
    public string Extension => IsDirectory ? string.Empty : System.IO.Path.GetExtension(Path);
    public string Type => IsDirectory ? "Carpeta" : Extension;
    public string Category => IsDirectory ? "Carpeta" : GetCategory(Extension);
    public string CategoryColor => Category switch
    {
        "Video" => "#8B5CF6",
        "Audio" => "#0EA5E9",
        "Imagen" => "#10B981",
        "Ejecutable" => "#EF4444",
        "Comprimido" => "#3B82F6",
        "Documento" => "#14B8A6",
        "Temporal" => "#F59E0B",
        "Código" => "#6366F1",
        _ => IsDirectory ? "#334155" : "#475569"
    };
    public string FormattedSize => FormatBytes(SizeBytes);
    public StorageSnapshotNode? Parent { get; internal set; }
    public List<StorageSnapshotNode> Children { get; } = new();

    internal void AddChild(StorageSnapshotNode child)
    {
        child.Parent = this;
        Children.Add(child);
    }

    internal void AccumulateSize(long bytes) =>
        SizeBytes = SizeBytes > long.MaxValue - bytes ? long.MaxValue : SizeBytes + bytes;

    private static string GetCategory(string extension) => extension.ToLowerInvariant() switch
    {
        ".mp4" or ".mkv" or ".avi" or ".mov" or ".wmv" or ".flv" or ".webm" => "Video",
        ".mp3" or ".wav" or ".flac" or ".aac" or ".ogg" or ".m4a" => "Audio",
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".svg" or ".jfif" or ".ico" => "Imagen",
        ".exe" or ".msi" or ".msp" or ".bat" or ".cmd" or ".ps1" => "Ejecutable",
        ".zip" or ".7z" or ".rar" or ".tar" or ".gz" or ".bz2" => "Comprimido",
        ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".txt" or ".rtf" or ".odt" => "Documento",
        ".tmp" or ".temp" or ".cache" => "Temporal",
        ".cs" or ".js" or ".ts" or ".py" or ".java" or ".cpp" or ".h" or ".html" or ".css" => "Código",
        _ => "Archivo"
    };

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = Math.Max(0, bytes);
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return $"{value:0.##} {units[unit]}";
    }
}

public sealed record StorageScanProgress(long FilesScanned, long DirectoriesScanned, string CurrentPath, int EntriesScanned = 0)
{
    public long ItemsScanned => FilesScanned + DirectoriesScanned;
}

public sealed record StorageScanError(string Path, string Message);

public sealed record StorageSnapshot(
    string RootPath,
    StorageSnapshotNode Root,
    IReadOnlyList<StorageScanError> Errors,
    long FilesScanned,
    long DirectoriesScanned,
    long TotalFileBytes,
    bool IsCancelled,
    bool IsTruncated,
    int EntriesScanned,
    int MaximumEntries)
{
    public bool IsPartial => Errors.Count > 0 || IsCancelled || IsTruncated;
    public bool IsComplete => !IsPartial;
}
