using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Wpc_SutilBox.Core;
using Wpc_SutilBox.Models;

namespace Wpc_SutilBox.ViewModels
{
    public class CleanupViewModel : ViewModelBase
    {
        private readonly ISystemMaintenanceService _maintenanceService;
        private readonly ICleanupWorkspaceService? _workspaceService;
        private readonly IDialogService _dialogService;
        private readonly ILogService _logService;

        private bool _isBusy;
        private CancellationTokenSource? _operationCancellation;
        private string _statusMessage = "Analiza archivos temporales, descargas antiguas o duplicados. Nada se borra sin tu confirmación.";
        private CleanupSubMode _activeSubMode = CleanupSubMode.Standard;
        private bool _useRecycleBin = true;

        // Expert mode options (ALL off by default!)
        private bool _isExpertModeEnabled;
        private bool _includeExpertUserTemp;
        private bool _includeWindowsTemp;
        private bool _includePrefetch;
        private bool _includeLogsAndDumps;
        private bool _includeOrphanFolders;

        // Downloads mode options
        private DownloadsAgeFilter _selectedDownloadsAge = DownloadsAgeFilter.OneMonth;
        private string _downloadsFolderPath = string.Empty;

        // Post-cleanup summary
        private CleanupExecutionSummary? _lastSummary;

        public CleanupViewModel(
            ISystemMaintenanceService maintenanceService,
            IDialogService dialogService,
            ILogService logService,
            ICleanupWorkspaceService? workspaceService = null,
            DuplicateFilesViewModel? duplicatesViewModel = null)
        {
            _maintenanceService = maintenanceService;
            _dialogService = dialogService;
            _logService = logService;
            _workspaceService = workspaceService;
            Duplicates = duplicatesViewModel ?? new DuplicateFilesViewModel(new DuplicateFileService(logService), dialogService, logService);
            _downloadsFolderPath = _workspaceService?.ResolveDownloadsFolderPath() ?? string.Empty;

            Duplicates.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(DuplicateFilesViewModel.LastSummary) && Duplicates.LastSummary != null)
                    LastSummary = Duplicates.LastSummary;
            };

            CleanupCandidates.CollectionChanged += (_, args) => HookCandidateCollection(args.OldItems, args.NewItems, NotifyStandardMetrics);
            ExpertCandidates.CollectionChanged += (_, args) => HookCandidateCollection(args.OldItems, args.NewItems, NotifyExpertMetrics);
            DownloadsCandidates.CollectionChanged += (_, args) => HookCandidateCollection(args.OldItems, args.NewItems, NotifyDownloadsMetrics);

            SwitchSubModeCommand = new RelayCommand(p =>
            {
                if (p is CleanupSubMode mode) ActiveSubMode = mode;
                else if (p is string s && Enum.TryParse<CleanupSubMode>(s, true, out var parsed)) ActiveSubMode = parsed;
            });

            PreviewCommand = new AsyncRelayCommand(() => PreviewCleanupAsync(), () => !IsBusy);
            CleanCommand = new AsyncRelayCommand(
                ExecuteCleanAsync,
                selectedItems => !IsBusy && selectedItems is IList selectedList
                                 && selectedList.Cast<object>().OfType<CleanupCandidate>()
                                     .Any(candidate => CleanupCandidates.Contains(candidate) && candidate.CanDelete));
            CleanCheckedStandardCommand = new AsyncRelayCommand(() => ExecuteCheckedAsync(CleanupCandidates, "limpieza estándar"), () => CanCleanCheckedStandard);
            SelectAllStandardCommand = new RelayCommand(() => SetSelection(CleanupCandidates, true), () => HasCleanupCandidates && !IsBusy);
            ClearStandardSelectionCommand = new RelayCommand(() => SetSelection(CleanupCandidates, false), () => HasCleanupCandidates && !IsBusy);

