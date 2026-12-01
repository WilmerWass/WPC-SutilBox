using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Wpc_SutilBox.Models;

namespace Wpc_SutilBox.Core
{
    public sealed class DuplicateFileService : IDuplicateFileService
    {
        public const int DefaultMaximumEntries = 100_000;
        private const int MaximumReportedIssues = 2_000;
        private readonly ILogService _logService;
        private readonly int _maximumEntries;

        public DuplicateFileService(ILogService logService, int maximumEntries = DefaultMaximumEntries)
        {
            if (maximumEntries < 1) throw new ArgumentOutOfRangeException(nameof(maximumEntries));
            _logService = logService;
            _maximumEntries = maximumEntries;
        }

        public Task<DuplicateScanResult> FindDuplicatesAsync(
            IReadOnlyCollection<string> rootPaths,
            IProgress<DuplicateScanProgress>? progress,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(rootPaths);
            return Task.Run(() => FindDuplicatesCoreAsync(rootPaths, progress, cancellationToken));
        }

        public Task<DuplicateDeletionResult> DeleteDuplicatesAsync(
            IReadOnlyCollection<DuplicateFileRecord> files,
            IReadOnlyCollection<string> selectedRoots,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(files);
            ArgumentNullException.ThrowIfNull(selectedRoots);
            return Task.Run(() => DeleteDuplicatesCoreAsync(files, selectedRoots, cancellationToken));
        }

        private async Task<DuplicateScanResult> FindDuplicatesCoreAsync(
            IReadOnlyCollection<string> rootPaths,
            IProgress<DuplicateScanProgress>? progress,
            CancellationToken cancellationToken)
        {
            int scannedFiles = 0;
            int skippedItems = 0;
            int hashedFiles = 0;
            int entriesScanned = 0;
            bool isCancelled = false;
            bool isTruncated = false;
            var issues = new List<string>();
            var roots = new List<string>();
            var filesByLength = new Dictionary<long, List<FileCandidate>>();
            var visitedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var visitedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddIssue(string path, string message)
            {
                skippedItems++;
                _logService.Warn($"[DuplicateFiles] Se omitió '{path}': {message}");
                if (issues.Count < MaximumReportedIssues)
                    issues.Add($"{path}: {message}");
            }

            foreach (var requestedRoot in rootPaths)
            {
                if (string.IsNullOrWhiteSpace(requestedRoot))
                {
                    AddIssue("(vacío)", "La ruta seleccionada está vacía.");
                    continue;
                }

                try
                {
                    var root = NormalizeDirectory(requestedRoot);
                    if (!Directory.Exists(root))
                    {
                        AddIssue(root, "La carpeta no existe o no es accesible.");
                        continue;
                    }
                    if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                    {
                        AddIssue(root, "La raíz es un punto de reanálisis y no se seguirá.");
                        continue;
                    }
                    roots.Add(root);
                }
                catch (Exception ex) when (IsExpectedFileSystemError(ex))
                {
                    AddIssue(requestedRoot, ex.Message);
                }
            }

            roots = roots.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var pendingDirectories = new Stack<(string Path, string Root)>();
            for (int index = roots.Count - 1; index >= 0; index--)
                pendingDirectories.Push((roots[index], roots[index]));

            while (pendingDirectories.Count > 0 && !isCancelled && !isTruncated)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    isCancelled = true;
                    break;
                }
                var (directory, root) = pendingDirectories.Pop();
                if (!visitedDirectories.Add(directory)) continue;

                try
                {
                    if (!IsDirectoryChainSafe(directory, root))
                    {
                        AddIssue(directory, "La carpeta o su cadena de directorios dejó de ser segura.");
                        continue;
                    }

                    foreach (string entryPath in Directory.EnumerateFileSystemEntries(directory))
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            isCancelled = true;
                            break;
                        }
                        if (entriesScanned >= _maximumEntries)
                        {
                            isTruncated = true;
                            AddIssue(directory, $"Se alcanzó el límite de {_maximumEntries:N0} entradas; el análisis es parcial.");
                            break;
                        }

