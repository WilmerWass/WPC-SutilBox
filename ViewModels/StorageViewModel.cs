using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;
using Wpc_SutilBox.Core;
using Wpc_SutilBox.Models;

namespace Wpc_SutilBox.ViewModels;

public sealed class StorageViewModel : ViewModelBase
{
    private const int MaxTreemapFolders = 24;
    private const int AutoInUseProbeLimit = 250;

    private readonly IStorageScanService _scanService;
    private readonly IDiskHealthService _diskHealthService;
    private readonly IDiskMapService _diskMapService;
    private readonly ISafeFileOperationsService _safeOps;
    private readonly IDialogService _dialogService;
    private readonly ILogService _logService;

    private readonly Stack<string> _backHistory = new();
    private CancellationTokenSource? _navigationCts;
    private bool _hasLoadedInitialDirectory;
    private bool _suppressVolumeNavigation;

    private StorageVolumeInfo? _selectedVolume;
    private string _selectedPath = string.Empty;
    private string _activePath = string.Empty;
    private string _addressBarText = string.Empty;
    private string _statusMessage = "Navega por tus carpetas bajo demanda; no se escanea todo el disco al iniciar.";
    private string _fileSearchText = string.Empty;
    private string _selectedExtensionFilter = "Todas";
    private FileSizeFilterOption _selectedSizeFilter = FileSizeFilterOption.All;

    private bool _isLoadingDirectory;
    private bool _isSizingFolders;
    private bool _isRefreshingDiskHealth;
    private string _diskHealthStatus = "La salud SMART todavía no se ha consultado.";
    private bool _useRecycleBin = true;
    private bool _isActivePathProtected;
    private string _activePathBlockReason = string.Empty;
    private DiskFolderEntry? _targetedFolder;
    private DiskFileEntry? _selectedFile;
    private int _omittedCount;
    private long _activeFoldersTotalBytes;

    public StorageViewModel(
        IStorageScanService scanService,
        IDiskHealthService diskHealthService,
        ILogService logService,
        IDiskMapService? diskMapService = null,
        ISafeFileOperationsService? safeOps = null,
        IDialogService? dialogService = null)
    {
        _scanService = scanService;
        _diskHealthService = diskHealthService;
        _logService = logService;
        _safeOps = safeOps ?? new SafeFileOperationsService();
        _diskMapService = diskMapService ?? new DiskMapService(_safeOps, logService);
        _dialogService = dialogService ?? new DialogService();

        Volumes = new ObservableCollection<StorageVolumeInfo>(_scanService.GetVolumes());
        DiskHealth = new ObservableCollection<DiskHealthInfo>();
        DriveCards = new ObservableCollection<StorageDriveCard>();
        Breadcrumbs = new ObservableCollection<PathBreadcrumbSegment>();
        AllFolders = new ObservableCollection<DiskFolderEntry>();
        TreemapFolders = new ObservableCollection<DiskFolderEntry>();
        OverflowFolders = new ObservableCollection<DiskFolderEntry>();
        LooseFiles = new ObservableCollection<DiskFileEntry>();
        OmittedItems = new ObservableCollection<StorageScanError>();
        AvailableExtensions = new ObservableCollection<string> { "Todas" };

        LooseFilesView = CollectionViewSource.GetDefaultView(LooseFiles);
        LooseFilesView.Filter = FilterLooseFile;

        if (Volumes.Count > 0)
        {
            _suppressVolumeNavigation = true;
            SelectedVolume = Volumes[0];
            _suppressVolumeNavigation = false;
            SelectedPath = Volumes[0].Name;
            _activePath = Volumes[0].Name;
            _addressBarText = Volumes[0].Name;
        }

        NavigateToAddressCommand = new AsyncRelayCommand(() => NavigateToAddressAsync(), () => !string.IsNullOrWhiteSpace(AddressBarText));
        EnterFolderCommand = new AsyncRelayCommand(EnterFolderAsync, p => p is DiskFolderEntry);
        SelectDriveCommand = new AsyncRelayCommand(SelectDriveAsync, p => p is StorageDriveCard or StorageVolumeInfo);
        JumpBreadcrumbCommand = new AsyncRelayCommand(JumpBreadcrumbAsync, p => p is PathBreadcrumbSegment);
        GoBackCommand = new AsyncRelayCommand(() => GoBackAsync(), () => CanGoBack);
        GoUpCommand = new AsyncRelayCommand(() => GoUpAsync(), () => CanGoUp);
        RefreshCommand = new AsyncRelayCommand(() => RefreshActivePathAsync());
        CancelSizingCommand = new RelayCommand(() => _navigationCts?.Cancel(), () => IsSizingFolders);
        BrowseFolderCommand = new AsyncRelayCommand(() => BrowseFolderAsync());
        RefreshVolumesCommand = new RelayCommand(() => RefreshVolumes());
        RefreshDiskHealthCommand = new AsyncRelayCommand(RefreshDiskHealthAsync, () => !IsRefreshingDiskHealth);

        TargetFolderForActionCommand = new RelayCommand(p => TargetedFolder = p as DiskFolderEntry);
        ClearTargetFolderCommand = new RelayCommand(() => TargetedFolder = null);
        DeleteFolderCommand = new AsyncRelayCommand(() => DeleteFolderAsync(), () => CanDeleteTargetFolder);

        OpenFileLocationCommand = new RelayCommand(OpenFileLocation, p => p is DiskFileEntry || SelectedFile != null || !string.IsNullOrWhiteSpace(ActivePath));
        OpenFolderInExplorerCommand = new RelayCommand(OpenFolderInExplorer);
        MoveSelectedFilesCommand = new AsyncRelayCommand(MoveSelectedFilesAsync, p => HasMoveOrDeleteTargets(p));
        DeleteSelectedFilesCommand = new AsyncRelayCommand(DeleteSelectedFilesAsync, p => HasMoveOrDeleteTargets(p));
        ClearFileFiltersCommand = new RelayCommand(_ =>
        {
            FileSearchText = string.Empty;
            SelectedExtensionFilter = "Todas";
            SelectedSizeFilter = FileSizeFilterOption.All;
        });

        // Legacy command alias
        ScanCommand = RefreshCommand;

        RebuildDriveCards();
        RebuildBreadcrumbs();
        UpdateFolderProtectionState();
    }

