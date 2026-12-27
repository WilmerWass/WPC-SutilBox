using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace Wpc_SutilBox.Models;

public enum TreemapSizeTier
{
    Computing,
    Small,
    Medium,
    Large,
    VeryLarge
}

public enum FileSizeFilterOption
{
    All,
    Over1Mb,
    Over10Mb,
    Over100Mb,
    Over1Gb
}

public sealed class DiskFolderEntry : INotifyPropertyChanged
{
    private long _sizeBytes;
    private long _fileCount;
    private long _subfolderCount;
    private int _skippedCount;
    private bool _isSizing = true;
    private bool _sizingFailed;
    private double _percentOfParent;
    private bool _isSelectedForAction;
    private TreemapSizeTier _sizeTier = TreemapSizeTier.Computing;

    public DiskFolderEntry(
        string name,
        string fullPath,
        DateTime lastWriteTimeUtc,
        bool isProtected,
        bool isSystem,
        bool isReparsePoint)
    {
        Name = name;
        FullPath = fullPath;
        LastWriteTimeUtc = lastWriteTimeUtc;
        IsProtected = isProtected;
        IsSystem = isSystem;
        IsReparsePoint = isReparsePoint;
        if (isReparsePoint)
        {
            _isSizing = false;
            _sizeTier = TreemapSizeTier.Small;
        }
    }

    public string Name { get; }
    public string FullPath { get; }
    public DateTime LastWriteTimeUtc { get; }
    public bool IsProtected { get; }
    public bool IsSystem { get; }
    public bool IsReparsePoint { get; }

    public long SizeBytes
    {
        get => _sizeBytes;
        set
        {
            if (SetProperty(ref _sizeBytes, value))
            {
                OnPropertyChanged(nameof(FormattedSize));
                OnPropertyChanged(nameof(DisplaySizeText));
            }
        }
    }

    public long FileCount
    {
        get => _fileCount;
        set => SetProperty(ref _fileCount, value);
    }

    public long SubfolderCount
    {
        get => _subfolderCount;
        set => SetProperty(ref _subfolderCount, value);
    }

    public int SkippedCount
    {
        get => _skippedCount;
        set => SetProperty(ref _skippedCount, value);
    }

    public bool IsSizing
    {
        get => _isSizing;
        set
        {
            if (SetProperty(ref _isSizing, value))
            {
                OnPropertyChanged(nameof(DisplaySizeText));
            }
        }
    }

    public bool SizingFailed
    {
        get => _sizingFailed;
        set
        {
            if (SetProperty(ref _sizingFailed, value))
                OnPropertyChanged(nameof(DisplaySizeText));
        }
    }

    public double PercentOfParent
    {
        get => _percentOfParent;
        set
        {
            if (SetProperty(ref _percentOfParent, value))
                OnPropertyChanged(nameof(PercentText));
        }
    }

    public bool IsSelectedForAction
    {
        get => _isSelectedForAction;
        set => SetProperty(ref _isSelectedForAction, value);
    }

    public TreemapSizeTier SizeTier
    {
        get => _sizeTier;
        set => SetProperty(ref _sizeTier, value);
    }

    public string FormattedSize => FormatBytes(SizeBytes);
    public string DisplaySizeText => IsReparsePoint
        ? "Vínculo / Junction"
        : SizingFailed
            ? "Sin acceso"
            : IsSizing && SizeBytes == 0
                ? "Calculando..."
                : IsSizing
                    ? $"~{FormattedSize}"
                    : FormattedSize;

    public string PercentText => IsReparsePoint ? "Vínculo" : $"{Math.Clamp(PercentOfParent, 0, 100):0.#}%";
    public string LastWriteTimeDisplay => LastWriteTimeUtc == DateTime.MinValue ? "—" : LastWriteTimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public string TooltipSummary =>
        $"{Name}\n{FullPath}\nTamaño: {DisplaySizeText} ({PercentText})\nArchivos: {FileCount:N0} · Subcarpetas: {SubfolderCount:N0}" +
        (IsProtected ? "\n🔒 Ruta protegida del sistema" : string.Empty) +
        (SkippedCount > 0 ? $"\n⚠ {SkippedCount:N0} elementos omitidos" : string.Empty);

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = Math.Max(0, bytes);
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value.ToString(unit == 0 ? "0" : "0.##")} {units[unit]}";
    }
}

public sealed class DiskFileEntry : INotifyPropertyChanged
{
    private bool _isInUse;

    public DiskFileEntry(
        string name,
        string fullPath,
        long sizeBytes,
        DateTime lastWriteTimeUtc,
        FileAttributes attributes,
        bool isProtected)
    {
        Name = name;
        FullPath = fullPath;
        Extension = Path.GetExtension(name);
        SizeBytes = sizeBytes;
        LastWriteTimeUtc = lastWriteTimeUtc;
        Attributes = attributes;
        IsProtected = isProtected;
        IsSystem = (attributes & FileAttributes.System) != 0;
        IsHidden = (attributes & FileAttributes.Hidden) != 0;
        IsReadOnly = (attributes & FileAttributes.ReadOnly) != 0;
    }

    public string Name { get; }
    public string FullPath { get; }
    public string Extension { get; }
    public string DisplayExtension => string.IsNullOrEmpty(Extension) ? "(sin ext.)" : Extension.ToLowerInvariant();
    public long SizeBytes { get; }
    public string FormattedSize => DiskFolderEntry.FormatBytes(SizeBytes);
    public DateTime LastWriteTimeUtc { get; }
    public string LastWriteTimeDisplay => LastWriteTimeUtc == DateTime.MinValue ? "—" : LastWriteTimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public FileAttributes Attributes { get; }
    public bool IsSystem { get; }
    public bool IsHidden { get; }
    public bool IsReadOnly { get; }
    public bool IsProtected { get; }

    public bool IsInUse
    {
        get => _isInUse;
        set
        {
            if (SetProperty(ref _isInUse, value))
            {
                OnPropertyChanged(nameof(HasAlert));
                OnPropertyChanged(nameof(AlertLabel));
                OnPropertyChanged(nameof(AlertLevel));
            }
        }
    }

    public bool HasAlert => IsProtected || IsSystem || IsInUse;

    public string AlertLabel
    {
        get
        {
            if (IsProtected) return "Protegida";
            if (IsInUse) return "En uso";
            if (IsSystem) return "Sistema";
            return "Normal";
        }
    }

    public string AlertLevel
    {
        get
        {
            if (IsProtected) return "Danger";
            if (IsInUse || IsSystem) return "Warning";
            return "Normal";
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed record DiskDirectorySnapshot(
    string DirectoryPath,
    IReadOnlyList<DiskFolderEntry> Folders,
    IReadOnlyList<DiskFileEntry> Files,
    int SkippedCount,
    IReadOnlyList<StorageScanError> OmittedItems,
    bool IsActivePathProtected,
    bool IsActivePathDriveRoot,
    string? BlockReason);

public sealed record PathBreadcrumbSegment(string Label, string FullPath, bool IsCurrent);
