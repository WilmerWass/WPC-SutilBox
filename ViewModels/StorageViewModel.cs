using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Microsoft.Win32;
using Wpc_SutilBox.Core;
using Wpc_SutilBox.Models;

namespace Wpc_SutilBox.ViewModels;

public sealed class StorageViewModel : ViewModelBase
{
    private const int MaximumTreemapItems = 20;
    private readonly IStorageScanService _scanService;
    private readonly IDiskHealthService _diskHealthService;
    private readonly ILogService _logService;
    private CancellationTokenSource? _scanCancellation;
    private StorageVolumeInfo? _selectedVolume;
    private string _selectedPath = string.Empty;
    private bool _isScanning;
    private string _statusMessage = "Selecciona una unidad o carpeta y comienza el análisis.";
    private string _searchText = string.Empty;
    private StorageSnapshot? _snapshot;
    private StorageSnapshotNode? _currentDirectory;
    private long _filesScanned;
    private long _directoriesScanned;
    private long _totalBytes;
    private bool _isPartial;
    private bool _isTruncated;
    private bool _isRefreshingDiskHealth;
    private string _diskHealthStatus = "La salud SMART todavía no se ha consultado.";
    private bool _isDrawerVisible = true;
    private readonly ObservableCollection<StorageDriveCard> _driveCards = new();
    private readonly ObservableCollection<DiskTreemapBox> _treemapBoxes = new();
    private readonly ObservableCollection<DiskItemRow> _itemRows = new();
    private readonly ObservableCollection<PathSegment> _breadcrumbs = new();

    public StorageViewModel(IStorageScanService scanService, IDiskHealthService diskHealthService, ILogService logService)
    {
        _scanService = scanService;
        _diskHealthService = diskHealthService;
        _logService = logService;
        Volumes = new ObservableCollection<StorageVolumeInfo>(_scanService.GetVolumes());
        if (Volumes.Count > 0)
        {
            SelectedVolume = Volumes[0];
            SelectedPath = SelectedVolume.Name;
        }
        Errors = new ObservableCollection<StorageScanError>();
        DiskHealth = new ObservableCollection<DiskHealthInfo>();
        ScanCommand = new AsyncRelayCommand(ScanAsync, () => !IsScanning && !string.IsNullOrWhiteSpace(SelectedPath));
        CancelCommand = new RelayCommand(_ => _scanCancellation?.Cancel(), _ => IsScanning);
        BrowseFolderCommand = new RelayCommand(BrowseFolder);
        RefreshVolumesCommand = new RelayCommand(_ => RefreshVolumes(), _ => !IsScanning);
        RefreshDiskHealthCommand = new AsyncRelayCommand(RefreshDiskHealthAsync, () => !IsRefreshingDiskHealth);
        EnterDirectoryCommand = new RelayCommand(EnterDirectory, parameter => parameter is StorageSnapshotNode { IsDirectory: true });
        GoUpCommand = new RelayCommand(_ => GoUp(), _ => CurrentDirectory?.Parent != null);
        OpenLocationCommand = new RelayCommand(OpenLocation);
        SelectDriveCommand = new RelayCommand(SelectDrive);
        JumpBreadcrumbCommand = new RelayCommand(JumpBreadcrumb);
        ToggleDrawerCommand = new RelayCommand(_ => IsDrawerVisible = !IsDrawerVisible);
        SelectBoxCommand = new RelayCommand(SelectBox);
        ToggleCheckCommand = new RelayCommand(ToggleCheck);
        ClearCheckedCommand = new RelayCommand(_ => ClearChecked());
        RebuildDriveCards();
        RebuildBreadcrumbs();
    }