    public ObservableCollection<StorageVolumeInfo> Volumes { get; }
    public ObservableCollection<DiskHealthInfo> DiskHealth { get; }
    public ObservableCollection<StorageDriveCard> DriveCards { get; }
    public ObservableCollection<PathBreadcrumbSegment> Breadcrumbs { get; }
    public ObservableCollection<DiskFolderEntry> AllFolders { get; }
    public ObservableCollection<DiskFolderEntry> TreemapFolders { get; }
    public ObservableCollection<DiskFolderEntry> OverflowFolders { get; }
    public ObservableCollection<DiskFileEntry> LooseFiles { get; }
    public ICollectionView LooseFilesView { get; }
    public ObservableCollection<StorageScanError> OmittedItems { get; }
    public ObservableCollection<string> AvailableExtensions { get; }

    public IReadOnlyList<KeyValuePair<FileSizeFilterOption, string>> SizeFilterOptions { get; } =
    [
        new(FileSizeFilterOption.All, "Cualquier tamaño"),
        new(FileSizeFilterOption.Over1Mb, "Mayor de 1 MB"),
        new(FileSizeFilterOption.Over10Mb, "Mayor de 10 MB"),
        new(FileSizeFilterOption.Over100Mb, "Mayor de 100 MB"),
        new(FileSizeFilterOption.Over1Gb, "Mayor de 1 GB")
    ];

    public ICommand NavigateToAddressCommand { get; }
    public ICommand EnterFolderCommand { get; }
    public ICommand SelectDriveCommand { get; }
    public ICommand JumpBreadcrumbCommand { get; }
    public ICommand GoBackCommand { get; }
    public ICommand GoUpCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand ScanCommand { get; }
    public ICommand CancelSizingCommand { get; }
    public ICommand BrowseFolderCommand { get; }
    public ICommand RefreshVolumesCommand { get; }
    public ICommand RefreshDiskHealthCommand { get; }
    public ICommand TargetFolderForActionCommand { get; }
    public ICommand ClearTargetFolderCommand { get; }
    public ICommand DeleteFolderCommand { get; }
    public ICommand OpenFileLocationCommand { get; }
    public ICommand OpenFolderInExplorerCommand { get; }
    public ICommand MoveSelectedFilesCommand { get; }
    public ICommand DeleteSelectedFilesCommand { get; }
    public ICommand ClearFileFiltersCommand { get; }