            PreviewExpertCommand = new AsyncRelayCommand(() => PreviewExpertAsync(), () => !IsBusy && IsExpertModeEnabled && HasAnyExpertOptionSelected);
            CleanExpertCommand = new AsyncRelayCommand(() => ExecuteCheckedAsync(ExpertCandidates, "modo experto"), () => CanCleanExpert);
            SelectAllExpertCommand = new RelayCommand(() => SetSelection(ExpertCandidates, true), () => HasExpertCandidates && !IsBusy);
            ClearExpertSelectionCommand = new RelayCommand(() => SetSelection(ExpertCandidates, false), () => HasExpertCandidates && !IsBusy);

            PreviewDownloadsCommand = new AsyncRelayCommand(() => PreviewDownloadsAsync(), () => !IsBusy);
            CleanDownloadsCommand = new AsyncRelayCommand(() => ExecuteCheckedAsync(DownloadsCandidates, "carpeta Descargas"), () => CanCleanDownloads);
            SelectAllDownloadsCommand = new RelayCommand(() => SetSelection(DownloadsCandidates, true), () => HasDownloadsCandidates && !IsBusy);
            ClearDownloadsSelectionCommand = new RelayCommand(() => SetSelection(DownloadsCandidates, false), () => HasDownloadsCandidates && !IsBusy);

