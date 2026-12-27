using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using Wpc_SutilBox.Models;

namespace Wpc_SutilBox.Core;

public sealed class DiskMapService : IDiskMapService
{
    private const int MaxOmittedDetailEntries = 300;
    private const int MaxCachedFolderEntries = 128;

    private readonly ISafeFileOperationsService _safeOps;
    private readonly ILogService _logService;
    private readonly ConcurrentDictionary<string, CachedFolderSize> _sizeCache = new(StringComparer.OrdinalIgnoreCase);

    public DiskMapService(ISafeFileOperationsService safeOps, ILogService logService)
    {
        _safeOps = safeOps;
        _logService = logService;
    }

    public IReadOnlyList<StorageVolumeInfo> GetVolumes()
    {
        var volumes = new List<StorageVolumeInfo>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady) continue;
                volumes.Add(new StorageVolumeInfo(drive.Name, drive.VolumeLabel, drive.DriveFormat, drive.TotalSize, drive.AvailableFreeSpace));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or InvalidOperationException)
            {
                _logService.Warn($"No se pudo consultar la unidad {drive.Name}: {ex.Message}");
            }
        }
        return volumes;
    }

    public void InvalidateCache(string? pathPrefix = null)
    {
        if (string.IsNullOrWhiteSpace(pathPrefix))
        {
            _sizeCache.Clear();
            return;
        }

        var clean = _safeOps.ToDisplayPath(pathPrefix).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        foreach (var key in _sizeCache.Keys)
        {
            if (key.Equals(clean, StringComparison.OrdinalIgnoreCase)
                || clean.StartsWith(key + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || key.StartsWith(clean + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                _sizeCache.TryRemove(key, out _);
            }
        }
    }

    public Task<DiskDirectorySnapshot> LoadDirectoryAsync(string path, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => LoadDirectory(path, cancellationToken), cancellationToken);
    }

    private DiskDirectorySnapshot LoadDirectory(string rawPath, CancellationToken cancellationToken)
    {
        var expanded = Environment.ExpandEnvironmentVariables(rawPath.Trim().Trim('"'));
        var displayPath = Path.GetFullPath(_safeOps.ToDisplayPath(expanded));
        var ioPath = _safeOps.NormalizePathForIo(displayPath);

        if (!Directory.Exists(ioPath))
            throw new DirectoryNotFoundException($"La carpeta no existe o no es accesible: {displayPath}");

        var rootAttrs = File.GetAttributes(ioPath);
        if ((rootAttrs & FileAttributes.ReparsePoint) != 0)
        {
            var omittedRoot = new[] { new StorageScanError(displayPath, "La ruta seleccionada es un punto de reanálisis / junction.") };
            return new DiskDirectorySnapshot(
                displayPath,
                Array.Empty<DiskFolderEntry>(),
                Array.Empty<DiskFileEntry>(),
                1,
                omittedRoot,
                _safeOps.IsCriticalSystemPath(displayPath, out var reason),
                IsDriveRoot(displayPath),
                reason);
        }

        var folders = new List<DiskFolderEntry>();
        var files = new List<DiskFileEntry>();
        var omitted = new List<StorageScanError>();
        int skippedCount = 0;

        void AddOmitted(string itemPath, string message)
        {
            skippedCount++;
            if (omitted.Count < MaxOmittedDetailEntries)
                omitted.Add(new StorageScanError(_safeOps.ToDisplayPath(itemPath), message));
        }

        var options = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.None,
            IgnoreInaccessible = false,
            RecurseSubdirectories = false,
            ReturnSpecialDirectories = false
        };

        var enumerable = new FileSystemEnumerable<ImmediateEntry>(
            ioPath,
            (ref FileSystemEntry entry) => new ImmediateEntry(
                entry.FileName.ToString(),
                entry.ToFullPath(),
                entry.IsDirectory,
                (entry.Attributes & FileAttributes.ReparsePoint) != 0,
                entry.Attributes,
                entry.IsDirectory ? 0L : entry.Length,
                entry.LastWriteTimeUtc.UtcDateTime),
            options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) =>
            {
                if (cancellationToken.IsCancellationRequested) return false;
                return true;
            }
        };

        try
        {
            using var enumerator = enumerable.GetEnumerator();
            while (true)
            {
                if (cancellationToken.IsCancellationRequested) break;
                ImmediateEntry item;
                try
                {
                    if (!enumerator.MoveNext()) break;
                    item = enumerator.Current;
                }
                catch (Exception ex) when (IsExpectedFsError(ex))
                {
                    AddOmitted(displayPath, ex.Message);
                    break;
                }

                var cleanFullPath = _safeOps.ToDisplayPath(item.FullPath);

                if (item.IsDirectory)
                {
                    bool isSystem = (item.Attributes & FileAttributes.System) != 0;
                    bool isProtected = _safeOps.IsCriticalSystemPath(cleanFullPath, out _);
                    var folder = new DiskFolderEntry(
                        item.Name,
                        cleanFullPath,
                        item.LastWriteTimeUtc,
                        isProtected,
                        isSystem,
                        item.IsReparsePoint);

                    if (item.IsReparsePoint)
                    {
                        AddOmitted(cleanFullPath, "Junction / punto de reanálisis omitido del cálculo para evitar bucles.");
                    }
                    else if (_sizeCache.TryGetValue(cleanFullPath, out var cached))
                    {
                        folder.SizeBytes = cached.SizeBytes;
                        folder.FileCount = cached.FileCount;
                        folder.SubfolderCount = cached.SubfolderCount;
                        folder.SkippedCount = cached.SkippedCount;
                        folder.IsSizing = false;
                        if (cached.SkippedCount > 0)
                        {
                            skippedCount += cached.SkippedCount;
                            if (omitted.Count < MaxOmittedDetailEntries)
                                omitted.Add(new StorageScanError(cleanFullPath, $"{cached.SkippedCount:N0} elementos internos omitidos (acceso denegado / reparse)."));
                        }
                    }

                    folders.Add(folder);
                }
                else
                {
                    if (item.IsReparsePoint)
                    {
                        AddOmitted(cleanFullPath, "Vínculo simbólico de archivo omitido.");
                        continue;
                    }

                    bool isProtected = _safeOps.IsProtectedPath(cleanFullPath);
                    files.Add(new DiskFileEntry(
                        item.Name,
                        cleanFullPath,
                        item.Length,
                        item.LastWriteTimeUtc,
                        item.Attributes,
                        isProtected));
                }
            }
        }
        catch (Exception ex) when (IsExpectedFsError(ex))
        {
            AddOmitted(displayPath, ex.Message);
        }

        bool isActiveProtected = _safeOps.IsCriticalSystemPath(displayPath, out var blockReason);

        return new DiskDirectorySnapshot(
            displayPath,
            folders.OrderByDescending(f => f.SizeBytes).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToArray(),
            files.OrderByDescending(f => f.SizeBytes).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToArray(),
            skippedCount,
            omitted,
            isActiveProtected,
            IsDriveRoot(displayPath),
            blockReason);
    }

    public async Task ComputeFolderSizesAsync(
        IReadOnlyList<DiskFolderEntry> folders,
        Action? onFolderUpdated,
        Action<StorageScanError>? onOmittedItem,
        CancellationToken cancellationToken = default)
    {
        var pendingFolders = folders.Where(f => f.IsSizing && !f.IsReparsePoint).ToArray();
        if (pendingFolders.Length == 0) return;

        int concurrency = Math.Clamp(Environment.ProcessorCount / 2, 1, 3);
        using var semaphore = new SemaphoreSlim(concurrency, concurrency);

        var tasks = pendingFolders.Select(async folder =>
        {
            await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (cancellationToken.IsCancellationRequested) return;
                var stats = await Task.Run(() => MeasureFolderSizeStreaming(folder.FullPath, onOmittedItem, cancellationToken), cancellationToken)
                    .ConfigureAwait(false);

                if (cancellationToken.IsCancellationRequested) return;

                folder.SizeBytes = stats.SizeBytes;
                folder.FileCount = stats.FileCount;
                folder.SubfolderCount = stats.SubfolderCount;
                folder.SkippedCount = stats.SkippedCount;
                folder.SizingFailed = stats.RootAccessDenied;
                folder.IsSizing = false;

                if (!stats.RootAccessDenied)
                    StoreInCache(folder.FullPath, new CachedFolderSize(stats.SizeBytes, stats.FileCount, stats.SubfolderCount, stats.SkippedCount));

                onFolderUpdated?.Invoke();
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                semaphore.Release();
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private FolderMeasureResult MeasureFolderSizeStreaming(
        string folderDisplayPath,
        Action<StorageScanError>? onOmittedItem,
        CancellationToken cancellationToken)
    {
        long totalBytes = 0;
        long fileCount = 0;
        long subfolderCount = 0;
        int skippedCount = 0;
        bool rootAccessDenied = false;

        var pendingDirs = new Stack<string>();
        pendingDirs.Push(_safeOps.NormalizePathForIo(folderDisplayPath));
        bool isFirstDir = true;

        var enumOptions = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.None,
            IgnoreInaccessible = false,
            RecurseSubdirectories = false,
            ReturnSpecialDirectories = false
        };

        while (pendingDirs.Count > 0)
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            var currentIoDir = pendingDirs.Pop();
            try
            {
                var enumerable = new FileSystemEnumerable<(bool IsDir, bool IsReparse, long Length, string FullPath)>(
                    currentIoDir,
                    (ref FileSystemEntry entry) => (
                        entry.IsDirectory,
                        (entry.Attributes & FileAttributes.ReparsePoint) != 0,
                        entry.IsDirectory ? 0L : entry.Length,
                        entry.ToFullPath()),
                    enumOptions);

                using var enumerator = enumerable.GetEnumerator();
                while (true)
                {
                    if (cancellationToken.IsCancellationRequested) break;
                    (bool IsDir, bool IsReparse, long Length, string FullPath) entry;
                    try
                    {
                        if (!enumerator.MoveNext()) break;
                        entry = enumerator.Current;
                    }
                    catch (Exception ex) when (IsExpectedFsError(ex))
                    {
                        skippedCount++;
                        onOmittedItem?.Invoke(new StorageScanError(_safeOps.ToDisplayPath(currentIoDir), ex.Message));
                        break;
                    }

                    if (entry.IsReparse)
                    {
                        skippedCount++;
                        onOmittedItem?.Invoke(new StorageScanError(_safeOps.ToDisplayPath(entry.FullPath), "Junction / reparse point omitido."));
                        continue;
                    }

                    if (entry.IsDir)
                    {
                        subfolderCount++;
                        pendingDirs.Push(entry.FullPath);
                    }
                    else
                    {
                        fileCount++;
                        totalBytes = totalBytes > long.MaxValue - entry.Length ? long.MaxValue : totalBytes + entry.Length;
                    }
                }
            }
            catch (Exception ex) when (IsExpectedFsError(ex))
            {
                skippedCount++;
                if (isFirstDir) rootAccessDenied = true;
                onOmittedItem?.Invoke(new StorageScanError(_safeOps.ToDisplayPath(currentIoDir), ex.Message));
            }

            isFirstDir = false;
        }

        return new FolderMeasureResult(totalBytes, fileCount, subfolderCount, skippedCount, rootAccessDenied);
    }

    public Task RefreshInUseFlagsAsync(IReadOnlyList<DiskFileEntry> files, int maxAutoProbeCount, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            int limit = Math.Min(files.Count, maxAutoProbeCount);
            for (int i = 0; i < limit; i++)
            {
                if (cancellationToken.IsCancellationRequested) break;
                var file = files[i];
                if (file.IsProtected) continue;
                file.IsInUse = _safeOps.IsFileInUse(file.FullPath);
            }
        }, cancellationToken);
    }

    private void StoreInCache(string key, CachedFolderSize stats)
    {
        if (_sizeCache.Count >= MaxCachedFolderEntries)
        {
            var oldest = _sizeCache.Keys.FirstOrDefault();
            if (oldest != null) _sizeCache.TryRemove(oldest, out _);
        }
        _sizeCache[key] = stats;
    }

    private static bool IsDriveRoot(string path)
    {
        var clean = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.GetPathRoot(path)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return !string.IsNullOrEmpty(root) && clean.Equals(root, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsExpectedFsError(Exception ex) =>
        ex is UnauthorizedAccessException or IOException or SecurityException or PathTooLongException or ArgumentException or NotSupportedException;

    private sealed record ImmediateEntry(
        string Name,
        string FullPath,
        bool IsDirectory,
        bool IsReparsePoint,
        FileAttributes Attributes,
        long Length,
        DateTime LastWriteTimeUtc);

    private sealed record CachedFolderSize(long SizeBytes, long FileCount, long SubfolderCount, int SkippedCount);
    private sealed record FolderMeasureResult(long SizeBytes, long FileCount, long SubfolderCount, int SkippedCount, bool RootAccessDenied);
}