                        entriesScanned++;
                        try
                        {
                            var attributes = File.GetAttributes(entryPath);
                            if ((attributes & FileAttributes.ReparsePoint) != 0)
                            {
                                AddIssue(entryPath, "Punto de reanálisis omitido.");
                                continue;
                            }

                            var fullPath = Path.GetFullPath(entryPath);
                            if ((attributes & FileAttributes.Directory) != 0)
                            {
                                if (IsPathWithinRoot(fullPath, root))
                                    pendingDirectories.Push((fullPath, root));
                                else
                                    AddIssue(fullPath, "La carpeta salió de la raíz seleccionada.");
                                continue;
                            }

                            if (!visitedFiles.Add(fullPath)) continue;
                            var file = new FileInfo(fullPath);
                            file.Refresh();
                            if (!file.Exists || !IsPathWithinRoot(file.FullName, root))
                            {
                                AddIssue(fullPath, "El archivo desapareció o salió de la raíz seleccionada.");
                                continue;
                            }
                            if (!filesByLength.TryGetValue(file.Length, out var sameLengthFiles))
                            {
                                sameLengthFiles = new List<FileCandidate>();
                                filesByLength.Add(file.Length, sameLengthFiles);
                            }
                            sameLengthFiles.Add(new FileCandidate(file.FullName, root, file.Length, file.LastWriteTimeUtc));
                            scannedFiles++;
                        }
                        catch (Exception ex) when (IsExpectedFileSystemError(ex))
                        {
                            AddIssue(entryPath, ex.Message);
                        }

