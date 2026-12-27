using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Wpc_SutilBox.Core;
using Wpc_SutilBox.Models;

namespace Wpc_SutilBox.ViewModels
{
    public sealed class DuplicateFilesViewModel : ViewModelBase
    {
        private readonly IDuplicateFileService _service;
        private readonly IDialogService _dialogService;
        private readonly ILogService _logService;
        private CancellationTokenSource? _scanCancellation;
        private string _selectedFolder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        private string _statusMessage = "Añade una o varias carpetas. Pipeline: tamaño → hash parcial → SHA-256. Nunca elimina automáticamente.";
        private bool _isBusy;
        private bool _hasScanResults;
        private bool _useRecycleBin = true;
        private DuplicateRetentionRule _retentionRule = DuplicateRetentionRule.Manual;
        private string[] _scannedRoots = Array.Empty<string>();
        private CleanupExecutionSummary? _lastSummary;

        public ObservableCollection<DuplicateFileRecord> DuplicateFiles { get; } = new();
        public ObservableCollection<string> RootPaths { get; } = new();
        public ObservableCollection<string> ScanIssues { get; } = new();

        public IReadOnlyList<KeyValuePair<DuplicateRetentionRule, string>> RetentionRuleOptions { get; } =
        [
            new(DuplicateRetentionRule.KeepNewest, "Conservar más reciente"),
            new(DuplicateRetentionRule.KeepOldest, "Conservar más antiguo"),
            new(DuplicateRetentionRule.Manual, "Selección manual")
        ];

        public string SelectedFolder
        {
            get => _selectedFolder;
            set
            {
                if (!SetProperty(ref _selectedFolder, value)) return;
                OnPropertyChanged(nameof(CanAddRoot));
                CommandManager.InvalidateRequerySuggested();
            }
        }

        public string StatusMessage { get => _statusMessage; private set => SetProperty(ref _statusMessage, value); }
        public bool HasScanResults { get => _hasScanResults; private set => SetProperty(ref _hasScanResults, value); }
        public bool HasScanIssues => ScanIssues.Count > 0;
        public bool CanAddRoot => !IsBusy && !string.IsNullOrWhiteSpace(SelectedFolder)
                                  && !RootPaths.Contains(SelectedFolder, StringComparer.OrdinalIgnoreCase);

        public bool UseRecycleBin
        {
            get => _useRecycleBin;
            set
            {
                if (SetProperty(ref _useRecycleBin, value))
                    OnPropertyChanged(nameof(IsPermanentDelete));
            }
        }

        public bool IsPermanentDelete => !UseRecycleBin;

        public DuplicateRetentionRule RetentionRule
        {
            get => _retentionRule;
            set
            {
                if (SetProperty(ref _retentionRule, value))
                    ApplyRetentionRule();
            }
        }

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    OnPropertyChanged(nameof(CanScan));
                    OnPropertyChanged(nameof(CanAddRoot));
                    OnPropertyChanged(nameof(CanDeleteNotKept));
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public bool CanScan => !IsBusy && RootPaths.Count > 0;
        public bool CanDeleteNotKept => !IsBusy && HasScanResults && DuplicateFiles.Any(file => file.CanDelete);
        public int KeptFiles => DuplicateFiles.Count(file => file.Keep);
        public int DeleteCandidates => DuplicateFiles.Count(file => file.CanDelete);
        public int GroupCount => DuplicateFiles.Select(f => f.GroupNumber).Distinct().Count();
        public long RecoverableBytes => DuplicateFiles.Where(f => f.CanDelete).Sum(f => f.SizeBytes);
        public string FormattedRecoverableBytes => DiskFolderEntry.FormatBytes(RecoverableBytes);

        public long TotalDuplicateWasteBytes => DuplicateFiles
            .GroupBy(f => f.GroupNumber)
            .Sum(g => Math.Max(0, g.Count() - 1) * g.First().SizeBytes);
        public string FormattedTotalDuplicateWasteBytes => DiskFolderEntry.FormatBytes(TotalDuplicateWasteBytes);

        public CleanupExecutionSummary? LastSummary
        {
            get => _lastSummary;
            private set
            {
                if (SetProperty(ref _lastSummary, value))
                    OnPropertyChanged(nameof(HasLastSummary));
            }
        }
        public bool HasLastSummary => LastSummary != null;