    public ObservableCollection<StorageVolumeInfo> Volumes { get; }
    public ObservableCollection<StorageScanError> Errors { get; }
    public ObservableCollection<DiskHealthInfo> DiskHealth { get; }
    public ICommand ScanCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand BrowseFolderCommand { get; }
    public ICommand RefreshVolumesCommand { get; }
    public ICommand RefreshDiskHealthCommand { get; }
    public ICommand EnterDirectoryCommand { get; }
    public ICommand GoUpCommand { get; }
    public ICommand OpenLocationCommand { get; }
    public ICommand SelectDriveCommand { get; }
    public ICommand JumpBreadcrumbCommand { get; }
    public ICommand ToggleDrawerCommand { get; }
    public ICommand SelectBoxCommand { get; }
    public ICommand ToggleCheckCommand { get; }
    public ICommand ClearCheckedCommand { get; }
    public ObservableCollection<StorageDriveCard> DriveCards => _driveCards;
    public ObservableCollection<DiskTreemapBox> TreemapBoxes => _treemapBoxes;
    public ObservableCollection<DiskItemRow> ItemRows => _itemRows;
    public ObservableCollection<PathSegment> Breadcrumbs => _breadcrumbs;
    public bool IsDrawerVisible { get => _isDrawerVisible; set { if (SetProperty(ref _isDrawerVisible, value)) OnPropertyChanged(nameof(DrawerToggleLabel)); } }
    public string DrawerToggleLabel => IsDrawerVisible ? "◫ Ocultar lista lateral" : "◫ Mostrar lista lateral";
    public string CurrentFolderName
    {
        get
        {
            if (CurrentDirectory != null) return CurrentDirectory.Name;
            var name = Path.GetFileName(SelectedPath.TrimEnd('\\'));
            return string.IsNullOrWhiteSpace(name) ? SelectedPath : name;
        }
    }
    public string CurrentFolderPath => CurrentDirectory?.Path ?? CurrentPath;
    public long CurrentFolderSizeBytes => CurrentDirectory?.SizeBytes ?? 0;
    public string CurrentFolderTotalText => CurrentDirectory is null ? "—" : FormatSize(CurrentFolderSizeBytes);
    public string ItemsCountText => $"{ItemRows.Count} ítems";
    public bool HasTreemapBoxes => TreemapBoxes.Count > 0;
    public DiskTreemapBox? PrimaryBox => TreemapBoxes.FirstOrDefault();
    public IReadOnlyList<DiskTreemapBox> SecondaryBoxes => TreemapBoxes.Skip(1).ToArray();
    public bool HasSecondaryBoxes => TreemapBoxes.Count > 1;
    public int CheckedCount => ItemRows.Count(row => row.IsChecked);
    public bool HasCheckedItems => CheckedCount > 0;
    public string CheckedSummary => $"{CheckedCount} {(CheckedCount == 1 ? "seleccionado" : "seleccionados")} · {FormatSize(ItemRows.Where(row => row.IsChecked).Sum(row => row.SizeBytes))}";

    public StorageVolumeInfo? SelectedVolume
    {
        get => _selectedVolume;
        set
        {
            if (SetProperty(ref _selectedVolume, value) && value is not null)
                SelectedPath = value.Name;
        }
    }

