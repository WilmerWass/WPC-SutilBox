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
        private string _statusMessage = "Añade una o varias ubicaciones. El análisis compara tamaño y SHA-256 y no elimina archivos.";
        private bool _isBusy;
        private bool _hasScanResults;
        private string[] _scannedRoots = Array.Empty<string>();

        public ObservableCollection<DuplicateFileRecord> DuplicateFiles { get; } = new();
        public ObservableCollection<string> RootPaths { get; } = new();
        public ObservableCollection<string> ScanIssues { get; } = new();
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
        public ICommand AddRootCommand { get; }
        public ICommand RemoveRootCommand { get; }
        public ICommand BrowseCommand { get; }
        public ICommand ScanCommand { get; }
        public ICommand CancelCommand { get; }
        public ICommand DeleteNotKeptCommand { get; }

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
                OnPropertyChanged(nameof(CanDeleteNotKept));
                OnPropertyChanged(nameof(KeptFiles));
                OnPropertyChanged(nameof(DeleteCandidates));
                CommandManager.InvalidateRequerySuggested();
            };
            AddRootCommand = new RelayCommand(_ => AddRoot(), _ => CanAddRoot);
            RemoveRootCommand = new RelayCommand(parameter => RemoveRoot(parameter as string), _ => !IsBusy);
            BrowseCommand = new RelayCommand(_ => Browse(), _ => !IsBusy);
            ScanCommand = new AsyncRelayCommand(ScanAsync, () => CanScan);
            CancelCommand = new RelayCommand(_ => _scanCancellation?.Cancel(), _ => IsBusy);
            DeleteNotKeptCommand = new AsyncRelayCommand(DeleteNotKeptAsync, () => CanDeleteNotKept);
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
            var path = SelectedFolder.Trim();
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
            _scannedRoots = Array.Empty<string>();
            OnPropertyChanged(nameof(HasScanIssues));
            OnPropertyChanged(nameof(CanScan));
            OnPropertyChanged(nameof(CanDeleteNotKept));
            CommandManager.InvalidateRequerySuggested();
            StatusMessage = RootPaths.Count == 0
                ? "Añade una o varias ubicaciones para analizar."
                : "Las ubicaciones cambiaron; vuelve a analizar para generar resultados actuales.";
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
                OnPropertyChanged(nameof(CanDeleteNotKept));
                OnPropertyChanged(nameof(KeptFiles));
                OnPropertyChanged(nameof(DeleteCandidates));
                CommandManager.InvalidateRequerySuggested();
            }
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
            StatusMessage = "Preparando el análisis de archivos...";

            var progress = new Progress<DuplicateScanProgress>(value =>
            {
                if (!IsBusy || value.Phase is "Completado" or "Cancelado") return;
                StatusMessage = $"{value.Phase}: {value.ScannedFiles:N0} archivos enumerados, "
                                + $"{value.HashedFiles:N0} hashes calculados, {value.SkippedItems:N0} incidencias. {value.CurrentPath}";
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
                OnPropertyChanged(nameof(HasScanIssues));
                OnPropertyChanged(nameof(CanDeleteNotKept));
                OnPropertyChanged(nameof(KeptFiles));
                OnPropertyChanged(nameof(DeleteCandidates));

                var completion = result.IsCancelled
                    ? "Análisis cancelado; los grupos mostrados son parciales."
                    : result.IsTruncated
                        ? "Análisis parcial: se alcanzó el límite de entradas."
                        : result.IsPartial
                            ? "Análisis parcial; revisa las incidencias y elementos omitidos."
                            : "Análisis completo.";
                StatusMessage = $"{completion} {result.ScannedFiles:N0} archivos examinados, {result.HashedFiles:N0} con hash, "
                                + $"{result.DuplicateGroups:N0} grupos confirmados, {result.SkippedItems:N0} omitidos. "
                                + "El escaneo no elimina archivos.";
                if (result.Errors.Count > 0)
                    StatusMessage += Environment.NewLine + string.Join(Environment.NewLine, result.Errors.Take(3));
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
                StatusMessage = "Marca como no conservadas las copias que quieras eliminar.";
                return;
            }

            var unsafeGroup = DuplicateFiles.GroupBy(file => file.GroupNumber)
                .FirstOrDefault(group => group.Any(file => file.Status != DuplicateFileStatus.Deleted)
                                         && group.Where(file => file.Status != DuplicateFileStatus.Deleted).All(file => !file.Keep));
            if (unsafeGroup != null)
            {
                StatusMessage = $"El grupo {unsafeGroup.Key} no tiene ninguna copia marcada para conservar.";
                await _dialogService.ShowMessage(StatusMessage, "Revisa el grupo de duplicados");
                return;
            }

            var confirmed = await _dialogService.ShowConfirmation(
                $"Se volverán a validar raíz, ruta, tamaño y SHA-256 antes de eliminar las {candidates.Length} copias no conservadas. ¿Continuar?",
                "Confirmar eliminación de duplicados");
            if (!confirmed) return;

            using var cancellation = new CancellationTokenSource();
            _scanCancellation = cancellation;
            IsBusy = true;
            StatusMessage = "Revalidando y eliminando únicamente las copias seleccionadas...";
            try
            {
                var result = await _service.DeleteDuplicatesAsync(candidates, _scannedRoots, cancellation.Token);
                foreach (var fileResult in result.Files)
                {
                    var file = DuplicateFiles.FirstOrDefault(item =>
                        string.Equals(item.Path, fileResult.Path, StringComparison.OrdinalIgnoreCase));
                    file?.SetOperationResult(fileResult);
                }

                StatusMessage = $"Eliminadas: {result.DeletedFiles}; omitidas: {result.SkippedFiles}; "
                                + $"fallidas: {result.FailedFiles}; canceladas: {result.CancelledFiles}.";
                var details = result.Files.Take(5).Select(file => $"{file.Status}: {file.Path} — {file.Message}");
                var detailText = string.Join(Environment.NewLine, details);
                if (!string.IsNullOrWhiteSpace(detailText)) StatusMessage += Environment.NewLine + detailText;
                _logService.Info($"Eliminación manual de duplicados: {result.DeletedFiles} eliminados, {result.SkippedFiles} omitidos, {result.FailedFiles} fallidos.");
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