        public ICommand AddRootCommand { get; }
        public ICommand RemoveRootCommand { get; }
        public ICommand BrowseCommand { get; }
        public ICommand ScanCommand { get; }
        public ICommand CancelCommand { get; }
        public ICommand DeleteNotKeptCommand { get; }
        public ICommand ApplyRetentionRuleCommand { get; }

        public DuplicateFilesViewModel(IDuplicateFileService service, IDialogService dialogService, ILogService logService)
        {
            _service = service;
            _dialogService = dialogService;
            _logService = logService;
            if (Directory.Exists(SelectedFolder)) RootPaths.Add(SelectedFolder);
            RootPaths.CollectionChanged += (_, _) => OnRootPathsChanged();
            DuplicateFiles.CollectionChanged += (_, args) =>
            {
                if (args.OldItems != null)
                    foreach (DuplicateFileRecord file in args.OldItems) file.PropertyChanged -= OnDuplicateFileChanged;
                if (args.NewItems != null)
                    foreach (DuplicateFileRecord file in args.NewItems) file.PropertyChanged += OnDuplicateFileChanged;
                NotifyStatsChanged();
            };

            AddRootCommand = new RelayCommand(_ => AddRoot(), _ => CanAddRoot);
            RemoveRootCommand = new RelayCommand(parameter => RemoveRoot(parameter as string), _ => !IsBusy);
            BrowseCommand = new RelayCommand(_ => Browse(), _ => !IsBusy);
            ScanCommand = new AsyncRelayCommand(ScanAsync, () => CanScan);
            CancelCommand = new RelayCommand(_ => _scanCancellation?.Cancel(), _ => IsBusy);
            DeleteNotKeptCommand = new AsyncRelayCommand(DeleteNotKeptAsync, () => CanDeleteNotKept);
            ApplyRetentionRuleCommand = new RelayCommand(_ => ApplyRetentionRule(), _ => HasScanResults && !IsBusy);
        }

        public void ApplyRetentionRule()
        {
            if (DuplicateFiles.Count == 0 || RetentionRule == DuplicateRetentionRule.Manual)
            {
                NotifyStatsChanged();
                return;
            }

            foreach (var group in DuplicateFiles.GroupBy(f => f.GroupNumber))
            {
                var pending = group.Where(f => f.Status == DuplicateFileStatus.Pending).ToList();
                if (pending.Count == 0) continue;

                DuplicateFileRecord keeper = RetentionRule == DuplicateRetentionRule.KeepNewest
                    ? pending.OrderByDescending(f => f.LastWriteTimeUtc).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).First()
                    : pending.OrderBy(f => f.LastWriteTimeUtc).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).First();

                foreach (var record in pending)
                    record.Keep = ReferenceEquals(record, keeper);
            }