    public string SelectedPath
    {
        get => _selectedPath;
        set
        {
            if (SetProperty(ref _selectedPath, value))
            {
                OnPropertyChanged(nameof(CurrentPath));
                OnPropertyChanged(nameof(IsSnapshotStale));
                CommandManager.InvalidateRequerySuggested();
                if (Snapshot != null && IsSnapshotStale && !IsScanning)
                    StatusMessage = $"La ruta seleccionada cambió; el snapshot mostrado sigue siendo de {Snapshot.RootPath}. Analiza para actualizarlo.";
            }
        }
    }
    public bool IsScanning { get => _isScanning; private set { if (SetProperty(ref _isScanning, value)) { CommandManager.InvalidateRequerySuggested(); OnPropertyChanged(nameof(IsIdle)); } } }
    public bool IsIdle => !IsScanning;
    public string StatusMessage { get => _statusMessage; private set => SetProperty(ref _statusMessage, value); }
    public string SearchText { get => _searchText; set { if (SetProperty(ref _searchText, value)) OnPropertyChanged(nameof(FilteredItems)); } }
    public StorageSnapshot? Snapshot
    {
        get => _snapshot;
        private set
        {
            if (!SetProperty(ref _snapshot, value)) return;
            OnPropertyChanged(nameof(HasSnapshot));
            OnPropertyChanged(nameof(CurrentPath));
            OnPropertyChanged(nameof(IsSnapshotStale));
        }
    }
    public bool HasSnapshot => Snapshot != null;
    public bool IsSnapshotStale => Snapshot != null && !SnapshotMatchesSelectedPath();
    public StorageSnapshotNode? CurrentDirectory
    {
        get => _currentDirectory;
        private set
        {
            if (!SetProperty(ref _currentDirectory, value)) return;
            OnPropertyChanged(nameof(CurrentPath));
            OnPropertyChanged(nameof(Items));
            OnPropertyChanged(nameof(FilteredItems));
            OnPropertyChanged(nameof(TreemapItems));
            OnPropertyChanged(nameof(HiddenTreemapItemCount));
            OnPropertyChanged(nameof(CurrentDirectorySize));
            RebuildTreemap();
            RebuildItemRows();
            RebuildBreadcrumbs();
            OnPropertyChanged(nameof(CurrentFolderName));
            OnPropertyChanged(nameof(CurrentFolderPath));
            OnPropertyChanged(nameof(CurrentFolderTotalText));
            CommandManager.InvalidateRequerySuggested();
        }
    }
    public string CurrentPath => CurrentDirectory?.Path ?? Snapshot?.RootPath ?? SelectedPath;
    public long CurrentDirectorySize => CurrentDirectory?.SizeBytes ?? 0;
    public bool IsTruncated { get => _isTruncated; private set => SetProperty(ref _isTruncated, value); }
    public long FilesScanned { get => _filesScanned; private set => SetProperty(ref _filesScanned, value); }
    public long DirectoriesScanned { get => _directoriesScanned; private set => SetProperty(ref _directoriesScanned, value); }
    public long TotalBytes { get => _totalBytes; private set { if (SetProperty(ref _totalBytes, value)) OnPropertyChanged(nameof(FormattedTotalBytes)); } }
    public string FormattedTotalBytes => FormatSize(TotalBytes);
    public bool IsPartial { get => _isPartial; private set => SetProperty(ref _isPartial, value); }
    public bool IsRefreshingDiskHealth
    {
        get => _isRefreshingDiskHealth;
        private set
        {
            if (SetProperty(ref _isRefreshingDiskHealth, value))
                CommandManager.InvalidateRequerySuggested();
        }
    }
    public string DiskHealthStatus { get => _diskHealthStatus; private set => SetProperty(ref _diskHealthStatus, value); }
    public IEnumerable<StorageSnapshotNode> Items => CurrentDirectory is { } directory
        ? directory.Children
        : Array.Empty<StorageSnapshotNode>();
    public IEnumerable<StorageSnapshotNode> FilteredItems => string.IsNullOrWhiteSpace(SearchText)
        ? Items
        : Items.Where(item => item.Path.Contains(SearchText, StringComparison.OrdinalIgnoreCase));
    public IReadOnlyList<StorageSnapshotNode> TreemapItems =>
        CurrentDirectory?.Children.Take(MaximumTreemapItems).ToArray() ?? Array.Empty<StorageSnapshotNode>();
    public int HiddenTreemapItemCount => Math.Max(0, (CurrentDirectory?.Children.Count ?? 0) - MaximumTreemapItems);