    public StorageVolumeInfo? SelectedVolume
    {
        get => _selectedVolume;
        set
        {
            if (SetProperty(ref _selectedVolume, value) && value is not null)
            {
                RebuildDriveCards();
                if (!_suppressVolumeNavigation)
                {
                    SelectedPath = value.Name;
                    _ = LoadDirectoryAsync(value.Name, pushHistory: true);
                }
            }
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
            }
        }
    }

    public string ActivePath
    {
        get => _activePath;
        private set
        {
            if (!SetProperty(ref _activePath, value)) return;
            SelectedPath = value;
            AddressBarText = value;
            OnPropertyChanged(nameof(CurrentPath));
            OnPropertyChanged(nameof(ActiveFolderName));
            OnPropertyChanged(nameof(CanGoUp));
            RebuildBreadcrumbs();
            SyncSelectedVolumeFromPath(value);
            UpdateFolderProtectionState();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public string AddressBarText
    {
        get => _addressBarText;
        set
        {
            if (SetProperty(ref _addressBarText, value))
                CommandManager.InvalidateRequerySuggested();
        }
    }

    public string CurrentPath => string.IsNullOrWhiteSpace(ActivePath) ? SelectedPath : ActivePath;
    public string ActiveFolderName
    {
        get
        {
            if (string.IsNullOrWhiteSpace(ActivePath)) return "Sin seleccionar";
            var trimmed = Path.TrimEndingDirectorySeparator(ActivePath);
            var name = Path.GetFileName(trimmed);
            return string.IsNullOrWhiteSpace(name) ? ActivePath : name;
        }
    }

    public string StatusMessage { get => _statusMessage; private set => SetProperty(ref _statusMessage, value); }

    public string FileSearchText
    {
        get => _fileSearchText;
        set
        {
            if (SetProperty(ref _fileSearchText, value))
                RefreshLooseFilesFilter();
        }
    }

    public string SelectedExtensionFilter
    {
        get => _selectedExtensionFilter;
        set
        {
            if (SetProperty(ref _selectedExtensionFilter, value))
                RefreshLooseFilesFilter();
        }
    }

    public FileSizeFilterOption SelectedSizeFilter
    {
        get => _selectedSizeFilter;
        set
        {
            if (SetProperty(ref _selectedSizeFilter, value))
                RefreshLooseFilesFilter();
        }
    }

    public bool IsLoadingDirectory { get => _isLoadingDirectory; private set => SetProperty(ref _isLoadingDirectory, value); }
    public bool IsSizingFolders
    {
        get => _isSizingFolders;
        private set
        {
            if (SetProperty(ref _isSizingFolders, value))
                CommandManager.InvalidateRequerySuggested();
        }
    }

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

    public bool UseRecycleBin
    {
        get => _useRecycleBin;
        set
        {
            if (SetProperty(ref _useRecycleBin, value))
                OnPropertyChanged(nameof(IsPermanentDelete));
        }
    }

    public bool IsPermanentDelete
    {
        get => !UseRecycleBin;
        set => UseRecycleBin = !value;
    }

    public bool CanGoBack => _backHistory.Count > 0;
    public bool CanGoUp
    {
        get
        {
            if (string.IsNullOrWhiteSpace(ActivePath)) return false;
            try { return Directory.GetParent(Path.TrimEndingDirectorySeparator(ActivePath)) != null; }
            catch { return false; }
        }
    }

    public bool HasFolders => AllFolders.Count > 0;
    public bool HasOverflowFolders => OverflowFolders.Count > 0;
    public string OverflowFoldersSummary => $"Otras {OverflowFolders.Count:N0} carpetas menores (haz clic para entrar)";
    public string ActiveFoldersTotalText => IsSizingFolders
        ? $"~{DiskFolderEntry.FormatBytes(_activeFoldersTotalBytes)} (calculando…)"
        : DiskFolderEntry.FormatBytes(_activeFoldersTotalBytes);

    public DiskFolderEntry? TargetedFolder
    {
        get => _targetedFolder;
        set
        {
            if (SetProperty(ref _targetedFolder, value))
            {
                foreach (var f in AllFolders)
                    f.IsSelectedForAction = ReferenceEquals(f, value);
                UpdateFolderProtectionState();
            }
        }
    }

    public DiskFileEntry? SelectedFile
    {
        get => _selectedFile;
        set
        {
            if (SetProperty(ref _selectedFile, value))
            {
                if (value is { IsProtected: false, IsInUse: false })
                    value.IsInUse = _safeOps.IsFileInUse(value.FullPath);
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public bool IsDeleteFolderBlocked { get => _isActivePathProtected; private set => SetProperty(ref _isActivePathProtected, value); }
    public string DeleteFolderBlockedReason { get => _activePathBlockReason; private set => SetProperty(ref _activePathBlockReason, value); }
    public bool CanDeleteTargetFolder => !IsDeleteFolderBlocked && !string.IsNullOrWhiteSpace(GetTargetFolderPathForDeletion());
    public string DeleteFolderButtonLabel => TargetedFolder != null
        ? $"Borrar carpeta ({TargetedFolder.Name})"
        : $"Borrar carpeta ({ActiveFolderName})";

    public int OmittedCount
    {
        get => _omittedCount;
        private set
        {
            if (SetProperty(ref _omittedCount, value))
            {
                OnPropertyChanged(nameof(HasOmittedItems));
                OnPropertyChanged(nameof(OmittedCounterText));
            }
        }
    }
    public bool HasOmittedItems => OmittedCount > 0;
    public string OmittedCounterText => $"{OmittedCount:N0} elementos omitidos (acceso denegado / junctions / rutas largas)";

    public int FilteredFilesCount => LooseFilesView.Cast<object>().Count();
    public string FilteredFilesTotalSizeText => DiskFolderEntry.FormatBytes(LooseFilesView.Cast<DiskFileEntry>().Sum(f => f.SizeBytes));

    // Legacy compatibility properties for existing code/tests
    public StorageSnapshot? Snapshot => null;
    public bool IsSnapshotStale => false;

    public async Task EnsureInitialDirectoryLoadedAsync()
    {
        if (_hasLoadedInitialDirectory) return;
        _hasLoadedInitialDirectory = true;

        var initialPath = !string.IsNullOrWhiteSpace(ActivePath)
            ? ActivePath
            : Volumes.FirstOrDefault()?.Name ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        if (!string.IsNullOrWhiteSpace(initialPath))
            await LoadDirectoryAsync(initialPath, pushHistory: false);
    }

    public async Task NavigateToAddressAsync()
    {
        var candidate = AddressBarText?.Trim().Trim('"') ?? string.Empty;
        if (string.IsNullOrWhiteSpace(candidate))
            return;

        var expanded = Environment.ExpandEnvironmentVariables(candidate);
        await LoadDirectoryAsync(expanded, pushHistory: true);
    }

    public async Task RefreshActivePathAsync()
    {
        RefreshVolumes();
        if (!string.IsNullOrWhiteSpace(ActivePath))
        {
            _diskMapService.InvalidateCache(ActivePath);
            await LoadDirectoryAsync(ActivePath, pushHistory: false);
        }
        await RefreshDiskHealthAsync();
    }

    public async Task LoadDirectoryAsync(string targetPath, bool pushHistory)
    {
        if (string.IsNullOrWhiteSpace(targetPath)) return;

        string normalizedTarget;
        try
        {
            normalizedTarget = Path.GetFullPath(_safeOps.ToDisplayPath(Environment.ExpandEnvironmentVariables(targetPath.Trim().Trim('"'))));
        }
        catch (Exception ex)
        {
            StatusMessage = $"La ruta no es válida: {ex.Message}";
            return;
        }

        if (!Directory.Exists(_safeOps.NormalizePathForIo(normalizedTarget)))
        {
            StatusMessage = $"No existe o no es accesible: {normalizedTarget}";
            return;
        }

        if (pushHistory && !string.IsNullOrWhiteSpace(ActivePath)
            && !string.Equals(Path.TrimEndingDirectorySeparator(ActivePath), Path.TrimEndingDirectorySeparator(normalizedTarget), StringComparison.OrdinalIgnoreCase))
        {
            _backHistory.Push(ActivePath);
            OnPropertyChanged(nameof(CanGoBack));
        }

        _navigationCts?.Cancel();
        _navigationCts?.Dispose();
        var cts = new CancellationTokenSource();
        _navigationCts = cts;
        var token = cts.Token;

        IsLoadingDirectory = true;
        IsSizingFolders = false;
        TargetedFolder = null;
        SelectedFile = null;
        StatusMessage = $"Abriendo {normalizedTarget}…";

        try
        {
            var snapshot = await _diskMapService.LoadDirectoryAsync(normalizedTarget, token);
            if (token.IsCancellationRequested) return;

            _hasLoadedInitialDirectory = true;
            ActivePath = snapshot.DirectoryPath;

            AllFolders.Clear();
            foreach (var folder in snapshot.Folders) AllFolders.Add(folder);

            LooseFiles.Clear();
            foreach (var file in snapshot.Files) LooseFiles.Add(file);

            OmittedItems.Clear();
            foreach (var omitted in snapshot.OmittedItems) OmittedItems.Add(omitted);
            OmittedCount = snapshot.SkippedCount;

            RebuildAvailableExtensions();
            RefreshLooseFilesFilter();
            RebuildTreemapSlices();
            OnPropertyChanged(nameof(HasFolders));

            StatusMessage = $"{AllFolders.Count:N0} carpetas y {LooseFiles.Count:N0} archivos sueltos en {ActivePath}.";

            // Start asynchronous low-RAM subfolder size calculation & in-use probe
            if (AllFolders.Any(f => f.IsSizing && !f.IsReparsePoint))
            {
                IsSizingFolders = true;
                _ = MeasureFoldersInBackgroundAsync(AllFolders.ToArray(), token);
            }

            if (LooseFiles.Count > 0)
            {
                _ = _diskMapService.RefreshInUseFlagsAsync(LooseFiles.ToArray(), AutoInUseProbeLimit, token);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = $"No se pudo leer {normalizedTarget}: {ex.Message}";
            _logService.Error($"Error cargando carpeta {normalizedTarget}", ex);
        }
        finally
        {
            IsLoadingDirectory = false;
        }
    }

    private async Task MeasureFoldersInBackgroundAsync(IReadOnlyList<DiskFolderEntry> folders, CancellationToken token)
    {
        var lastUiTick = Environment.TickCount64;
        var omittedGate = new object();

        void OnFolderUpdated()
        {
            long now = Environment.TickCount64;
            if (now - lastUiTick < 150) return;
            lastUiTick = now;
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
                dispatcher.BeginInvoke(RebuildTreemapSlices);
            else
                RebuildTreemapSlices();
        }

        void OnOmitted(StorageScanError error)
        {
            lock (omittedGate)
            {
                var dispatcher = Application.Current?.Dispatcher;
                void AddOnUi()
                {
                    OmittedCount++;
                    if (OmittedItems.Count < 300)
                        OmittedItems.Add(error);
                }
                if (dispatcher != null && !dispatcher.CheckAccess())
                    dispatcher.BeginInvoke(AddOnUi);
                else
                    AddOnUi();
            }
        }

        try
        {
            await _diskMapService.ComputeFolderSizesAsync(folders, OnFolderUpdated, OnOmitted, token);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                var dispatcher = Application.Current?.Dispatcher;
                void FinalizeUi()
                {
                    IsSizingFolders = false;
                    RebuildTreemapSlices();
                }
                if (dispatcher != null && !dispatcher.CheckAccess())
                    _ = dispatcher.BeginInvoke(FinalizeUi);
                else
                    FinalizeUi();
            }
        }
    }

    private void RebuildTreemapSlices()
    {
        var ordered = AllFolders
            .OrderByDescending(f => f.SizeBytes)
            .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        long totalBytes = ordered.Sum(f => Math.Max(0, f.SizeBytes));
        _activeFoldersTotalBytes = totalBytes;

        foreach (var folder in ordered)
        {
            if (folder.IsReparsePoint)
            {
                folder.PercentOfParent = 0;
                folder.SizeTier = TreemapSizeTier.Small;
                continue;
            }

            if (folder.IsSizing && folder.SizeBytes == 0)
            {
                folder.PercentOfParent = 0;
                folder.SizeTier = TreemapSizeTier.Computing;
                continue;
            }

            double pct = totalBytes > 0 ? folder.SizeBytes * 100.0 / totalBytes : 0;
            folder.PercentOfParent = pct;
            folder.SizeTier = pct >= 35 || folder.SizeBytes >= 10L * 1024 * 1024 * 1024
                ? TreemapSizeTier.VeryLarge
                : pct >= 15 || folder.SizeBytes >= 1024L * 1024 * 1024
                    ? TreemapSizeTier.Large
                    : pct >= 4 || folder.SizeBytes >= 100L * 1024 * 1024
                        ? TreemapSizeTier.Medium
                        : TreemapSizeTier.Small;
        }

        TreemapFolders.Clear();
        foreach (var f in ordered.Take(MaxTreemapFolders))
            TreemapFolders.Add(f);

        OverflowFolders.Clear();
        foreach (var f in ordered.Skip(MaxTreemapFolders))
            OverflowFolders.Add(f);

        OnPropertyChanged(nameof(HasOverflowFolders));
        OnPropertyChanged(nameof(OverflowFoldersSummary));
        OnPropertyChanged(nameof(ActiveFoldersTotalText));
    }

    private Task EnterFolderAsync(object? parameter)
    {
        if (parameter is not DiskFolderEntry folder) return Task.CompletedTask;
        if (folder.IsReparsePoint)
        {
            StatusMessage = $"«{folder.Name}» es un punto de reanálisis (junction) omitido para evitar bucles.";
            return Task.CompletedTask;
        }
        return LoadDirectoryAsync(folder.FullPath, pushHistory: true);
    }

    private Task SelectDriveAsync(object? parameter)
    {
        var volume = parameter switch
        {
            StorageDriveCard card => card.Volume,
            StorageVolumeInfo vol => vol,
            _ => null
        };
        if (volume == null) return Task.CompletedTask;

        _suppressVolumeNavigation = true;
        SelectedVolume = Volumes.FirstOrDefault(v => string.Equals(v.Name, volume.Name, StringComparison.OrdinalIgnoreCase)) ?? volume;
        _suppressVolumeNavigation = false;
        RebuildDriveCards();
        return LoadDirectoryAsync(volume.Name, pushHistory: true);
    }

    private Task JumpBreadcrumbAsync(object? parameter)
    {
        if (parameter is not PathBreadcrumbSegment segment || string.IsNullOrWhiteSpace(segment.FullPath))
            return Task.CompletedTask;
        return LoadDirectoryAsync(segment.FullPath, pushHistory: true);
    }

    private async Task GoBackAsync()
    {
        while (_backHistory.Count > 0)
        {
            var previous = _backHistory.Pop();
            OnPropertyChanged(nameof(CanGoBack));
            if (Directory.Exists(_safeOps.NormalizePathForIo(previous)))
            {
                await LoadDirectoryAsync(previous, pushHistory: false);
                return;
            }
        }
        OnPropertyChanged(nameof(CanGoBack));
    }

    private Task GoUpAsync()
    {
        if (string.IsNullOrWhiteSpace(ActivePath)) return Task.CompletedTask;
        try
        {
            var parent = Directory.GetParent(Path.TrimEndingDirectorySeparator(ActivePath));
            if (parent != null)
                return LoadDirectoryAsync(parent.FullName, pushHistory: true);
        }
        catch { }
        return Task.CompletedTask;
    }

    private async Task BrowseFolderAsync()
    {
        var dialog = new OpenFolderDialog { Title = "Seleccionar carpeta para explorar", Multiselect = false };
        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
            await LoadDirectoryAsync(dialog.FolderName, pushHistory: true);
    }

    private void OpenFileLocation(object? parameter)
    {
        var file = parameter as DiskFileEntry ?? SelectedFile;
        var targetPath = file?.FullPath ?? ActivePath;
        if (string.IsNullOrWhiteSpace(targetPath)) return;

        try
        {
            var args = file != null ? $"/select,\"{file.FullPath}\"" : $"\"{targetPath}\"";
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = args,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            StatusMessage = $"No se pudo abrir la ubicación: {ex.Message}";
            _logService.Error("Error abriendo ubicación en Explorador", ex);
        }
    }

    private void OpenFolderInExplorer(object? parameter)
    {
        var path = (parameter as DiskFolderEntry)?.FullPath ?? TargetedFolder?.FullPath ?? ActivePath;
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{path}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            StatusMessage = $"No se pudo abrir la carpeta: {ex.Message}";
        }
    }

    private async Task MoveSelectedFilesAsync(object? parameter)
    {
        var targets = ResolveTargetFiles(parameter);
        if (targets.Count == 0) return;

        var protectedFiles = targets.Where(f => f.IsProtected).ToArray();
        if (protectedFiles.Length == targets.Count)
        {
            await _dialogService.ShowMessage("Los archivos seleccionados pertenecen a rutas protegidas del sistema y no se pueden mover.", "Ruta protegida");
            return;
        }

        var dialog = new OpenFolderDialog { Title = "Seleccionar carpeta de destino", Multiselect = false };
        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FolderName)) return;

        string destinationDir = dialog.FolderName;
        int moved = 0;
        int skipped = 0;
        var errors = new List<string>();

        await Task.Run(() =>
        {
            foreach (var file in targets)
            {
                if (file.IsProtected)
                {
                    skipped++;
                    errors.Add($"{file.Name}: ruta protegida.");
                    continue;
                }

                if (_safeOps.MoveFile(file.FullPath, destinationDir, out _, out var reason))
                    moved++;
                else
                {
                    skipped++;
                    errors.Add($"{file.Name}: {reason}");
                }
            }
        });

        _diskMapService.InvalidateCache(ActivePath);
        _diskMapService.InvalidateCache(destinationDir);
        await LoadDirectoryAsync(ActivePath, pushHistory: false);
        StatusMessage = errors.Count == 0
            ? $"Movidos {moved:N0} archivos a {destinationDir}."
            : $"Movidos: {moved:N0} · Omitidos: {skipped:N0}. {string.Join(" | ", errors.Take(3))}";
    }

    private async Task DeleteSelectedFilesAsync(object? parameter)
    {
        var targets = ResolveTargetFiles(parameter);
        if (targets.Count == 0) return;

        var protectedCount = targets.Count(f => f.IsProtected);
        var deletable = targets.Where(f => !f.IsProtected).ToArray();
        if (deletable.Length == 0)
        {
            await _dialogService.ShowMessage("Los archivos seleccionados están en rutas protegidas del sistema y no se pueden eliminar.", "Ruta protegida");
            return;
        }

        long totalBytes = deletable.Sum(f => f.SizeBytes);
        bool hasSystemFiles = deletable.Any(f => f.IsSystem);
        string warningExtra = hasSystemFiles ? "\n⚠️ Incluye archivos marcados con atributo de Sistema." : string.Empty;
        string destinationText = UseRecycleBin ? "se enviarán a la Papelera de reciclaje" : "SE ELIMINARÁN PERMANENTEMENTE";

        bool confirmed = await _dialogService.ShowConfirmation(
            $"{deletable.Length:N0} archivo(s) ({DiskFolderEntry.FormatBytes(totalBytes)}) {destinationText}.{warningExtra}\n\n¿Deseas continuar?",
            "Confirmar eliminación de archivos");
        if (!confirmed) return;

        if (!UseRecycleBin)
        {
            bool permanentConfirmed = await _dialogService.ShowConfirmation(
                $"El borrado permanente no pasa por la Papelera y no se puede deshacer. ¿Eliminar definitivamente {deletable.Length:N0} archivo(s)?",
                "Confirmación de borrado permanente");
            if (!permanentConfirmed) return;
        }

        int deleted = 0;
        int skipped = protectedCount;
        long bytesFreed = 0;
        var reasons = new List<string>();

        await Task.Run(() =>
        {
            foreach (var file in deletable)
            {
                if (_safeOps.DeleteFile(file.FullPath, UseRecycleBin, out var reason))
                {
                    deleted++;
                    bytesFreed += file.SizeBytes;
                }
                else
                {
                    skipped++;
                    reasons.Add($"{file.Name}: {reason}");
                    if (reason.Contains("uso", StringComparison.OrdinalIgnoreCase))
                        file.IsInUse = true;
                }
            }
        });

        _diskMapService.InvalidateCache(ActivePath);
        await LoadDirectoryAsync(ActivePath, pushHistory: false);
        StatusMessage = $"Eliminados: {deleted:N0} ({DiskFolderEntry.FormatBytes(bytesFreed)}) · Omitidos: {skipped:N0}."
                        + (reasons.Count > 0 ? $" Motivo: {string.Join(" | ", reasons.Take(3))}" : string.Empty);
    }

    private async Task DeleteFolderAsync()
    {
        var targetPath = GetTargetFolderPathForDeletion();
        if (string.IsNullOrWhiteSpace(targetPath)) return;

        if (_safeOps.IsCriticalSystemPath(targetPath, out var blockReason))
        {
            await _dialogService.ShowMessage(blockReason, "Carpeta crítica protegida");
            UpdateFolderProtectionState();
            return;
        }

        bool deletingActiveFolder = string.Equals(
            Path.TrimEndingDirectorySeparator(targetPath),
            Path.TrimEndingDirectorySeparator(ActivePath),
            StringComparison.OrdinalIgnoreCase);

        string destLabel = UseRecycleBin ? "Papelera de reciclaje" : "BORRADO PERMANENTE (sin Papelera)";
        bool confirmed = await _dialogService.ShowConfirmation(
            $"¿Seguro que deseas eliminar la carpeta?\n\nRuta: {targetPath}\nDestino: {destLabel}\n\nEsta acción afectará a todo su contenido.",
            "Confirmar borrado de carpeta");
        if (!confirmed) return;

        if (!UseRecycleBin)
        {
            bool permanentConfirmed = await _dialogService.ShowConfirmation(
                $"ADVERTENCIA FINAL: «{targetPath}» se borrará permanentemente sin pasar por la Papelera. ¿Confirmar?",
                "Confirmar borrado permanente de carpeta");
            if (!permanentConfirmed) return;
        }

        string? parentPath = null;
        try { parentPath = Directory.GetParent(Path.TrimEndingDirectorySeparator(targetPath))?.FullName; }
        catch { }

        bool success = false;
        string reason = string.Empty;
        await Task.Run(() => success = _safeOps.DeleteDirectory(targetPath, UseRecycleBin, out reason));

        if (!success)
        {
            StatusMessage = $"No se pudo borrar la carpeta: {reason}";
            await _dialogService.ShowMessage(StatusMessage, "No se pudo borrar la carpeta");
            return;
        }

        _diskMapService.InvalidateCache(targetPath);
        _logService.Info($"Carpeta eliminada ({destLabel}): {targetPath}");

        if (deletingActiveFolder && !string.IsNullOrWhiteSpace(parentPath) && Directory.Exists(parentPath))
            await LoadDirectoryAsync(parentPath, pushHistory: false);
        else
            await LoadDirectoryAsync(ActivePath, pushHistory: false);

        StatusMessage = $"Carpeta eliminada ({destLabel}): {targetPath}";
    }

    public void RefreshVolumes()
    {
        var selectedName = SelectedVolume?.Name;
        Volumes.Clear();
        foreach (var volume in _diskMapService.GetVolumes()) Volumes.Add(volume);

        _suppressVolumeNavigation = true;
        SelectedVolume = Volumes.FirstOrDefault(v => string.Equals(v.Name, selectedName, StringComparison.OrdinalIgnoreCase))
                         ?? Volumes.FirstOrDefault();
        _suppressVolumeNavigation = false;
        RebuildDriveCards();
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
                : $"{DiskHealth.Count} discos físicos consultados.";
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

    private void RebuildDriveCards()
    {
        DriveCards.Clear();
        var systemRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? string.Empty;
        for (var i = 0; i < Volumes.Count; i++)
        {
            var volume = Volumes[i];
            var disk = i < DiskHealth.Count ? DiskHealth[i] : null;
            var isSelected = SelectedVolume != null && string.Equals(SelectedVolume.Name, volume.Name, StringComparison.OrdinalIgnoreCase);
            DriveCards.Add(new StorageDriveCard(volume, disk, string.Equals(volume.Name, systemRoot, StringComparison.OrdinalIgnoreCase), isSelected));
        }
    }

    private void RebuildBreadcrumbs()
    {
        Breadcrumbs.Clear();
        if (string.IsNullOrWhiteSpace(ActivePath)) return;

        try
        {
            var root = Path.GetPathRoot(ActivePath) ?? string.Empty;
            if (string.IsNullOrEmpty(root))
            {
                Breadcrumbs.Add(new PathBreadcrumbSegment(ActivePath, ActivePath, true));
                return;
            }

            var rest = ActivePath[root.Length..].Trim(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var parts = string.IsNullOrEmpty(rest)
                ? Array.Empty<string>()
                : rest.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);

            Breadcrumbs.Add(new PathBreadcrumbSegment(root.TrimEnd('\\'), root, parts.Length == 0));
            string running = root;
            for (int i = 0; i < parts.Length; i++)
            {
                running = Path.Combine(running, parts[i]);
                Breadcrumbs.Add(new PathBreadcrumbSegment(parts[i], running, i == parts.Length - 1));
            }
        }
        catch
        {
            Breadcrumbs.Add(new PathBreadcrumbSegment(ActivePath, ActivePath, true));
        }
    }

    private void SyncSelectedVolumeFromPath(string path)
    {
        var root = Path.GetPathRoot(path);
        if (string.IsNullOrWhiteSpace(root)) return;
        var match = Volumes.FirstOrDefault(v => string.Equals(v.Name, root, StringComparison.OrdinalIgnoreCase));
        if (match != null && !ReferenceEquals(SelectedVolume, match))
        {
            _suppressVolumeNavigation = true;
            SelectedVolume = match;
            _suppressVolumeNavigation = false;
            RebuildDriveCards();
        }
    }

    private string GetTargetFolderPathForDeletion() => TargetedFolder?.FullPath ?? ActivePath;

    private void UpdateFolderProtectionState()
    {
        var targetPath = GetTargetFolderPathForDeletion();
        bool blocked = _safeOps.IsCriticalSystemPath(targetPath, out var reason);
        IsDeleteFolderBlocked = blocked;
        DeleteFolderBlockedReason = blocked ? reason : "Permite borrado con confirmación explícita.";
        OnPropertyChanged(nameof(CanDeleteTargetFolder));
        OnPropertyChanged(nameof(DeleteFolderButtonLabel));
    }

    private void RebuildAvailableExtensions()
    {
        var current = SelectedExtensionFilter;
        var exts = LooseFiles
            .Select(f => f.DisplayExtension)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(e => e, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        AvailableExtensions.Clear();
        AvailableExtensions.Add("Todas");
        foreach (var ext in exts) AvailableExtensions.Add(ext);

        SelectedExtensionFilter = AvailableExtensions.Contains(current) ? current : "Todas";
    }

    private void RefreshLooseFilesFilter()
    {
        LooseFilesView.Refresh();
        OnPropertyChanged(nameof(FilteredFilesCount));
        OnPropertyChanged(nameof(FilteredFilesTotalSizeText));
    }

    private bool FilterLooseFile(object item)
    {
        if (item is not DiskFileEntry file) return false;

        if (!string.IsNullOrWhiteSpace(SelectedExtensionFilter)
            && !string.Equals(SelectedExtensionFilter, "Todas", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(file.DisplayExtension, SelectedExtensionFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        long minSize = SelectedSizeFilter switch
        {
            FileSizeFilterOption.Over1Mb => 1L * 1024 * 1024,
            FileSizeFilterOption.Over10Mb => 10L * 1024 * 1024,
            FileSizeFilterOption.Over100Mb => 100L * 1024 * 1024,
            FileSizeFilterOption.Over1Gb => 1024L * 1024 * 1024,
            _ => 0
        };
        if (file.SizeBytes < minSize) return false;

        if (!string.IsNullOrWhiteSpace(FileSearchText))
        {
            var term = FileSearchText.Trim();
            return file.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
                || file.DisplayExtension.Contains(term, StringComparison.OrdinalIgnoreCase)
                || file.FullPath.Contains(term, StringComparison.OrdinalIgnoreCase);
        }

        return true;
    }

    private IReadOnlyList<DiskFileEntry> ResolveTargetFiles(object? parameter)
    {
        if (parameter is IList list)
        {
            var items = list.Cast<object>().OfType<DiskFileEntry>().ToArray();
            if (items.Length > 0) return items;
        }
        if (parameter is DiskFileEntry single) return [single];
        return SelectedFile != null ? [SelectedFile] : Array.Empty<DiskFileEntry>();
    }

    private bool HasMoveOrDeleteTargets(object? parameter) => ResolveTargetFiles(parameter).Count > 0;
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
        SmartStatusKnown = disk != null && disk.SmartStatusKnown;
        SmartOk = disk != null && disk.SmartOk;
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
        SmartState = !SmartStatusKnown ? "Unknown" : SmartOk ? "Ok" : "Danger";
    }

    public StorageVolumeInfo Volume { get; }
    public bool IsSystem { get; }
    public bool IsSelected { get; }
    public bool SmartStatusKnown { get; }
    public bool SmartOk { get; }
    public string SmartState { get; }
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