                        if (entriesScanned % 128 == 0)
                            progress?.Report(new DuplicateScanProgress(scannedFiles, hashedFiles, skippedItems, entryPath, "Enumerando archivos"));
                    }
                }
                catch (Exception ex) when (IsExpectedFileSystemError(ex))
                {
                    AddIssue(directory, ex.Message);
                }
            }

            var duplicateFiles = new List<DuplicateFileRecord>();
            var hashes = new Dictionary<string, List<FileCandidate>>(StringComparer.OrdinalIgnoreCase);
            var hashCandidates = filesByLength.Values.Where(group => group.Count > 1).SelectMany(group => group).ToArray();

            foreach (var candidate in hashCandidates)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    isCancelled = true;
                    break;
                }
                try
                {
                    if (!IsPathWithinRoot(candidate.Path, candidate.RootPath)
                        || (File.GetAttributes(candidate.Path) & FileAttributes.ReparsePoint) != 0
                        || !IsDirectoryChainSafe(Path.GetDirectoryName(candidate.Path) ?? string.Empty, candidate.RootPath))
                    {
                        AddIssue(candidate.Path, "El archivo cambió a un punto de reanálisis o salió de su raíz.");
                        continue;
                    }

                    var fileInfo = new FileInfo(candidate.Path);
                    fileInfo.Refresh();
                    if (!fileInfo.Exists || fileInfo.Length != candidate.SizeBytes || fileInfo.LastWriteTimeUtc != candidate.LastWriteTimeUtc)
                    {
                        AddIssue(candidate.Path, "El archivo cambió desde el primer análisis y no se ha confirmado.");
                        continue;
                    }

                    byte[] digest;
                    await using (var stream = new FileStream(candidate.Path, FileMode.Open, FileAccess.Read,
                                     FileShare.Read, bufferSize: 1024 * 128, useAsync: true))
                    {
                        if (stream.Length != candidate.SizeBytes)
                        {
                            AddIssue(candidate.Path, "El tamaño cambió antes de calcular el hash.");
                            continue;
                        }
                        digest = await SHA256.HashDataAsync(stream, cancellationToken);
                    }

                    fileInfo.Refresh();
                    if (!fileInfo.Exists || fileInfo.Length != candidate.SizeBytes
                        || fileInfo.LastWriteTimeUtc != candidate.LastWriteTimeUtc
                        || (File.GetAttributes(candidate.Path) & FileAttributes.ReparsePoint) != 0
                        || !IsDirectoryChainSafe(Path.GetDirectoryName(candidate.Path) ?? string.Empty, candidate.RootPath))
                    {
                        AddIssue(candidate.Path, "El archivo cambió durante el cálculo SHA-256.");
                        continue;
                    }

                    string hash = Convert.ToHexString(digest);
                    if (!hashes.TryGetValue(hash, out var matchingFiles))
                    {
                        matchingFiles = new List<FileCandidate>();
                        hashes.Add(hash, matchingFiles);
                    }
                    matchingFiles.Add(candidate);
                    hashedFiles++;
                    if (hashedFiles % 16 == 0)
                        progress?.Report(new DuplicateScanProgress(scannedFiles, hashedFiles, skippedItems, candidate.Path, "Confirmando SHA-256"));
                }
                catch (OperationCanceledException)
                {
                    isCancelled = true;
                    break;
                }
                catch (Exception ex) when (IsExpectedFileSystemError(ex) || ex is CryptographicException)
                {
                    AddIssue(candidate.Path, ex.Message);
                }
            }

            int groupNumber = 0;
            foreach (var (hash, group) in hashes.Where(pair => pair.Value.Count > 1))
            {
                groupNumber++;
                foreach (var file in group)
                {
                    duplicateFiles.Add(new DuplicateFileRecord
                    {
                        GroupNumber = groupNumber,
                        Hash = hash,
                        Path = file.Path,
                        RootPath = file.RootPath,
                        SizeBytes = file.SizeBytes,
                        LastWriteTimeUtc = file.LastWriteTimeUtc
                    });
                }
            }

            progress?.Report(new DuplicateScanProgress(scannedFiles, hashedFiles, skippedItems,
                roots.LastOrDefault() ?? string.Empty, isCancelled ? "Cancelado" : "Completado"));
            return new DuplicateScanResult
            {
                Files = duplicateFiles.OrderBy(file => file.GroupNumber).ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase).ToArray(),
                RootPaths = roots,
                Errors = issues,
                ScannedFiles = scannedFiles,
                HashedFiles = hashedFiles,
                SkippedItems = skippedItems,
                DuplicateGroups = groupNumber,
                IsCancelled = isCancelled || cancellationToken.IsCancellationRequested,
                IsTruncated = isTruncated
            };
        }

        private async Task<DuplicateDeletionResult> DeleteDuplicatesCoreAsync(
            IReadOnlyCollection<DuplicateFileRecord> files,
            IReadOnlyCollection<string> selectedRoots,
            CancellationToken cancellationToken)
        {
            var results = new List<DuplicateFileOperationResult>();
            var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var selectedRoot in selectedRoots)
            {
                try
                {
                    var root = NormalizeDirectory(selectedRoot);
                    if (Directory.Exists(root) && (File.GetAttributes(root) & FileAttributes.ReparsePoint) == 0)
                        roots.Add(root);
                }
                catch (Exception ex) when (IsExpectedFileSystemError(ex))
                {
                    _logService.Warn($"No se pudo revalidar la raíz '{selectedRoot}': {ex.Message}");
                }
            }

            var pendingFiles = files.ToArray();
            for (int index = 0; index < pendingFiles.Length; index++)
            {
                var file = pendingFiles[index];
                if (cancellationToken.IsCancellationRequested)
                {
                    for (int remaining = index; remaining < pendingFiles.Length; remaining++)
                        results.Add(new DuplicateFileOperationResult(pendingFiles[remaining].Path,
                            DuplicateFileStatus.Cancelled, "Cancelado antes de revalidar."));
                    break;
                }

                try
                {
                    var fullPath = Path.GetFullPath(file.Path);
                    var rootPath = NormalizeDirectory(file.RootPath);
                    if (file.Keep)
                    {
                        results.Add(new DuplicateFileOperationResult(fullPath, DuplicateFileStatus.Skipped,
                            "La copia está marcada para conservar."));
                        continue;
                    }
                    if (!roots.Contains(rootPath) || !IsPathWithinRoot(fullPath, rootPath))
                    {
                        results.Add(new DuplicateFileOperationResult(fullPath, DuplicateFileStatus.Failed,
                            "La ubicación ya no pertenece a una raíz seleccionada."));
                        continue;
                    }
                    if (!File.Exists(fullPath))
                    {
                        results.Add(new DuplicateFileOperationResult(fullPath, DuplicateFileStatus.Skipped,
                            "El archivo ya no existe."));
                        continue;
                    }
                    if ((File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0
                        || !IsDirectoryChainSafe(Path.GetDirectoryName(fullPath) ?? string.Empty, rootPath))
                    {
                        results.Add(new DuplicateFileOperationResult(fullPath, DuplicateFileStatus.Failed,
                            "El archivo o uno de sus directorios es un punto de reanálisis."));
                        continue;
                    }

                    var info = new FileInfo(fullPath);
                    info.Refresh();
                    if (info.Length != file.SizeBytes || info.LastWriteTimeUtc != file.LastWriteTimeUtc)
                    {
                        results.Add(new DuplicateFileOperationResult(fullPath, DuplicateFileStatus.Skipped,
                            "El tamaño o la fecha cambió desde el análisis."));
                        continue;
                    }

                    byte[] digest;
                    await using (var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read,
                                     FileShare.Read, bufferSize: 1024 * 128, useAsync: true))
                    {
                        if (stream.Length != file.SizeBytes)
                        {
                            results.Add(new DuplicateFileOperationResult(fullPath, DuplicateFileStatus.Skipped,
                                "El tamaño cambió antes de recalcular el hash."));
                            continue;
                        }
                        digest = await SHA256.HashDataAsync(stream, cancellationToken);
                    }

                    info.Refresh();
                    if (!info.Exists || info.Length != file.SizeBytes || info.LastWriteTimeUtc != file.LastWriteTimeUtc
                        || !string.Equals(Convert.ToHexString(digest), file.Hash, StringComparison.OrdinalIgnoreCase)
                        || (File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0
                        || !IsDirectoryChainSafe(Path.GetDirectoryName(fullPath) ?? string.Empty, rootPath))
                    {
                        results.Add(new DuplicateFileOperationResult(fullPath, DuplicateFileStatus.Skipped,
                            "El archivo, su ruta o su contenido cambió desde el análisis; no se eliminó."));
                        continue;
                    }
                    if (cancellationToken.IsCancellationRequested)
                    {
                        results.Add(new DuplicateFileOperationResult(fullPath, DuplicateFileStatus.Cancelled,
                            "Cancelado antes de eliminar."));
                        continue;
                    }

                    File.Delete(fullPath);
                    results.Add(new DuplicateFileOperationResult(fullPath, DuplicateFileStatus.Deleted,
                        File.Exists(fullPath) ? "Windows no confirmó la eliminación." : "Eliminado tras revalidar ruta, tamaño y SHA-256."));
                    if (File.Exists(fullPath))
                        results[^1] = results[^1] with { Status = DuplicateFileStatus.Failed };
                }
                catch (OperationCanceledException)
                {
                    results.Add(new DuplicateFileOperationResult(file.Path, DuplicateFileStatus.Cancelled,
                        "Cancelado durante la revalidación."));
                    for (int remaining = index + 1; remaining < pendingFiles.Length; remaining++)
                        results.Add(new DuplicateFileOperationResult(pendingFiles[remaining].Path,
                            DuplicateFileStatus.Cancelled, "Cancelado antes de revalidar."));
                    break;
                }
                catch (Exception ex) when (IsExpectedFileSystemError(ex) || ex is CryptographicException or ArgumentException or NotSupportedException)
                {
                    results.Add(new DuplicateFileOperationResult(file.Path, DuplicateFileStatus.Failed, ex.Message));
                }
            }

            return new DuplicateDeletionResult { Files = results };
        }

        private static bool IsDirectoryChainSafe(string directory, string root)
        {
            var normalizedRoot = NormalizeDirectory(root);
            var current = NormalizeDirectory(directory);
            if (!IsPathWithinRoot(current, normalizedRoot)) return false;
            var volumeRoot = Path.GetPathRoot(normalizedRoot);
            while (!string.IsNullOrWhiteSpace(current))
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false;
                if (!string.IsNullOrWhiteSpace(volumeRoot)
                    && current.Equals(NormalizeDirectory(volumeRoot), StringComparison.OrdinalIgnoreCase))
                    return true;
                var parent = Directory.GetParent(current)?.FullName;
                if (string.IsNullOrWhiteSpace(parent)) return true;
                current = NormalizeDirectory(parent);
            }
            return false;
        }

        private static bool IsPathWithinRoot(string path, string root)
        {
            var fullPath = Path.GetFullPath(path);
            var normalizedRoot = NormalizeDirectory(root);
            var prefix = normalizedRoot.EndsWith(Path.DirectorySeparatorChar)
                ? normalizedRoot
                : normalizedRoot + Path.DirectorySeparatorChar;
            return fullPath.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase)
                   || fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeDirectory(string path)
        {
            var fullPath = Path.GetFullPath(path);
            var root = Path.GetPathRoot(fullPath);
            if (!string.IsNullOrEmpty(root) && fullPath.Equals(root, StringComparison.OrdinalIgnoreCase))
                return root;
            return fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static bool IsExpectedFileSystemError(Exception ex) =>
            ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
                or ArgumentException or NotSupportedException;

        private sealed record FileCandidate(string Path, string RootPath, long SizeBytes, DateTime LastWriteTimeUtc);
    }
}