            CancelCommand = new RelayCommand(() => _operationCancellation?.Cancel(), () => IsBusy);
        }

        public DuplicateFilesViewModel Duplicates { get; }

        public IReadOnlyList<KeyValuePair<DownloadsAgeFilter, string>> DownloadsAgeOptions { get; } =
        [
            new(DownloadsAgeFilter.OneDay, "Más de 1 día"),
            new(DownloadsAgeFilter.OneWeek, "Más de 1 semana"),
            new(DownloadsAgeFilter.OneMonth, "Más de 1 mes"),
            new(DownloadsAgeFilter.OneYear, "Más de 1 año")
        ];

        public CleanupSubMode ActiveSubMode
        {
            get => _activeSubMode;
            set
            {
                if (!SetProperty(ref _activeSubMode, value)) return;
                OnPropertyChanged(nameof(IsStandardMode));
                OnPropertyChanged(nameof(IsExpertMode));
                OnPropertyChanged(nameof(IsDownloadsMode));
                OnPropertyChanged(nameof(IsDuplicatesMode));
            }
        }

        public bool IsStandardMode => ActiveSubMode == CleanupSubMode.Standard;
        public bool IsExpertMode => ActiveSubMode == CleanupSubMode.Expert;
        public bool IsDownloadsMode => ActiveSubMode == CleanupSubMode.Downloads;
        public bool IsDuplicatesMode => ActiveSubMode == CleanupSubMode.Duplicates;

        public bool UseRecycleBin
        {
            get => _useRecycleBin;
            set
            {
                if (!SetProperty(ref _useRecycleBin, value)) return;
                Duplicates.UseRecycleBin = value;
                OnPropertyChanged(nameof(IsPermanentDelete));
                OnPropertyChanged(nameof(DeleteModeLabel));
            }
        }

        public bool IsPermanentDelete => !UseRecycleBin;
        public string DeleteModeLabel => UseRecycleBin
            ? "Destino seguro: Papelera de reciclaje"
            : "⚠️ Destino: Borrado permanente (irreversible)";

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (!SetProperty(ref _isBusy, value)) return;
                OnPropertyChanged(nameof(CanClean));
                OnPropertyChanged(nameof(CanCleanCheckedStandard));
                OnPropertyChanged(nameof(CanCleanExpert));
                OnPropertyChanged(nameof(CanCleanDownloads));
                CommandManager.InvalidateRequerySuggested();
            }
        }

        public string StatusMessage { get => _statusMessage; private set => SetProperty(ref _statusMessage, value); }

        // Standard collections (kept compatible with existing bindings & unit tests)
        public ObservableCollection<CleanupCandidate> CleanupCandidates { get; } = new();
        public ObservableCollection<CleanupIssue> PreviewIssues { get; } = new();
        public bool HasPreviewIssues => PreviewIssues.Count > 0;
        public int CleanupCandidateCount => CleanupCandidates.Count(c => c.CanDelete);
        public bool HasCleanupCandidates => CleanupCandidates.Count > 0;
        public bool CanClean => CleanupCandidates.Any(c => c.CanDelete) && !IsBusy;
        public bool CanCleanCheckedStandard => CleanupCandidates.Any(c => c.CanDelete && c.IsSelected) && !IsBusy;
        public long CleanupEstimatedBytes => CleanupCandidates.Where(c => c.CanDelete).Sum(c => c.SizeBytes);
        public string FormattedEstimatedBytes => FormatBytes(CleanupEstimatedBytes);
        public int StandardSelectedCount => CleanupCandidates.Count(c => c.CanDelete && c.IsSelected);
        public string FormattedStandardSelectedBytes => FormatBytes(CleanupCandidates.Where(c => c.CanDelete && c.IsSelected).Sum(c => c.SizeBytes));

        // Expert mode properties (strict opt-in, nothing prechecked!)
        public bool IsExpertModeEnabled
        {
            get => _isExpertModeEnabled;
            set
            {
                if (!SetProperty(ref _isExpertModeEnabled, value)) return;
                if (!value)
                {
                    IncludeExpertUserTemp = false;
                    IncludeWindowsTemp = false;
                    IncludePrefetch = false;
                    IncludeLogsAndDumps = false;
                    IncludeOrphanFolders = false;
                    ExpertCandidates.Clear();
                    NotifyExpertMetrics();
                }
                CommandManager.InvalidateRequerySuggested();
            }
        }

        public bool IncludeExpertUserTemp { get => _includeExpertUserTemp; set { if (SetProperty(ref _includeExpertUserTemp, value)) OnExpertOptionChanged(); } }
        public bool IncludeWindowsTemp { get => _includeWindowsTemp; set { if (SetProperty(ref _includeWindowsTemp, value)) OnExpertOptionChanged(); } }
        public bool IncludePrefetch { get => _includePrefetch; set { if (SetProperty(ref _includePrefetch, value)) OnExpertOptionChanged(); } }
        public bool IncludeLogsAndDumps { get => _includeLogsAndDumps; set { if (SetProperty(ref _includeLogsAndDumps, value)) OnExpertOptionChanged(); } }
        public bool IncludeOrphanFolders { get => _includeOrphanFolders; set { if (SetProperty(ref _includeOrphanFolders, value)) OnExpertOptionChanged(); } }
        public bool HasAnyExpertOptionSelected => IncludeExpertUserTemp || IncludeWindowsTemp || IncludePrefetch || IncludeLogsAndDumps || IncludeOrphanFolders;

        public ObservableCollection<CleanupCandidate> ExpertCandidates { get; } = new();
        public bool HasExpertCandidates => ExpertCandidates.Count > 0;
        public bool CanCleanExpert => IsExpertModeEnabled && ExpertCandidates.Any(c => c.CanDelete && c.IsSelected) && !IsBusy;
        public int ExpertSelectedCount => ExpertCandidates.Count(c => c.CanDelete && c.IsSelected);
        public string FormattedExpertEstimatedBytes => FormatBytes(ExpertCandidates.Where(c => c.CanDelete).Sum(c => c.SizeBytes));
        public string FormattedExpertSelectedBytes => FormatBytes(ExpertCandidates.Where(c => c.CanDelete && c.IsSelected).Sum(c => c.SizeBytes));

        // Downloads mode properties
        public DownloadsAgeFilter SelectedDownloadsAge
        {
            get => _selectedDownloadsAge;
            set => SetProperty(ref _selectedDownloadsAge, value);
        }

        public string DownloadsFolderPath { get => _downloadsFolderPath; set => SetProperty(ref _downloadsFolderPath, value); }
        public ObservableCollection<CleanupCandidate> DownloadsCandidates { get; } = new();
        public bool HasDownloadsCandidates => DownloadsCandidates.Count > 0;
        public bool CanCleanDownloads => DownloadsCandidates.Any(c => c.CanDelete && c.IsSelected) && !IsBusy;
        public int DownloadsMatchCount => DownloadsCandidates.Count(c => c.CanDelete);
        public int DownloadsSelectedCount => DownloadsCandidates.Count(c => c.CanDelete && c.IsSelected);
        public string FormattedDownloadsTotalBytes => FormatBytes(DownloadsCandidates.Where(c => c.CanDelete).Sum(c => c.SizeBytes));
        public string FormattedDownloadsSelectedBytes => FormatBytes(DownloadsCandidates.Where(c => c.CanDelete && c.IsSelected).Sum(c => c.SizeBytes));

        // Execution summary
        public CleanupExecutionSummary? LastSummary
        {
            get => _lastSummary;
            private set
            {
                if (!SetProperty(ref _lastSummary, value)) return;
                OnPropertyChanged(nameof(HasLastSummary));
                OnPropertyChanged(nameof(HasLastSkippedItems));
            }
        }
        public bool HasLastSummary => LastSummary != null;
        public bool HasLastSkippedItems => LastSummary?.SkippedOrFailedItems.Count > 0;

        public ICommand SwitchSubModeCommand { get; }
        public ICommand PreviewCommand { get; }
        public ICommand CleanCommand { get; }
        public ICommand CleanCheckedStandardCommand { get; }
        public ICommand SelectAllStandardCommand { get; }
        public ICommand ClearStandardSelectionCommand { get; }
        public ICommand PreviewExpertCommand { get; }
        public ICommand CleanExpertCommand { get; }
        public ICommand SelectAllExpertCommand { get; }
        public ICommand ClearExpertSelectionCommand { get; }
        public ICommand PreviewDownloadsCommand { get; }
        public ICommand CleanDownloadsCommand { get; }
        public ICommand SelectAllDownloadsCommand { get; }
        public ICommand ClearDownloadsSelectionCommand { get; }
        public ICommand CancelCommand { get; }

        public async Task PreviewCleanupAsync()
        {
            if (IsBusy) return;
            using var cancellation = new CancellationTokenSource();
            _operationCancellation = cancellation;
            IsBusy = true;
            LastSummary = null;
            StatusMessage = "Analizando temporales y cachés seguras...";

            var progress = new Progress<string>(msg => StatusMessage = msg);

            try
            {
                CleanupPreviewResult preview = _workspaceService != null
                    ? await _workspaceService.PreviewStandardCleanupAsync(progress, cancellation.Token)
                    : await _maintenanceService.PreviewTemporaryFilesAsync(new CleaningOptions { CleanUserTemp = true }, cancellation.Token);

                CleanupCandidates.Clear();
                PreviewIssues.Clear();
                foreach (var candidate in preview.Candidates) CleanupCandidates.Add(candidate);
                foreach (var issue in preview.Issues) PreviewIssues.Add(issue);
                NotifyStandardMetrics();
                OnPropertyChanged(nameof(HasPreviewIssues));

                var scanStatus = preview.IsCancelled
                    ? "Análisis cancelado; se muestran sólo los elementos revisados hasta ese momento."
                    : preview.IsTruncated
                        ? "Análisis parcial: se alcanzó el límite de entradas."
                        : "Análisis estándar terminado.";

                StatusMessage = $"{scanStatus} {CleanupCandidateCount} elementos ({FormattedEstimatedBytes}); "
                                + $"{preview.EntriesScanned:N0} entradas revisadas y {preview.Issues.Count:N0} omitidos.";
                _logService.Info($"Preview limpieza estándar: {CleanupCandidateCount} candidatos, {FormattedEstimatedBytes}");
            }
            catch (OperationCanceledException)
            {
                StatusMessage = "Análisis cancelado. No se eliminó ningún archivo.";
            }
            catch (Exception ex)
            {
                StatusMessage = $"Error al analizar: {ex.Message}";
                _logService.Error("Error en preview de limpieza estándar", ex);
            }
            finally
            {
                _operationCancellation = null;
                IsBusy = false;
            }
        }

        public async Task PreviewExpertAsync()
        {
            if (IsBusy || _workspaceService == null || !IsExpertModeEnabled || !HasAnyExpertOptionSelected) return;
            using var cancellation = new CancellationTokenSource();
            _operationCancellation = cancellation;
            IsBusy = true;
            LastSummary = null;
            StatusMessage = "Analizando ubicaciones de modo experto (nada se premarca)...";

            var progress = new Progress<string>(msg => StatusMessage = msg);

            try
            {
                var selection = new ExpertCleanupSelection
                {
                    IncludeUserTemp = IncludeExpertUserTemp,
                    IncludeWindowsTemp = IncludeWindowsTemp,
                    IncludePrefetch = IncludePrefetch,
                    IncludeLogsAndDumps = IncludeLogsAndDumps,
                    IncludeOrphanFolders = IncludeOrphanFolders
                };

                var preview = await _workspaceService.PreviewExpertCleanupAsync(selection, progress, cancellation.Token);
                ExpertCandidates.Clear();
                PreviewIssues.Clear();
                foreach (var candidate in preview.Candidates)
                {
                    candidate.IsSelected = false; // Strict rule: nothing pre-checked in Expert Mode
                    ExpertCandidates.Add(candidate);
                }
                foreach (var issue in preview.Issues) PreviewIssues.Add(issue);

                NotifyExpertMetrics();
                OnPropertyChanged(nameof(HasPreviewIssues));

                StatusMessage = $"Análisis experto completado: {ExpertCandidates.Count:N0} elementos encontrados ({FormattedExpertEstimatedBytes}). "
                                + "Nada está premarcado; selecciona manualmente antes de limpiar.";
            }
            catch (OperationCanceledException)
            {
                StatusMessage = "Análisis experto cancelado.";
            }
            catch (Exception ex)
            {
                StatusMessage = $"Error en análisis experto: {ex.Message}";
                _logService.Error("Error en preview de modo experto", ex);
            }
            finally
            {
                _operationCancellation = null;
                IsBusy = false;
            }
        }

        public async Task PreviewDownloadsAsync()
        {
            if (IsBusy || _workspaceService == null) return;
            using var cancellation = new CancellationTokenSource();
            _operationCancellation = cancellation;
            IsBusy = true;
            LastSummary = null;
            StatusMessage = $"Analizando carpeta Descargas ({SelectedDownloadsAge.ToDisplayLabel()})...";

            var progress = new Progress<string>(msg => StatusMessage = msg);

            try
            {
                var preview = await _workspaceService.PreviewDownloadsCleanupAsync(
                    SelectedDownloadsAge,
                    string.IsNullOrWhiteSpace(DownloadsFolderPath) ? null : DownloadsFolderPath,
                    progress,
                    cancellation.Token);

                DownloadsCandidates.Clear();
                PreviewIssues.Clear();
                foreach (var candidate in preview.Candidates) DownloadsCandidates.Add(candidate);
                foreach (var issue in preview.Issues) PreviewIssues.Add(issue);

                NotifyDownloadsMetrics();
                OnPropertyChanged(nameof(HasPreviewIssues));

                StatusMessage = DownloadsMatchCount == 0
                    ? $"No hay archivos en Descargas con antigüedad superior a {SelectedDownloadsAge.ToDisplayLabel().ToLowerInvariant()}."
                    : $"Vista previa obligatoria: {DownloadsMatchCount:N0} archivos ({FormattedDownloadsTotalBytes}) superan {SelectedDownloadsAge.ToDisplayLabel().ToLowerInvariant()}.";
            }
            catch (OperationCanceledException)
            {
                StatusMessage = "Análisis de Descargas cancelado.";
            }
            catch (Exception ex)
            {
                StatusMessage = $"Error analizando Descargas: {ex.Message}";
                _logService.Error("Error en preview de Descargas", ex);
            }
            finally
            {
                _operationCancellation = null;
                IsBusy = false;
            }
        }

        public async Task ExecuteCleanAsync(object? selectedItems)
        {
            if (IsBusy) return;

            var selectedCandidates = selectedItems is IList selectedList
                ? selectedList.Cast<object>().OfType<CleanupCandidate>()
                    .Where(candidate => CleanupCandidates.Contains(candidate) && candidate.CanDelete).Distinct().ToList()
                : new List<CleanupCandidate>();
            if (selectedCandidates.Count == 0)
            {
                StatusMessage = "Selecciona uno o varios archivos revisados antes de limpiar.";
                return;
            }

            long selectedBytes = selectedCandidates.Sum(candidate => candidate.SizeBytes);

            var confirmed = await _dialogService.ShowConfirmation(
                $"Se intentarán eliminar los {selectedCandidates.Count} archivos seleccionados ({FormatBytes(selectedBytes)}). ¿Deseas continuar?",
                "Confirmar limpieza");

            if (!confirmed) return;

            if (_workspaceService != null)
            {
                if (!UseRecycleBin)
                {
                    var doubleConfirm = await _dialogService.ShowConfirmation(
                        $"Has elegido BORRADO PERMANENTE (sin Papelera) para {selectedCandidates.Count} archivos ({FormatBytes(selectedBytes)}). ¿Confirmar?",
                        "Confirmar borrado permanente");
                    if (!doubleConfirm) return;
                }

                await RunCleanupBatchAsync(selectedCandidates, NotifyStandardMetrics);
                return;
            }

            // Legacy path used by direct unit tests without ICleanupWorkspaceService
            IsBusy = true;
            using var cancellation = new CancellationTokenSource();
            _operationCancellation = cancellation;
            StatusMessage = "Limpiando archivos...";

            try
            {
                var result = await _maintenanceService.CleanTemporaryFilesAsync(selectedCandidates, cancellation.Token);
                foreach (var fileResult in result.FileResults)
                {
                    var candidate = selectedCandidates.FirstOrDefault(item =>
                        string.Equals(item.Path, fileResult.Path, StringComparison.OrdinalIgnoreCase));
                    candidate?.SetResult(fileResult);
                }

                NotifyStandardMetrics();
                StatusMessage = result.ToString();
                _logService.Info($"Limpieza completada: {result}");
            }
            catch (OperationCanceledException)
            {
                StatusMessage = "Limpieza cancelada. Revisa los resultados antes de volver a intentarlo.";
            }
            catch (Exception ex)
            {
                StatusMessage = $"Error al limpiar: {ex.Message}";
                _logService.Error("Error en limpieza", ex);
            }
            finally
            {
                _operationCancellation = null;
                IsBusy = false;
            }
        }

        private async Task ExecuteCheckedAsync(ObservableCollection<CleanupCandidate> source, string label)
        {
            if (IsBusy || _workspaceService == null) return;
            var targets = source.Where(c => c.CanDelete && c.IsSelected).ToArray();
            if (targets.Length == 0)
            {
                StatusMessage = "Marca al menos un elemento en la lista antes de ejecutar la limpieza.";
                return;
            }

            long totalBytes = targets.Sum(t => t.SizeBytes);
            string destLabel = UseRecycleBin ? "se enviarán a la Papelera de reciclaje" : "SE ELIMINARÁN PERMANENTEMENTE";

            var confirmed = await _dialogService.ShowConfirmation(
                $"Limpieza ({label}): {targets.Length:N0} elementos ({FormatBytes(totalBytes)}) {destLabel}.\n\n¿Deseas continuar?",
                $"Confirmar {label}");
            if (!confirmed) return;

            if (!UseRecycleBin)
            {
                var permanentConfirmed = await _dialogService.ShowConfirmation(
                    $"ADVERTENCIA: El borrado permanente no se puede deshacer desde la Papelera. ¿Eliminar definitivamente {targets.Length:N0} elementos ({FormatBytes(totalBytes)})?",
                    "Confirmación final de borrado permanente");
                if (!permanentConfirmed) return;
            }

            Action notifyAction = ReferenceEquals(source, ExpertCandidates)
                ? NotifyExpertMetrics
                : ReferenceEquals(source, DownloadsCandidates)
                    ? NotifyDownloadsMetrics
                    : NotifyStandardMetrics;

            await RunCleanupBatchAsync(targets, notifyAction);
        }

        private async Task RunCleanupBatchAsync(IReadOnlyCollection<CleanupCandidate> targets, Action notifyAction)
        {
            if (_workspaceService == null) return;
            IsBusy = true;
            using var cancellation = new CancellationTokenSource();
            _operationCancellation = cancellation;
            StatusMessage = UseRecycleBin ? "Enviando elementos seleccionados a la Papelera..." : "Eliminando elementos permanentemente...";

            var progress = new Progress<string>(msg => StatusMessage = msg);

            try
            {
                var summary = await _workspaceService.ExecuteCleanupAsync(targets, UseRecycleBin, progress, cancellation.Token);
                LastSummary = summary;
                notifyAction();

                StatusMessage = $"Completado ({summary.ModeLabel}): {summary.FormattedBytesFreed} liberados · "
                                + $"{summary.DeletedCount:N0} eliminados · {summary.OmittedTotal:N0} omitidos/fallidos.";
            }
            catch (OperationCanceledException)
            {
                StatusMessage = "Operación cancelada.";
            }
            catch (Exception ex)
            {
                StatusMessage = $"Error durante la limpieza: {ex.Message}";
                _logService.Error("Error ejecutando limpieza", ex);
            }
            finally
            {
                _operationCancellation = null;
                IsBusy = false;
            }
        }

        private void OnExpertOptionChanged()
        {
            OnPropertyChanged(nameof(HasAnyExpertOptionSelected));
            CommandManager.InvalidateRequerySuggested();
        }

        private void SetSelection(ObservableCollection<CleanupCandidate> collection, bool selected)
        {
            foreach (var item in collection)
            {
                if (item.CanDelete)
                    item.IsSelected = selected;
            }
        }

        private void HookCandidateCollection(IList? oldItems, IList? newItems, Action onChanged)
        {
            if (oldItems != null)
            {
                foreach (CleanupCandidate item in oldItems)
                    item.PropertyChanged -= OnCandidatePropertyChanged;
            }
            if (newItems != null)
            {
                foreach (CleanupCandidate item in newItems)
                    item.PropertyChanged += OnCandidatePropertyChanged;
            }
            onChanged();

            void OnCandidatePropertyChanged(object? sender, PropertyChangedEventArgs e)
            {
                if (e.PropertyName is nameof(CleanupCandidate.IsSelected) or nameof(CleanupCandidate.CanDelete))
                    onChanged();
            }
        }

        private void NotifyStandardMetrics()
        {
            OnPropertyChanged(nameof(CleanupCandidateCount));
            OnPropertyChanged(nameof(HasCleanupCandidates));
            OnPropertyChanged(nameof(CanClean));
            OnPropertyChanged(nameof(CanCleanCheckedStandard));
            OnPropertyChanged(nameof(CleanupEstimatedBytes));
            OnPropertyChanged(nameof(FormattedEstimatedBytes));
            OnPropertyChanged(nameof(StandardSelectedCount));
            OnPropertyChanged(nameof(FormattedStandardSelectedBytes));
            CommandManager.InvalidateRequerySuggested();
        }

        private void NotifyExpertMetrics()
        {
            OnPropertyChanged(nameof(HasExpertCandidates));
            OnPropertyChanged(nameof(CanCleanExpert));
            OnPropertyChanged(nameof(ExpertSelectedCount));
            OnPropertyChanged(nameof(FormattedExpertEstimatedBytes));
            OnPropertyChanged(nameof(FormattedExpertSelectedBytes));
            CommandManager.InvalidateRequerySuggested();
        }

        private void NotifyDownloadsMetrics()
        {
            OnPropertyChanged(nameof(HasDownloadsCandidates));
            OnPropertyChanged(nameof(CanCleanDownloads));
            OnPropertyChanged(nameof(DownloadsMatchCount));
            OnPropertyChanged(nameof(DownloadsSelectedCount));
            OnPropertyChanged(nameof(FormattedDownloadsTotalBytes));
            OnPropertyChanged(nameof(FormattedDownloadsSelectedBytes));
            CommandManager.InvalidateRequerySuggested();
        }

        private static string FormatBytes(long bytes) => DiskFolderEntry.FormatBytes(bytes);
    }
}
