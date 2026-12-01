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
