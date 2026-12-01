using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Wpc_SutilBox.Models;

namespace Wpc_SutilBox.Core;

public sealed class StorageScanService : IStorageScanService
{
    public const int DefaultMaximumEntries = 100_000;

    private readonly ILogService _log;
    private readonly int _maximumEntries;

    public StorageScanService(ILogService log, int maximumEntries = DefaultMaximumEntries)
    {
        if (maximumEntries < 1) throw new ArgumentOutOfRangeException(nameof(maximumEntries));
        _log = log;
        _maximumEntries = maximumEntries;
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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
            {
                _log.Warn($"No se pudo consultar la unidad {drive.Name}: {ex.Message}");
            }
        }

        return volumes;
    }

    public Task<StorageSnapshot> ScanAsync(string rootPath, IProgress<StorageScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rootPath)) throw new ArgumentException("La ruta de análisis es obligatoria.", nameof(rootPath));
        return Task.Run(() => Scan(rootPath, progress, cancellationToken), cancellationToken);
    }

    private StorageSnapshot Scan(string rootPath, IProgress<StorageScanProgress>? progress, CancellationToken cancellationToken)
    {
        var fullRoot = Path.GetFullPath(rootPath);
        if (!Directory.Exists(fullRoot)) throw new DirectoryNotFoundException($"No existe la carpeta: {fullRoot}");

        var errors = new List<StorageScanError>();
        var root = new StorageSnapshotNode(fullRoot, true, 0, TryGetLastWriteTimeUtc(fullRoot));
        var rootAttributes = File.GetAttributes(fullRoot);
        var rootIsLink = (rootAttributes & FileAttributes.ReparsePoint) != 0;
        if (rootIsLink)
            errors.Add(Report(fullRoot, "La ruta raíz es un punto de reanálisis y no se seguirá."));

        var pending = new Stack<StorageSnapshotNode>();
        if (!rootIsLink) pending.Push(root);
        var nodes = new List<StorageSnapshotNode> { root };
        long files = 0, directories = rootIsLink ? 0 : 1, totalBytes = 0, nextProgressAt = 1;
        int entries = 1;
        bool truncated = false;

        while (pending.Count > 0 && !truncated)
        {
            if (cancellationToken.IsCancellationRequested) break;
            var current = pending.Pop();
            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(current.Path))
                {
                    if (cancellationToken.IsCancellationRequested) break;
                    if (entries >= _maximumEntries)
                    {
                        truncated = true;
                        errors.Add(Report(current.Path, $"Se alcanzó el límite de {_maximumEntries:N0} entradas; el resultado es parcial."));
                        break;
                    }

                    entries++;
                    try
                    {
                        var attributes = File.GetAttributes(entry);
                        if ((attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            errors.Add(Report(entry, "Punto de reanálisis omitido para evitar ciclos o doble contabilización."));
                            continue;
                        }

                        var isDirectory = (attributes & FileAttributes.Directory) != 0;
                        if (isDirectory)
                        {
                            var directory = new StorageSnapshotNode(entry, true, 0, TryGetLastWriteTimeUtc(entry));
                            current.AddChild(directory);
                            nodes.Add(directory);
                            pending.Push(directory);
                            directories++;
                        }
                        else
                        {
                            var info = new FileInfo(entry);
                            var size = info.Length;
                            var file = new StorageSnapshotNode(entry, false, size, info.LastWriteTimeUtc);
                            current.AddChild(file);
                            nodes.Add(file);
                            files++;
                            totalBytes = SaturatingAdd(totalBytes, size);
                        }
                    }
                    catch (Exception ex) when (IsExpectedFileSystemError(ex) || ex is ArgumentException or NotSupportedException)
                    {
                        errors.Add(Report(entry, ex.Message));
                    }

                    if (files + directories >= nextProgressAt)
                    {
                        progress?.Report(new StorageScanProgress(files, directories, current.Path, entries));
                        nextProgressAt = files + directories + 128;
                    }
                }
            }
            catch (Exception ex) when (IsExpectedFileSystemError(ex))
            {
                errors.Add(Report(current.Path, ex.Message));
            }
        }

        for (int i = nodes.Count - 1; i > 0; i--)
        {
            var node = nodes[i];
            node.Parent?.AccumulateSize(node.SizeBytes);
        }

        foreach (var node in nodes)
            node.Children.Sort((left, right) => right.SizeBytes.CompareTo(left.SizeBytes));

        progress?.Report(new StorageScanProgress(files, directories, pending.Count > 0 ? pending.Peek().Path : fullRoot, entries));
        return new StorageSnapshot(fullRoot, root, errors, files, directories, totalBytes,
            cancellationToken.IsCancellationRequested, truncated, entries, _maximumEntries);
    }

    private StorageScanError Report(string path, string message)
    {
        _log.Warn($"Escaneo parcial en {path}: {message}");
        return new StorageScanError(path, message);
    }

    private static bool IsExpectedFileSystemError(Exception ex) =>
        ex is UnauthorizedAccessException or IOException or System.Security.SecurityException or System.IO.PathTooLongException;

    private static DateTime? TryGetLastWriteTimeUtc(string path)
    {
        try { return Directory.GetLastWriteTimeUtc(path); }
        catch (Exception ex) when (IsExpectedFileSystemError(ex)) { return null; }
    }

    private static long SaturatingAdd(long left, long right) => left > long.MaxValue - right ? long.MaxValue : left + right;
}
