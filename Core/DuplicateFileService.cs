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
        private const int PartialHashThresholdBytes = 16 * 1024;
        private const int PartialSampleWindowBytes = 4 * 1024;

        private readonly ILogService _logService;
        private readonly ISafeFileOperationsService _safeOps;
        private readonly int _maximumEntries;

        public DuplicateFileService(
            ILogService logService,
            int maximumEntries = DefaultMaximumEntries,
            ISafeFileOperationsService? safeOps = null)
        {
            if (maximumEntries < 1) throw new ArgumentOutOfRangeException(nameof(maximumEntries));
            _logService = logService;
            _maximumEntries = maximumEntries;
            _safeOps = safeOps ?? new SafeFileOperationsService();
        }

        public Task<DuplicateScanResult> FindDuplicatesAsync(
            IReadOnlyCollection<string> rootPaths,
            IProgress<DuplicateScanProgress>? progress,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(rootPaths);
            return Task.Run(() => FindDuplicatesCoreAsync(rootPaths, progress, cancellationToken), cancellationToken);
        }

        public Task<DuplicateDeletionResult> DeleteDuplicatesAsync(
            IReadOnlyCollection<DuplicateFileRecord> files,
            IReadOnlyCollection<string> selectedRoots,
            CancellationToken cancellationToken) =>
            DeleteDuplicatesAsync(files, selectedRoots, sendToRecycleBin: false, cancellationToken);

        public Task<DuplicateDeletionResult> DeleteDuplicatesAsync(
            IReadOnlyCollection<DuplicateFileRecord> files,
            IReadOnlyCollection<string> selectedRoots,
            bool sendToRecycleBin,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(files);
            ArgumentNullException.ThrowIfNull(selectedRoots);
            return Task.Run(() => DeleteDuplicatesCoreAsync(files, selectedRoots, sendToRecycleBin, cancellationToken));
        }

        private async Task<DuplicateScanResult> FindDuplicatesCoreAsync(
            IReadOnlyCollection<string> rootPaths,
            IProgress<DuplicateScanProgress>? progress,
            CancellationToken cancellationToken)
        {
            int scannedFiles = 0;
            int skippedItems = 0;
            int partialHashedFiles = 0;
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
                    var ioRoot = _safeOps.NormalizePathForIo(root);
                    if (!Directory.Exists(ioRoot))
                    {
                        AddIssue(root, "La carpeta no existe o no es accesible.");
                        continue;
                    }
                    if ((File.GetAttributes(ioRoot) & FileAttributes.ReparsePoint) != 0)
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

            // Stage 1: Enumerate and group by exact byte size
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

                    var ioDirectory = _safeOps.NormalizePathForIo(directory);
                    foreach (string entryPath in Directory.EnumerateFileSystemEntries(ioDirectory))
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
                        var displayEntry = _safeOps.ToDisplayPath(entryPath);
                        try
                        {
                            var attributes = File.GetAttributes(entryPath);
                            if ((attributes & FileAttributes.ReparsePoint) != 0)
                            {
                                AddIssue(displayEntry, "Punto de reanálisis omitido.");
                                continue;
                            }

                            var fullPath = Path.GetFullPath(displayEntry);
                            if ((attributes & FileAttributes.Directory) != 0)
                            {
                                if (IsPathWithinRoot(fullPath, root))
                                    pendingDirectories.Push((fullPath, root));
                                else
                                    AddIssue(fullPath, "La carpeta salió de la raíz seleccionada.");
                                continue;
                            }

                            if (!visitedFiles.Add(fullPath)) continue;
                            var file = new FileInfo(_safeOps.NormalizePathForIo(fullPath));
                            file.Refresh();
                            if (!file.Exists || !IsPathWithinRoot(fullPath, root))
                            {
                                AddIssue(fullPath, "El archivo desapareció o salió de la raíz seleccionada.");
                                continue;
                            }

                            if (!filesByLength.TryGetValue(file.Length, out var sameLengthFiles))
                            {
                                sameLengthFiles = new List<FileCandidate>();
                                filesByLength.Add(file.Length, sameLengthFiles);
                            }

                            sameLengthFiles.Add(new FileCandidate(fullPath, root, file.Length, file.LastWriteTimeUtc));
                            scannedFiles++;
                        }
                        catch (Exception ex) when (IsExpectedFileSystemError(ex))
                        {
                            AddIssue(displayEntry, ex.Message);
                        }

                        if (entriesScanned % 128 == 0)
                            progress?.Report(new DuplicateScanProgress(scannedFiles, hashedFiles, skippedItems, displayEntry, "Agrupando por tamaño"));
                    }
                }
                catch (Exception ex) when (IsExpectedFileSystemError(ex))
                {
                    AddIssue(directory, ex.Message);
                }
            }

            // Stage 2: Fast partial hash for files larger than threshold (4 KB head + 4 KB tail)
            var sizeMatchedCandidates = filesByLength.Values.Where(group => group.Count > 1).SelectMany(group => group).ToArray();
            var fullHashQueue = new List<FileCandidate>();
            var partialBuckets = new Dictionary<(long Size, string PartialHash), List<FileCandidate>>();

            foreach (var candidate in sizeMatchedCandidates)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    isCancelled = true;
                    break;
                }

                if (candidate.SizeBytes <= PartialHashThresholdBytes)
                {
                    fullHashQueue.Add(candidate);
                    continue;
                }

                try
                {
                    var ioPath = _safeOps.NormalizePathForIo(candidate.Path);
                    if (!IsPathWithinRoot(candidate.Path, candidate.RootPath)
                        || (File.GetAttributes(ioPath) & FileAttributes.ReparsePoint) != 0
                        || !IsDirectoryChainSafe(Path.GetDirectoryName(candidate.Path) ?? string.Empty, candidate.RootPath))
                    {
                        AddIssue(candidate.Path, "El archivo cambió a un punto de reanálisis o salió de su raíz.");
                        continue;
                    }

                    string partialHash = await ComputePartialHashAsync(ioPath, candidate.SizeBytes, cancellationToken).ConfigureAwait(false);
                    partialHashedFiles++;

                    var key = (candidate.SizeBytes, partialHash);
                    if (!partialBuckets.TryGetValue(key, out var bucket))
                    {
                        bucket = new List<FileCandidate>();
                        partialBuckets.Add(key, bucket);
                    }
                    bucket.Add(candidate);

                    if (partialHashedFiles % 32 == 0)
                        progress?.Report(new DuplicateScanProgress(scannedFiles, hashedFiles, skippedItems, candidate.Path, "Hash parcial"));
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

            foreach (var bucket in partialBuckets.Values)
            {
                if (bucket.Count > 1)
                    fullHashQueue.AddRange(bucket);
            }

            // Stage 3: Full SHA-256 verification
            var duplicateFiles = new List<DuplicateFileRecord>();
            var hashes = new Dictionary<string, List<FileCandidate>>(StringComparer.OrdinalIgnoreCase);

            foreach (var candidate in fullHashQueue)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    isCancelled = true;
                    break;
                }

                try
                {
                    var ioPath = _safeOps.NormalizePathForIo(candidate.Path);
                    if (!IsPathWithinRoot(candidate.Path, candidate.RootPath)
                        || (File.GetAttributes(ioPath) & FileAttributes.ReparsePoint) != 0
                        || !IsDirectoryChainSafe(Path.GetDirectoryName(candidate.Path) ?? string.Empty, candidate.RootPath))
                    {
                        AddIssue(candidate.Path, "El archivo cambió a un punto de reanálisis o salió de su raíz.");
                        continue;
                    }

                    var fileInfo = new FileInfo(ioPath);
                    fileInfo.Refresh();
                    if (!fileInfo.Exists || fileInfo.Length != candidate.SizeBytes || fileInfo.LastWriteTimeUtc != candidate.LastWriteTimeUtc)
                    {
                        AddIssue(candidate.Path, "El archivo cambió desde el primer análisis y no se ha confirmado.");
                        continue;
                    }

                    byte[] digest;
                    await using (var stream = new FileStream(ioPath, FileMode.Open, FileAccess.Read,
                                     FileShare.Read, bufferSize: 1024 * 128, useAsync: true))
                    {
                        if (stream.Length != candidate.SizeBytes)
                        {
                            AddIssue(candidate.Path, "El tamaño cambió antes de calcular el hash.");
                            continue;
                        }
                        digest = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
                    }

                    fileInfo.Refresh();
                    if (!fileInfo.Exists || fileInfo.Length != candidate.SizeBytes
                        || fileInfo.LastWriteTimeUtc != candidate.LastWriteTimeUtc
                        || (File.GetAttributes(ioPath) & FileAttributes.ReparsePoint) != 0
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
                PartialHashedFiles = partialHashedFiles,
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
            bool sendToRecycleBin,
            CancellationToken cancellationToken)
        {
            var results = new List<DuplicateFileOperationResult>();
            long bytesFreed = 0;
            var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var selectedRoot in selectedRoots)
            {
                try
                {
                    var root = NormalizeDirectory(selectedRoot);
                    var ioRoot = _safeOps.NormalizePathForIo(root);
                    if (Directory.Exists(ioRoot) && (File.GetAttributes(ioRoot) & FileAttributes.ReparsePoint) == 0)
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
                    var ioPath = _safeOps.NormalizePathForIo(fullPath);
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
                    if (!File.Exists(ioPath))
                    {
                        results.Add(new DuplicateFileOperationResult(fullPath, DuplicateFileStatus.Skipped,
                            "El archivo ya no existe."));
                        continue;
                    }
                    if ((File.GetAttributes(ioPath) & FileAttributes.ReparsePoint) != 0
                        || !IsDirectoryChainSafe(Path.GetDirectoryName(fullPath) ?? string.Empty, rootPath))
                    {
                        results.Add(new DuplicateFileOperationResult(fullPath, DuplicateFileStatus.Failed,
                            "El archivo o uno de sus directorios es un punto de reanálisis."));
                        continue;
                    }

                    var info = new FileInfo(ioPath);
                    info.Refresh();
                    if (info.Length != file.SizeBytes || info.LastWriteTimeUtc != file.LastWriteTimeUtc)
                    {
                        results.Add(new DuplicateFileOperationResult(fullPath, DuplicateFileStatus.Skipped,
                            "El tamaño o la fecha cambió desde el análisis."));
                        continue;
                    }

                    byte[] digest;
                    await using (var stream = new FileStream(ioPath, FileMode.Open, FileAccess.Read,
                                     FileShare.Read, bufferSize: 1024 * 128, useAsync: true))
                    {
                        if (stream.Length != file.SizeBytes)
                        {
                            results.Add(new DuplicateFileOperationResult(fullPath, DuplicateFileStatus.Skipped,
                                "El tamaño cambió antes de recalcular el hash."));
                            continue;
                        }
                        digest = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
                    }

                    info.Refresh();
                    if (!info.Exists || info.Length != file.SizeBytes || info.LastWriteTimeUtc != file.LastWriteTimeUtc
                        || !string.Equals(Convert.ToHexString(digest), file.Hash, StringComparison.OrdinalIgnoreCase)
                        || (File.GetAttributes(ioPath) & FileAttributes.ReparsePoint) != 0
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

                    bool deleted;
                    string deleteMessage;

                    if (sendToRecycleBin)
                    {
                        deleted = _safeOps.DeleteFile(fullPath, sendToRecycleBin: true, out deleteMessage);
                    }
                    else
                    {
                        File.Delete(ioPath);
                        deleted = !File.Exists(ioPath);
                        deleteMessage = deleted
                            ? "Eliminado tras revalidar ruta, tamaño y SHA-256."
                            : "Windows no confirmó la eliminación.";
                    }

                    if (deleted)
                    {
                        bytesFreed = bytesFreed > long.MaxValue - file.SizeBytes ? long.MaxValue : bytesFreed + file.SizeBytes;
                        results.Add(new DuplicateFileOperationResult(fullPath, DuplicateFileStatus.Deleted, deleteMessage));
                    }
                    else
                    {
                        var status = deleteMessage.Contains("uso", StringComparison.OrdinalIgnoreCase)
                                     || deleteMessage.Contains("Acceso", StringComparison.OrdinalIgnoreCase)
                                     || deleteMessage.Contains("protegida", StringComparison.OrdinalIgnoreCase)
                            ? DuplicateFileStatus.Skipped
                            : DuplicateFileStatus.Failed;
                        results.Add(new DuplicateFileOperationResult(fullPath, status, deleteMessage));
                    }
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

            return new DuplicateDeletionResult
            {
                Files = results,
                BytesFreed = bytesFreed
            };
        }

        private static async Task<string> ComputePartialHashAsync(string ioPath, long sizeBytes, CancellationToken cancellationToken)
        {
            var head = new byte[PartialSampleWindowBytes];
            var tail = new byte[PartialSampleWindowBytes];

            await using var stream = new FileStream(ioPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: PartialSampleWindowBytes, useAsync: true);

            int headRead = await stream.ReadAsync(head.AsMemory(0, PartialSampleWindowBytes), cancellationToken).ConfigureAwait(false);
            long tailOffset = Math.Max(0, sizeBytes - PartialSampleWindowBytes);
            stream.Seek(tailOffset, SeekOrigin.Begin);
            int tailRead = await stream.ReadAsync(tail.AsMemory(0, PartialSampleWindowBytes), cancellationToken).ConfigureAwait(false);

            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            sha.AppendData(BitConverter.GetBytes(sizeBytes));
            sha.AppendData(head.AsSpan(0, headRead));
            sha.AppendData(tail.AsSpan(0, tailRead));
            return Convert.ToHexString(sha.GetHashAndReset());
        }

        private bool IsDirectoryChainSafe(string directory, string root)
        {
            var normalizedRoot = NormalizeDirectory(root);
            var current = NormalizeDirectory(directory);
            if (!IsPathWithinRoot(current, normalizedRoot)) return false;
            var volumeRoot = Path.GetPathRoot(normalizedRoot);
            while (!string.IsNullOrWhiteSpace(current))
            {
                var ioCurrent = _safeOps.NormalizePathForIo(current);
                if ((File.GetAttributes(ioCurrent) & FileAttributes.ReparsePoint) != 0) return false;
                if (!string.IsNullOrWhiteSpace(volumeRoot)
                    && current.Equals(NormalizeDirectory(volumeRoot), StringComparison.OrdinalIgnoreCase))
                    return true;
                var parent = Directory.GetParent(ioCurrent)?.FullName;
                if (string.IsNullOrWhiteSpace(parent)) return true;
                current = NormalizeDirectory(_safeOps.ToDisplayPath(parent));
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
                or ArgumentException or NotSupportedException or PathTooLongException;

        private sealed record FileCandidate(string Path, string RootPath, long SizeBytes, DateTime LastWriteTimeUtc);
    }
}