            NotifyStatsChanged();
        }

        private void Browse()
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(6, 1))
            {
                StatusMessage = "El selector de carpetas está disponible solo en Windows 7 o posterior.";
                return;
            }

            using var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                SelectedPath = SelectedFolder,
                Description = "Selecciona una ubicación para buscar duplicados"
            };
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                SelectedFolder = dialog.SelectedPath;
                AddRoot();
            }
        }

        private void AddRoot()
        {
            var path = SelectedFolder.Trim().Trim('"');
            if (!Directory.Exists(path))
            {
                StatusMessage = $"No existe o no es accesible: {path}";
                return;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                StatusMessage = $"La ruta seleccionada no es válida: {ex.Message}";
                return;
            }

            if (RootPaths.Contains(fullPath, StringComparer.OrdinalIgnoreCase)) return;
            RootPaths.Add(fullPath);
            SelectedFolder = string.Empty;
        }

        private void RemoveRoot(string? root)
        {
            if (!string.IsNullOrWhiteSpace(root)) RootPaths.Remove(root);
        }

        private void OnRootPathsChanged()
        {
            ClearDuplicateFiles();
            ScanIssues.Clear();
            HasScanResults = false;
            LastSummary = null;
            _scannedRoots = Array.Empty<string>();
            OnPropertyChanged(nameof(HasScanIssues));
            OnPropertyChanged(nameof(CanScan));
            NotifyStatsChanged();
            StatusMessage = RootPaths.Count == 0
                ? "Añade una o varias ubicaciones para analizar."
                : "Ubicaciones actualizadas. Pulsa «Analizar duplicados» para buscar coincidencias.";
        }

        private void ClearDuplicateFiles()
        {
            foreach (var file in DuplicateFiles) file.PropertyChanged -= OnDuplicateFileChanged;
            DuplicateFiles.Clear();
        }

        private void OnDuplicateFileChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(DuplicateFileRecord.Keep) or nameof(DuplicateFileRecord.Status)
                or nameof(DuplicateFileRecord.CanDelete))
            {
                NotifyStatsChanged();
            }
        }

        private void NotifyStatsChanged()
        {
            OnPropertyChanged(nameof(CanDeleteNotKept));
            OnPropertyChanged(nameof(KeptFiles));
            OnPropertyChanged(nameof(DeleteCandidates));
            OnPropertyChanged(nameof(GroupCount));
            OnPropertyChanged(nameof(RecoverableBytes));
            OnPropertyChanged(nameof(FormattedRecoverableBytes));
            OnPropertyChanged(nameof(TotalDuplicateWasteBytes));
            OnPropertyChanged(nameof(FormattedTotalDuplicateWasteBytes));
            CommandManager.InvalidateRequerySuggested();
        }

        public async Task ScanAsync()
        {
            if (IsBusy) return;
            if (RootPaths.Count == 0)
            {
                StatusMessage = "Añade al menos una ubicación antes de analizar.";
                return;
            }

            var cancellation = new CancellationTokenSource();
            _scanCancellation = cancellation;
            IsBusy = true;
            ClearDuplicateFiles();
            ScanIssues.Clear();
            HasScanResults = false;
            LastSummary = null;
            StatusMessage = "Preparando análisis (tamaño → hash parcial → SHA-256)...";

            var progress = new Progress<DuplicateScanProgress>(value =>
            {
                if (!IsBusy || value.Phase is "Completado" or "Cancelado") return;
                StatusMessage = $"{value.Phase}: {value.ScannedFiles:N0} archivos, "
                                + $"{value.HashedFiles:N0} SHA-256, {value.SkippedItems:N0} omitidos · {value.CurrentPath}";
            });

            try
            {
                var result = await _service.FindDuplicatesAsync(
                    RootPaths.ToArray(),
                    progress,
                    cancellation.Token);

                foreach (var file in result.Files)
                    DuplicateFiles.Add(file);
                foreach (var issue in result.Errors)
                    ScanIssues.Add(issue);
                _scannedRoots = result.RootPaths.ToArray();
                HasScanResults = true;

                if (RetentionRule != DuplicateRetentionRule.Manual)
                    ApplyRetentionRule();

                OnPropertyChanged(nameof(HasScanIssues));
                NotifyStatsChanged();

                var completion = result.IsCancelled
                    ? "Análisis cancelado; los grupos mostrados son parciales."
                    : result.IsTruncated
                        ? "Análisis parcial: se alcanzó el límite de entradas."
                        : result.IsPartial
                            ? "Análisis parcial; revisa los elementos omitidos."
                            : "Análisis completo.";

                StatusMessage = $"{completion} {result.ScannedFiles:N0} archivos examinados, {result.HashedFiles:N0} SHA-256, "
                                + $"{result.DuplicateGroups:N0} grupos confirmados (desperdicio total: {FormattedTotalDuplicateWasteBytes}, "
                                + $"recuperable según selección: {FormattedRecoverableBytes}).";
            }
            catch (OperationCanceledException)
            {
                StatusMessage = "Análisis cancelado. No se eliminó ningún archivo.";
            }
            catch (Exception ex)
            {
                StatusMessage = $"No se pudo completar el análisis: {ex.Message}";
                _logService.Error("Error buscando archivos duplicados", ex);
            }
            finally
            {
                cancellation.Dispose();
                _scanCancellation = null;
                IsBusy = false;
            }
        }

        public async Task DeleteNotKeptAsync()
        {
            if (IsBusy) return;
            var candidates = DuplicateFiles.Where(file => file.CanDelete).ToArray();
            if (candidates.Length == 0)
            {
                StatusMessage = "Marca como no conservadas (o aplica una regla de conservación) las copias que quieras eliminar.";
                return;
            }

            var unsafeGroup = DuplicateFiles.GroupBy(file => file.GroupNumber)
                .FirstOrDefault(group => group.Any(file => file.Status != DuplicateFileStatus.Deleted)
                                         && group.Where(file => file.Status != DuplicateFileStatus.Deleted).All(file => !file.Keep));
            if (unsafeGroup != null)
            {
                StatusMessage = $"El grupo {unsafeGroup.Key} debe conservar al menos una copia.";
                await _dialogService.ShowMessage(StatusMessage, "Revisa el grupo de duplicados");
                return;
            }

            long totalSelectedBytes = candidates.Sum(c => c.SizeBytes);
            string actionTarget = UseRecycleBin
                ? "se enviarán a la Papelera de reciclaje"
                : "SE ELIMINARÁN PERMANENTEMENTE (sin Papelera)";

            var confirmed = await _dialogService.ShowConfirmation(
                $"Las {candidates.Length} copias seleccionadas ({DiskFolderEntry.FormatBytes(totalSelectedBytes)}) {actionTarget} tras revalidar ruta, tamaño y SHA-256. ¿Deseas continuar?",
                "Confirmar eliminación de duplicados");
            if (!confirmed) return;

            if (!UseRecycleBin)
            {
                var doubleConfirm = await _dialogService.ShowConfirmation(
                    $"Has desactivado la Papelera de reciclaje. Esta acción borrará permanentemente {candidates.Length} archivos ({DiskFolderEntry.FormatBytes(totalSelectedBytes)}). ¿Confirmar borrado permanente?",
                    "Confirmación de borrado permanente");
                if (!doubleConfirm) return;
            }

            using var cancellation = new CancellationTokenSource();
            _scanCancellation = cancellation;
            IsBusy = true;
            StatusMessage = "Revalidando y procesando copias seleccionadas...";

            try
            {
                var result = await _service.DeleteDuplicatesAsync(candidates, _scannedRoots, UseRecycleBin, cancellation.Token);
                var skippedItems = new List<CleanupFileResult>();

                foreach (var fileResult in result.Files)
                {
                    var file = DuplicateFiles.FirstOrDefault(item =>
                        string.Equals(item.Path, fileResult.Path, StringComparison.OrdinalIgnoreCase));
                    file?.SetOperationResult(fileResult);

                    if (fileResult.Status is DuplicateFileStatus.Skipped or DuplicateFileStatus.Failed or DuplicateFileStatus.Cancelled)
                    {
                        var outcome = fileResult.Status switch
                        {
                            DuplicateFileStatus.Skipped => CleanupFileOutcome.Skipped,
                            DuplicateFileStatus.Cancelled => CleanupFileOutcome.Cancelled,
                            _ => CleanupFileOutcome.Failed
                        };
                        skippedItems.Add(new CleanupFileResult(fileResult.Path, file?.SizeBytes ?? 0, outcome, fileResult.Message));
                    }
                }

                LastSummary = new CleanupExecutionSummary
                {
                    BytesFreed = result.BytesFreed,
                    DeletedCount = result.DeletedFiles,
                    SkippedCount = result.SkippedFiles,
                    FailedCount = result.FailedFiles,
                    UsedRecycleBin = UseRecycleBin,
                    WasCancelled = result.CancelledFiles > 0,
                    SkippedOrFailedItems = skippedItems
                };

                NotifyStatsChanged();
                StatusMessage = $"Liberado: {LastSummary.FormattedBytesFreed} · Eliminados: {result.DeletedFiles} · Omitidos: {result.SkippedFiles} · Fallidos: {result.FailedFiles}.";
                _logService.Info($"Eliminación de duplicados ({LastSummary.ModeLabel}): {result.DeletedFiles} eliminados, {result.SkippedFiles} omitidos, {result.FailedFiles} fallidos.");
            }
            catch (Exception ex)
            {
                StatusMessage = $"No se pudieron eliminar las copias seleccionadas: {ex.Message}";
                _logService.Error("Error eliminando copias duplicadas", ex);
            }
            finally
            {
                _scanCancellation = null;
                IsBusy = false;
            }
        }
    }
}