    private bool SnapshotMatchesSelectedPath()
    {
        if (Snapshot == null || string.IsNullOrWhiteSpace(SelectedPath)) return false;
        try
        {
            var selected = Path.GetFullPath(SelectedPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var snapshotRoot = Path.GetFullPath(Snapshot.RootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(selected, snapshotRoot, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void RefreshVolumes()
    {
        var selectedName = SelectedVolume?.Name;
        Volumes.Clear();
        foreach (var volume in _scanService.GetVolumes()) Volumes.Add(volume);
        SelectedVolume = Volumes.FirstOrDefault(v => v.Name == selectedName) ?? Volumes.FirstOrDefault();
        RebuildDriveCards();
    }

    private void RebuildDriveCards()
    {
        _driveCards.Clear();
        var systemRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? string.Empty;
        for (var i = 0; i < Volumes.Count; i++)
        {
            var volume = Volumes[i];
            var disk = i < DiskHealth.Count ? DiskHealth[i] : null;
            _driveCards.Add(new StorageDriveCard(volume, disk, string.Equals(volume.Name, systemRoot, StringComparison.OrdinalIgnoreCase), ReferenceEquals(SelectedVolume, volume)));
        }
    }

    private void SelectDrive(object? parameter)
    {
        if (parameter is not StorageDriveCard card) return;
        SelectedVolume = Volumes.FirstOrDefault(v => v.Name == card.Volume.Name);
        SelectedPath = card.Volume.Name;
        Snapshot = null;
        CurrentDirectory = null;
        RebuildDriveCards();
        StatusMessage = $"Unidad seleccionada: {card.DisplayName}. Pulsa «Analizar unidad» para ver su mapa de espacio.";
    }

    private void RebuildTreemap()
    {
        _treemapBoxes.Clear();
        if (CurrentDirectory is { } directory)
        {
            var total = Math.Max(1L, directory.SizeBytes);
            foreach (var child in directory.Children.OrderByDescending(c => c.SizeBytes).Take(MaximumTreemapItems))
                _treemapBoxes.Add(new DiskTreemapBox(child, total));
        }
        OnPropertyChanged(nameof(HasTreemapBoxes));
        OnPropertyChanged(nameof(PrimaryBox));
        OnPropertyChanged(nameof(SecondaryBoxes));
        OnPropertyChanged(nameof(HasSecondaryBoxes));
    }

    private void RebuildItemRows()
    {
        _itemRows.Clear();
        if (CurrentDirectory is { } directory)
        {
            var total = Math.Max(1L, directory.SizeBytes);
            foreach (var child in directory.Children.OrderByDescending(c => c.SizeBytes))
                _itemRows.Add(new DiskItemRow(child, total, IsProtectedNode(child)));
        }
        OnPropertyChanged(nameof(ItemsCountText));
        NotifyCheckedChanged();
    }

    private static bool IsProtectedNode(StorageSnapshotNode node)
    {
        var protectedRoots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
        }.Where(p => !string.IsNullOrWhiteSpace(p));
        var path = node.Path.TrimEnd('\\');
        return protectedRoots.Any(root => path.Equals(root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
    }

    private void RebuildBreadcrumbs()
    {
        _breadcrumbs.Clear();
        var chain = new List<StorageSnapshotNode>();
        for (var node = CurrentDirectory; node != null; node = node.Parent)
            chain.Add(node);
        chain.Reverse();
        if (chain.Count == 0)
        {
            var driveName = SelectedVolume?.Name ?? SelectedPath;
            _breadcrumbs.Add(new PathSegment(driveName, driveName, null, true));
            return;
        }
        for (var i = 0; i < chain.Count; i++)
        {
            var node = chain[i];
            var name = node.Parent == null
                ? (SelectedVolume is { } v ? $"Unidad {v.Name.TrimEnd('\\')}" : node.Name)
                : node.Name;
            _breadcrumbs.Add(new PathSegment(name, node.Path, node, i == chain.Count - 1));
        }
    }

    private void JumpBreadcrumb(object? parameter)
    {
        if (parameter is PathSegment segment && segment.Node is { } node)
            CurrentDirectory = node;
    }

    private void SelectBox(object? parameter)
    {
        foreach (var box in _treemapBoxes)
            box.IsSelected = ReferenceEquals(box, parameter);
    }

    private void ToggleCheck(object? parameter)
    {
        if (parameter is DiskItemRow row && !row.IsProtected)
        {
            row.IsChecked = !row.IsChecked;
            NotifyCheckedChanged();
        }
    }

    private void ClearChecked()
    {
        foreach (var row in _itemRows) row.IsChecked = false;
        NotifyCheckedChanged();
    }

    private void NotifyCheckedChanged()
    {
        OnPropertyChanged(nameof(CheckedCount));
        OnPropertyChanged(nameof(HasCheckedItems));
        OnPropertyChanged(nameof(CheckedSummary));
    }

    private void BrowseFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Seleccionar carpeta para analizar", Multiselect = false };
        if (dialog.ShowDialog() == true) SelectedPath = dialog.FolderName;
    }

    private void EnterDirectory(object? parameter)
    {
        if (parameter is not StorageSnapshotNode { IsDirectory: true } directory
            || !ReferenceEquals(directory.Parent, CurrentDirectory))
            return;

        CurrentDirectory = directory;
    }

    private void GoUp()
    {
        if (CurrentDirectory?.Parent is { } parent)
            CurrentDirectory = parent;
    }

    private void OpenLocation(object? parameter)
    {
        if (parameter is not StorageSnapshotNode node) return;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = node.IsDirectory ? $"\"{node.Path}\"" : $"/select,\"{node.Path}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            StatusMessage = $"No se pudo abrir la ubicación: {ex.Message}";
            _logService.Error("Error al abrir una ubicación del análisis", ex);
        }
    }

    private async Task ScanAsync()
    {
        _scanCancellation?.Dispose();
        _scanCancellation = new CancellationTokenSource();
        var token = _scanCancellation.Token;
        IsScanning = true;
        IsPartial = false;
        IsTruncated = false;
        FilesScanned = 0;
        DirectoriesScanned = 0;
        TotalBytes = 0;
        Errors.Clear();
        StatusMessage = $"Analizando {SelectedPath}… El escaneo no modifica archivos.";

        var progress = new Progress<StorageScanProgress>(value =>
        {
            FilesScanned = value.FilesScanned;
            DirectoriesScanned = value.DirectoriesScanned;
            StatusMessage = $"Analizando… {value.FilesScanned:N0} archivos y {value.DirectoriesScanned:N0} carpetas · {value.CurrentPath}";
        });

        try
        {
            var snapshot = await _scanService.ScanAsync(SelectedPath, progress, token);
            Snapshot = snapshot;
            CurrentDirectory = snapshot.Root;
            foreach (var error in snapshot.Errors) Errors.Add(error);
            FilesScanned = snapshot.FilesScanned;
            DirectoriesScanned = snapshot.DirectoriesScanned;
            TotalBytes = snapshot.TotalFileBytes;
            IsPartial = snapshot.IsPartial;
            IsTruncated = snapshot.IsTruncated;
            StatusMessage = snapshot.IsCancelled
                ? $"Análisis cancelado: {snapshot.FilesScanned:N0} archivos y {snapshot.Errors.Count:N0} incidencias."
                : snapshot.IsTruncated
                    ? $"Análisis parcial: límite de {snapshot.MaximumEntries:N0} entradas alcanzado; {snapshot.FilesScanned:N0} archivos encontrados."
                    : snapshot.IsPartial
                        ? $"Análisis parcial: {snapshot.FilesScanned:N0} archivos, {snapshot.Errors.Count:N0} incidencias de acceso/lectura."
                        : $"Análisis completo: {snapshot.FilesScanned:N0} archivos en {snapshot.DirectoriesScanned:N0} carpetas.";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Análisis cancelado.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"No se pudo analizar la ruta: {ex.Message}";
            _logService.Error("Error al analizar almacenamiento", ex);
        }
        finally
        {
            IsScanning = false;
            _scanCancellation?.Dispose();
            _scanCancellation = null;
        }
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
        return $"{size:0.##} {units[unit]}";
    }

    public async Task RefreshDiskHealthAsync()
    {
        if (IsRefreshingDiskHealth) return;
        IsRefreshingDiskHealth = true;
        DiskHealthStatus = "Consultando estado SMART y sensores compatibles...";
        try
        {
            var disks = await _diskHealthService.GetDiskHealthAsync();
            DiskHealth.Clear();
            foreach (var disk in disks)
                DiskHealth.Add(disk);
            RebuildDriveCards();

            DiskHealthStatus = DiskHealth.Count == 0
                ? "Windows no devolvió discos físicos para consultar."
                : $"{DiskHealth.Count} discos físicos consultados. «Sin datos SMART» significa que el dispositivo o controlador no expone esa información.";
        }
        catch (Exception ex)
        {
            DiskHealthStatus = $"No se pudo consultar la salud de los discos: {ex.Message}";
            _logService.Error("Error al consultar la salud de discos", ex);
        }
        finally
        {
            IsRefreshingDiskHealth = false;
        }
    }
}

public sealed class StorageDriveCard
{
    public StorageDriveCard(StorageVolumeInfo volume, DiskHealthInfo? disk, bool isSystem, bool isSelected)
    {
        Volume = volume;
        IsSystem = isSystem;
        IsSelected = isSelected;
        var letter = volume.Name.TrimEnd('\\');
        var label = string.IsNullOrWhiteSpace(volume.Label) ? (isSystem ? "Sistema" : "Datos") : volume.Label;
        DisplayName = $"Unidad {letter} ({label})";
        UsedText = FormatGb(volume.UsedBytes);
        TotalText = $"/ {FormatGb(volume.TotalBytes)}";
        FreeText = $"{volume.FormattedAvailable} libres";
        Model = disk != null && !string.IsNullOrWhiteSpace(disk.Model) ? disk.Model : "Disco local";
        UsedPercent = volume.TotalBytes > 0 ? Math.Round(volume.UsedBytes * 100.0 / volume.TotalBytes, 1) : 0;
        SmartBadge = disk == null || !disk.SmartStatusKnown
            ? "SMART sin datos"
            : !disk.SmartOk
                ? "SMART · Revisar"
                : disk.Temperature > 0 ? $"{disk.Temperature} °C · OK" : "SMART OK";
        SmartBadgeBackground = disk == null || !disk.SmartStatusKnown
            ? "#202B46"
            : !disk.SmartOk ? "#492733" : "#173B35";
        SmartBadgeForeground = disk == null || !disk.SmartStatusKnown
            ? "#98A8C7"
            : !disk.SmartOk ? "#FF9BA5" : "#42D5A2";
    }

    public StorageVolumeInfo Volume { get; }
    public bool IsSystem { get; }
    public bool IsSelected { get; }
    public string DisplayName { get; }
    public string UsedText { get; }
    public string TotalText { get; }
    public string FreeText { get; }
    public string Model { get; }
    public double UsedPercent { get; }
    public string SmartBadge { get; }
    public string SmartBadgeBackground { get; }
    public string SmartBadgeForeground { get; }
    public string AccentColor => IsSystem ? "#648FFF" : "#43D6E6";

    private static string FormatGb(long bytes)
    {
        double gb = bytes / (1024.0 * 1024.0 * 1024.0);
        return gb >= 1.0 ? $"{gb:0.0}" : $"{gb:0.00}";
    }
}

public sealed class PathSegment
{
    public PathSegment(string name, string path, StorageSnapshotNode? node, bool isCurrent)
    {
        Name = name;
        Path = path;
        Node = node;
        IsCurrent = isCurrent;
    }

    public string Name { get; }
    public string Path { get; }
    public StorageSnapshotNode? Node { get; }
    public bool IsCurrent { get; }
    public string Foreground => IsCurrent ? "#43D6E6" : "#BAC7E1";
    public string FontWeight => IsCurrent ? "Bold" : "Normal";
}

public sealed class DiskTreemapBox : ViewModelBase
{
    private bool _isSelected;
    public DiskTreemapBox(StorageSnapshotNode node, long totalBytes)
    {
        Node = node;
        IsFolder = node.IsDirectory;
        IsSelected = false;
        var pct = totalBytes > 0 ? (int)Math.Round(node.SizeBytes * 100.0 / totalBytes) : 0;
        PercentText = $"{Math.Max(3, pct)}%";
        PreviewItems = node.Children.OrderByDescending(c => c.SizeBytes).Take(3)
            .Select(c => new TreemapPreview(c.Name, c.FormattedSize)).ToArray();
        Background = node.IsDirectory ? "#294873" : "#1D2841";
        BorderBrush = node.IsDirectory ? "#5676B3" : "#2B3855";
    }

    public StorageSnapshotNode Node { get; }
    public string Name => Node.Name;
    public string Path => Node.Path;
    public string FormattedSize => Node.FormattedSize;
    public string PercentText { get; }
    public bool IsFolder { get; }
    public string Background { get; }
    public string BorderBrush { get; }
    public IReadOnlyList<TreemapPreview> PreviewItems { get; }
    public bool HasPreview => PreviewItems.Count > 0;
    public bool IsSelected
    {
        get => _isSelected;
        set { if (SetProperty(ref _isSelected, value)) OnPropertyChanged(nameof(OutlineBrush)); }
    }
    public string OutlineBrush => IsSelected ? "#43D6E6" : BorderBrush;
}

public sealed record TreemapPreview(string Name, string Size);

public sealed class DiskItemRow : ViewModelBase
{
    private bool _isChecked;
    public DiskItemRow(StorageSnapshotNode node, long totalBytes, bool isProtected)
    {
        Node = node;
        IsProtected = isProtected;
        var pct = totalBytes > 0 ? (int)Math.Round(node.SizeBytes * 100.0 / totalBytes) : 0;
        PercentText = $"{Math.Max(3, pct)}%";
        SafetyTag = isProtected ? "Sistema protegido" : node.IsDirectory ? "Carpeta" : "Archivo";
        Icon = node.IsDirectory ? "📁" : isProtected ? "🔒" : "📄";
    }

    public StorageSnapshotNode Node { get; }
    public string Name => Node.Name;
    public string Path => Node.Path;
    public long SizeBytes => Node.SizeBytes;
    public string FormattedSize => Node.FormattedSize;
    public string PercentText { get; }
    public bool IsProtected { get; }
    public bool IsFolder => Node.IsDirectory;
    public string SafetyTag { get; }
    public string Icon { get; }
    public bool IsChecked
    {
        get => _isChecked;
        set => SetProperty(ref _isChecked, value);
    }
}
