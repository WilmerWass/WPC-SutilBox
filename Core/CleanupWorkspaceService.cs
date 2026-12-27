using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Wpc_SutilBox.Models;

namespace Wpc_SutilBox.Core;

public sealed class CleanupWorkspaceService : ICleanupWorkspaceService
{
    private const int MaxCandidatesPerScan = 25_000;
    private const int MaxReportedIssues = 1_000;
    private static readonly Guid DownloadsFolderGuid = new("374DE290-123F-4565-9164-39C4925E467B");

    private static readonly string[] SafeTempExtensions = [".tmp", ".temp", ".cache"];
    private static readonly string[] ExpertTempExtensions = [".tmp", ".temp", ".cache", ".log", ".bak", ".old", ".dmp", ".etl"];

    private static readonly HashSet<string> OrphanStrictWhitelist = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Windows", "WindowsApps", "Package Cache", "Temp", "ElevatedDiagnostics",
        "D3DSCache", "ConnectedDevicesPlatform", "Comms", "Diagnostics", "FontCache", "Packages",
        "PeerDistRepub", "Publishers", "VirtualStore", "Application Data", "History",
        "Temporary Internet Files", "NetHood", "PrintHood", "Recent", "SendTo", "Start Menu",
        "Templates", "Assembly", "WinSxS", "System32", "WebView2", "EdgeWebView", "Microsoft Edge",
        "dotnet", ".dotnet", "NuGet", "VisualStudio", "VSCode", "Code", "JetBrains", "Python",
        "NodeJS", "npm", "npm-cache", "pip", "uv", "Cargo", "Rust", "Go", "Java", "Oracle",
        "OpenJDK", "Android", "Google", "Chromium", "Electron", "CEF", "Vulkan", "DirectX",
        "OpenGL", "NVIDIA", "NVIDIA Corporation", "AMD", "ATI", "Intel", "Realtek", "Dolby",
        "ASUS", "Dell", "HP", "Lenovo", "Logitech", "Corsair", "Razer", "SteelSeries",
        "Steam", "Epic", "Battle.net", "Riot Games", "Xbox", "GOG", "Ubisoft",
        "Wpc_SutilBox", "SutilBox", "Git", "GitHub", "Docker", "WSL", "WindowsPowerShell",
        "PowerShell", "OneDrive", "Defender", "Windows Defender", "UsoPrivate", "UsoShared",
        "CrashDumps", "Programs", "ProgramsData", "Common Files", "InstallShield Installation Information",
        "PackageManagement", "SoftwareDistribution", "Speech", "IdentityCRL", "Feeds", "Low",
        "LocalLow", "Roaming", "Local", "Cache", "Caches", "IconCache"
    };

    private static readonly string[] OrphanProtectedPrefixes =
    {
        "Microsoft.", "Windows.", "WinRT.", "NET", ".NET", "VisualC", "VCRedist",
        "WebView", "Edge", "AppModel", "regid.", "Wpc_", "SutilBox"
    };

    private readonly ISafeFileOperationsService _safeOps;
    private readonly ILogService _logService;
    private readonly string? _localAppDataOverride;
    private readonly string? _roamingAppDataOverride;
    private readonly string? _programDataOverride;

    public CleanupWorkspaceService(
        ISafeFileOperationsService safeOps,
        ILogService logService,
        string? localAppDataOverride = null,
        string? roamingAppDataOverride = null,
        string? programDataOverride = null)
    {
        _safeOps = safeOps;
        _logService = logService;
        _localAppDataOverride = localAppDataOverride;
        _roamingAppDataOverride = roamingAppDataOverride;
        _programDataOverride = programDataOverride;
    }

    public string ResolveDownloadsFolderPath()
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                if (SHGetKnownFolderPath(DownloadsFolderGuid, 0, IntPtr.Zero, out var pathPtr) == 0 && pathPtr != IntPtr.Zero)
                {
                    try
                    {
                        var knownPath = Marshal.PtrToStringUni(pathPtr);
                        if (!string.IsNullOrWhiteSpace(knownPath) && Directory.Exists(knownPath))
                            return knownPath;
                    }
                    finally
                    {
                        Marshal.FreeCoTaskMem(pathPtr);
                    }
                }
            }
            catch
            {
            }
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrWhiteSpace(userProfile)
            ? string.Empty
            : Path.Combine(userProfile, "Downloads");
    }

    public Task<CleanupPreviewResult> PreviewStandardCleanupAsync(
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var candidates = new List<CleanupCandidate>();
            var issues = new List<CleanupIssue>();
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int entriesScanned = 0;
            bool isTruncated = false;

            var localAppData = GetLocalAppData();
            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                var userTemp = Path.Combine(localAppData, "Temp");
                ScanDirectoryForFiles(
                    userTemp,
                    "Temporales de usuario",
                    SafeTempExtensions,
                    null,
                    string.Empty,
                    defaultSelected: true,
                    candidates, issues, seenPaths, ref entriesScanned, ref isTruncated, progress, cancellationToken);

                var safeCacheRoots = new (string Path, string Category, Func<string, bool>? Predicate)[]
                {
                    (Path.Combine(localAppData, "D3DSCache"), "Caché DirectX", null),
                    (Path.Combine(localAppData, "NVIDIA", "DXCache"), "Caché GPU (NVIDIA)", null),
                    (Path.Combine(localAppData, "NVIDIA", "GLCache"), "Caché OpenGL (NVIDIA)", null),
                    (Path.Combine(localAppData, "AMD", "DxCache"), "Caché GPU (AMD)", null),
                    (Path.Combine(localAppData, "Microsoft", "Windows", "Explorer"), "Caché de miniaturas",
                        name => name.StartsWith("thumbcache_", StringComparison.OrdinalIgnoreCase)
                             || name.StartsWith("iconcache_", StringComparison.OrdinalIgnoreCase))
                };

                foreach (var (cacheRoot, category, predicate) in safeCacheRoots)
                {
                    if (cancellationToken.IsCancellationRequested || isTruncated) break;
                    if (!Directory.Exists(cacheRoot)) continue;

                    ScanDirectoryForFiles(
                        cacheRoot,
                        category,
                        allowedExtensions: null,
                        fileNamePredicate: predicate,
                        warningNote: string.Empty,
                        defaultSelected: true,
                        candidates, issues, seenPaths, ref entriesScanned, ref isTruncated, progress, cancellationToken);
                }
            }

            var ordered = candidates
                .OrderByDescending(c => c.SizeBytes)
                .ThenBy(c => c.Path, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            return new CleanupPreviewResult(ordered, issues, entriesScanned, cancellationToken.IsCancellationRequested, isTruncated);
        }, cancellationToken);
    }

    public Task<CleanupPreviewResult> PreviewExpertCleanupAsync(
        ExpertCleanupSelection selection,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selection);
        return Task.Run(() =>
        {
            var candidates = new List<CleanupCandidate>();
            var issues = new List<CleanupIssue>();
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int entriesScanned = 0;
            bool isTruncated = false;

            if (!selection.HasAnySelected)
                return new CleanupPreviewResult(candidates, issues, entriesScanned, false, false);

            var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var localAppData = GetLocalAppData();
            var programData = GetProgramData();

            if (selection.IncludeUserTemp && !cancellationToken.IsCancellationRequested && !isTruncated)
            {
                var percentTemp = Path.GetTempPath();
                ScanDirectoryForFiles(
                    percentTemp,
                    "Experto · %TEMP%",
                    ExpertTempExtensions,
                    null,
                    "Archivo temporal del entorno %TEMP%.",
                    defaultSelected: false,
                    candidates, issues, seenPaths, ref entriesScanned, ref isTruncated, progress, cancellationToken);
            }

            if (selection.IncludeWindowsTemp && !string.IsNullOrWhiteSpace(windowsDir) && !cancellationToken.IsCancellationRequested && !isTruncated)
            {
                var winTemp = Path.Combine(windowsDir, "Temp");
                ScanDirectoryForFiles(
                    winTemp,
                    "Experto · Windows\\Temp",
                    allowedExtensions: null,
                    fileNamePredicate: null,
                    warningNote: "Temporal del sistema Windows (requiere permisos si está bloqueado).",
                    defaultSelected: false,
                    candidates, issues, seenPaths, ref entriesScanned, ref isTruncated, progress, cancellationToken);
            }

            if (selection.IncludePrefetch && !string.IsNullOrWhiteSpace(windowsDir) && !cancellationToken.IsCancellationRequested && !isTruncated)
            {
                var prefetch = Path.Combine(windowsDir, "Prefetch");
                ScanDirectoryForFiles(
                    prefetch,
                    "Experto · Prefetch",
                    allowedExtensions: [".pf"],
                    fileNamePredicate: null,
                    warningNote: "Aviso: Windows regenerará este archivo automáticamente al abrir aplicaciones.",
                    defaultSelected: false,
                    candidates, issues, seenPaths, ref entriesScanned, ref isTruncated, progress, cancellationToken);
            }

            if (selection.IncludeLogsAndDumps && !cancellationToken.IsCancellationRequested && !isTruncated)
            {
                var dumpCutoffUtc = DateTime.UtcNow.AddDays(-7);

                if (!string.IsNullOrWhiteSpace(programData))
                {
                    ScanDirectoryForFiles(
                        Path.Combine(programData, "Microsoft", "Windows", "WER", "ReportArchive"),
                        "Experto · Informes WER",
                        null, null,
                        "Informe de errores archivado por Windows.",
                        defaultSelected: false,
                        candidates, issues, seenPaths, ref entriesScanned, ref isTruncated, progress, cancellationToken);

                    ScanDirectoryForFiles(
                        Path.Combine(programData, "Microsoft", "Windows", "WER", "ReportQueue"),
                        "Experto · Cola WER",
                        null, null,
                        "Informe de errores en cola de Windows.",
                        defaultSelected: false,
                        candidates, issues, seenPaths, ref entriesScanned, ref isTruncated, progress, cancellationToken);
                }

                if (!string.IsNullOrWhiteSpace(localAppData))
                {
                    ScanDirectoryForFiles(
                        Path.Combine(localAppData, "Microsoft", "Windows", "WER", "ReportArchive"),
                        "Experto · WER Usuario",
                        null, null,
                        "Informe de errores de usuario.",
                        defaultSelected: false,
                        candidates, issues, seenPaths, ref entriesScanned, ref isTruncated, progress, cancellationToken);

                    ScanDirectoryForFiles(
                        Path.Combine(localAppData, "CrashDumps"),
                        "Experto · CrashDumps",
                        [".dmp"], null,
                        "Volcado de fallo de aplicación.",
                        defaultSelected: false,
                        candidates, issues, seenPaths, ref entriesScanned, ref isTruncated, progress, cancellationToken);
                }

                if (!string.IsNullOrWhiteSpace(windowsDir))
                {
                    ScanDirectoryForFiles(
                        Path.Combine(windowsDir, "Minidump"),
                        "Experto · Minidumps antiguos",
                        [".dmp"], null,
                        "Minidump antiguo (>7 días).",
                        defaultSelected: false,
                        candidates, issues, seenPaths, ref entriesScanned, ref isTruncated, progress, cancellationToken,
                        maxModifiedUtc: dumpCutoffUtc);

                    ScanDirectoryForFiles(
                        Path.Combine(windowsDir, "Logs"),
                        "Experto · Logs rotados",
                        null,
                        name => name.StartsWith("CbsPersist", StringComparison.OrdinalIgnoreCase)
                             || name.EndsWith(".old", StringComparison.OrdinalIgnoreCase)
                             || name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase),
                        "Registro histórico rotado de Windows.",
                        defaultSelected: false,
                        candidates, issues, seenPaths, ref entriesScanned, ref isTruncated, progress, cancellationToken);
                }
            }

            if (selection.IncludeOrphanFolders && !cancellationToken.IsCancellationRequested && !isTruncated)
            {
                ScanOrphanFolders(candidates, issues, seenPaths, ref entriesScanned, progress, cancellationToken);
            }

            var ordered = candidates
                .OrderByDescending(c => c.SizeBytes)
                .ThenBy(c => c.Path, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            return new CleanupPreviewResult(ordered, issues, entriesScanned, cancellationToken.IsCancellationRequested, isTruncated);
        }, cancellationToken);
    }

    public Task<CleanupPreviewResult> PreviewDownloadsCleanupAsync(
        DownloadsAgeFilter ageFilter,
        string? customDownloadsPath = null,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var candidates = new List<CleanupCandidate>();
            var issues = new List<CleanupIssue>();
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int entriesScanned = 0;
            bool isTruncated = false;

            var downloadsPath = string.IsNullOrWhiteSpace(customDownloadsPath)
                ? ResolveDownloadsFolderPath()
                : Path.GetFullPath(customDownloadsPath);

            if (string.IsNullOrWhiteSpace(downloadsPath) || !Directory.Exists(downloadsPath))
            {
                AddIssue(issues, downloadsPath, "No se encontró la carpeta de Descargas.");
                return new CleanupPreviewResult(candidates, issues, 0, false, false);
            }

            var cutoffUtc = DateTime.UtcNow - ageFilter.ToAgeThreshold();
            progress?.Report($"Analizando Descargas ({ageFilter.ToDisplayLabel()})...");

            ScanDirectoryForFiles(
                downloadsPath,
                $"Descargas ({ageFilter.ToDisplayLabel()})",
                allowedExtensions: null,
                fileNamePredicate: name => !string.Equals(name, "desktop.ini", StringComparison.OrdinalIgnoreCase)
                                      && !string.Equals(name, "thumbs.db", StringComparison.OrdinalIgnoreCase),
                warningNote: $"Sin modificar desde hace más de {ageFilter.ToDisplayLabel().ToLowerInvariant()}.",
                defaultSelected: false,
                candidates, issues, seenPaths, ref entriesScanned, ref isTruncated, progress, cancellationToken,
                maxModifiedUtc: cutoffUtc);

            var ordered = candidates
                .OrderBy(c => c.LastWriteTimeUtc)
                .ThenByDescending(c => c.SizeBytes)
                .ToArray();

            return new CleanupPreviewResult(ordered, issues, entriesScanned, cancellationToken.IsCancellationRequested, isTruncated);
        }, cancellationToken);
    }

    public Task<CleanupExecutionSummary> ExecuteCleanupAsync(
        IReadOnlyCollection<CleanupCandidate> candidates,
        bool sendToRecycleBin,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        return Task.Run(() =>
        {
            var list = candidates.ToArray();
            var skippedOrFailed = new List<CleanupFileResult>();
            long bytesFreed = 0;
            int deleted = 0;
            int skipped = 0;
            int failed = 0;
            bool wasCancelled = false;

            for (int i = 0; i < list.Length; i++)
            {
                var candidate = list[i];
                if (cancellationToken.IsCancellationRequested)
                {
                    wasCancelled = true;
                    for (int r = i; r < list.Length; r++)
                    {
                        var cancelResult = new CleanupFileResult(list[r].Path, list[r].SizeBytes,
                            CleanupFileOutcome.Cancelled, "Cancelado por el usuario.");
                        list[r].SetResult(cancelResult);
                        skipped++;
                        skippedOrFailed.Add(cancelResult);
                    }
                    break;
                }

                progress?.Report($"Procesando {i + 1}/{list.Length}: {candidate.DisplayName}");

                if (!candidate.CanDelete)
                {
                    skipped++;
                    continue;
                }

                bool success;
                string reason;

                if (candidate.IsDirectory)
                {
                    if (_safeOps.IsCriticalSystemPath(candidate.Path, out var criticalReason))
                    {
                        var blocked = new CleanupFileResult(candidate.Path, candidate.SizeBytes, CleanupFileOutcome.Skipped, criticalReason);
                        candidate.SetResult(blocked);
                        skipped++;
                        skippedOrFailed.Add(blocked);
                        continue;
                    }

                    success = _safeOps.DeleteDirectory(candidate.Path, sendToRecycleBin, out reason);
                }
                else
                {
                    var ioPath = _safeOps.NormalizePathForIo(candidate.Path);
                    var info = new FileInfo(ioPath);
                    if (!info.Exists)
                    {
                        var missing = new CleanupFileResult(candidate.Path, candidate.SizeBytes, CleanupFileOutcome.Skipped, "El archivo ya no existe.");
                        candidate.SetResult(missing);
                        skipped++;
                        skippedOrFailed.Add(missing);
                        continue;
                    }

                    if (info.Length != candidate.SizeBytes || info.LastWriteTimeUtc != candidate.LastWriteTimeUtc)
                    {
                        var changed = new CleanupFileResult(candidate.Path, candidate.SizeBytes, CleanupFileOutcome.Skipped, "Modificado desde la vista previa.");
                        candidate.SetResult(changed);
                        skipped++;
                        skippedOrFailed.Add(changed);
                        continue;
                    }

                    success = _safeOps.DeleteFile(candidate.Path, sendToRecycleBin, out reason);
                }

                if (success)
                {
                    deleted++;
                    bytesFreed = bytesFreed > long.MaxValue - candidate.SizeBytes ? long.MaxValue : bytesFreed + candidate.SizeBytes;
                    candidate.SetResult(new CleanupFileResult(candidate.Path, candidate.SizeBytes, CleanupFileOutcome.Deleted, reason));
                }
                else
                {
                    var outcome = reason.Contains("uso", StringComparison.OrdinalIgnoreCase)
                               || reason.Contains("Acceso", StringComparison.OrdinalIgnoreCase)
                               || reason.Contains("protegida", StringComparison.OrdinalIgnoreCase)
                        ? CleanupFileOutcome.Skipped
                        : CleanupFileOutcome.Failed;

                    if (outcome == CleanupFileOutcome.Skipped) skipped++;
                    else failed++;

                    var itemResult = new CleanupFileResult(candidate.Path, candidate.SizeBytes, outcome, reason);
                    candidate.SetResult(itemResult);
                    skippedOrFailed.Add(itemResult);
                }
            }

            _logService.Info($"Limpieza ejecutada ({(sendToRecycleBin ? "Papelera" : "Permanente")}): {deleted} eliminados, {skipped} omitidos, {failed} fallidos, {DiskFolderEntry.FormatBytes(bytesFreed)} liberados.");

            return new CleanupExecutionSummary
            {
                BytesFreed = bytesFreed,
                DeletedCount = deleted,
                SkippedCount = skipped,
                FailedCount = failed,
                UsedRecycleBin = sendToRecycleBin,
                WasCancelled = wasCancelled,
                SkippedOrFailedItems = skippedOrFailed
            };
        }, cancellationToken);
    }

    private void ScanDirectoryForFiles(
        string rootDir,
        string category,
        string[]? allowedExtensions,
        Func<string, bool>? fileNamePredicate,
        string warningNote,
        bool defaultSelected,
        List<CleanupCandidate> candidates,
        List<CleanupIssue> issues,
        HashSet<string> seenPaths,
        ref int entriesScanned,
        ref bool isTruncated,
        IProgress<string>? progress,
        CancellationToken cancellationToken,
        DateTime? maxModifiedUtc = null)
    {
        if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(_safeOps.NormalizePathForIo(rootDir)))
            return;

        var ioRoot = _safeOps.NormalizePathForIo(rootDir);
        try
        {
            if ((File.GetAttributes(ioRoot) & FileAttributes.ReparsePoint) != 0)
            {
                AddIssue(issues, rootDir, "Punto de reanálisis omitido.");
                return;
            }
        }
        catch (Exception ex) when (IsExpectedFsError(ex))
        {
            AddIssue(issues, rootDir, ex.Message);
            return;
        }

        var pending = new Stack<string>();
        pending.Push(ioRoot);

        var options = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.None,
            IgnoreInaccessible = false,
            RecurseSubdirectories = false,
            ReturnSpecialDirectories = false
        };

        while (pending.Count > 0 && !isTruncated)
        {
            if (cancellationToken.IsCancellationRequested) break;
            var currentIoDir = pending.Pop();

            try
            {
                var enumerable = new FileSystemEnumerable<(string Name, string FullPath, bool IsDir, bool IsReparse, FileAttributes Attrs, long Length, DateTime LastWriteUtc)>(
                    currentIoDir,
                    (ref FileSystemEntry entry) => (
                        entry.FileName.ToString(),
                        entry.ToFullPath(),
                        entry.IsDirectory,
                        (entry.Attributes & FileAttributes.ReparsePoint) != 0,
                        entry.Attributes,
                        entry.IsDirectory ? 0L : entry.Length,
                        entry.LastWriteTimeUtc.UtcDateTime),
                    options);

                using var enumerator = enumerable.GetEnumerator();
                while (true)
                {
                    if (cancellationToken.IsCancellationRequested) break;
                    if (entriesScanned >= MaxCandidatesPerScan)
                    {
                        isTruncated = true;
                        AddIssue(issues, _safeOps.ToDisplayPath(currentIoDir), $"Límite de {MaxCandidatesPerScan:N0} entradas alcanzado.");
                        break;
                    }

                    (string Name, string FullPath, bool IsDir, bool IsReparse, FileAttributes Attrs, long Length, DateTime LastWriteUtc) item;
                    try
                    {
                        if (!enumerator.MoveNext()) break;
                        item = enumerator.Current;
                    }
                    catch (Exception ex) when (IsExpectedFsError(ex))
                    {
                        AddIssue(issues, _safeOps.ToDisplayPath(currentIoDir), ex.Message);
                        break;
                    }

                    entriesScanned++;
                    var displayPath = _safeOps.ToDisplayPath(item.FullPath);

                    if (item.IsReparse)
                    {
                        AddIssue(issues, displayPath, "Punto de reanálisis omitido.");
                        continue;
                    }

                    if (item.IsDir)
                    {
                        pending.Push(item.FullPath);
                        continue;
                    }

                    if ((item.Attrs & FileAttributes.System) != 0)
                        continue;

                    if (allowedExtensions != null && !allowedExtensions.Contains(Path.GetExtension(item.Name), StringComparer.OrdinalIgnoreCase))
                        continue;

                    if (fileNamePredicate != null && !fileNamePredicate(item.Name))
                        continue;

                    if (maxModifiedUtc.HasValue && item.LastWriteUtc > maxModifiedUtc.Value)
                        continue;

                    if (!seenPaths.Add(displayPath))
                        continue;

                    candidates.Add(new CleanupCandidate(
                        displayPath,
                        item.Length,
                        item.LastWriteUtc,
                        category,
                        isDirectory: false,
                        warningNote: warningNote,
                        isSelected: defaultSelected));

                    if (entriesScanned % 256 == 0)
                        progress?.Report($"Analizando {category}… {candidates.Count:N0} elementos encontrados");
                }
            }
            catch (Exception ex) when (IsExpectedFsError(ex))
            {
                AddIssue(issues, _safeOps.ToDisplayPath(currentIoDir), ex.Message);
            }
        }
    }

    private void ScanOrphanFolders(
        List<CleanupCandidate> candidates,
        List<CleanupIssue> issues,
        HashSet<string> seenPaths,
        ref int entriesScanned,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report("Consultando programas instalados y procesos activos...");
        var knownTokens = BuildInstalledSoftwareTokenSet();
        var recentCutoffUtc = DateTime.UtcNow.AddDays(-30);

        var roots = new (string? Path, string Label)[]
        {
            (GetLocalAppData(), "Experto · Huérfana AppData\\Local"),
            (GetRoamingAppData(), "Experto · Huérfana AppData\\Roaming"),
            (GetProgramData(), "Experto · Huérfana ProgramData")
        };

        foreach (var (root, label) in roots)
        {
            if (cancellationToken.IsCancellationRequested) break;
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;

            try
            {
                foreach (var dirPath in Directory.EnumerateDirectories(root))
                {
                    if (cancellationToken.IsCancellationRequested) break;
                    entriesScanned++;

                    try
                    {
                        var dirInfo = new DirectoryInfo(dirPath);
                        if ((dirInfo.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0)
                            continue;

                        var folderName = dirInfo.Name;
                        if (IsWhitelistedOrActiveFolder(folderName, dirPath, knownTokens))
                            continue;

                        if (dirInfo.LastWriteTimeUtc > recentCutoffUtc)
                            continue;

                        var (sizeBytes, fileCount) = MeasureDirectoryQuick(dirPath, cancellationToken);
                        if (sizeBytes <= 0 && fileCount == 0)
                            continue;

                        if (!seenPaths.Add(dirPath))
                            continue;

                        candidates.Add(new CleanupCandidate(
                            dirPath,
                            sizeBytes,
                            dirInfo.LastWriteTimeUtc,
                            label,
                            isDirectory: true,
                            warningNote: "Posible carpeta huérfana (sin coincidencia con programas instalados ni procesos activos; verifica antes de borrar).",
                            isSelected: false));
                    }
                    catch (Exception ex) when (IsExpectedFsError(ex))
                    {
                        AddIssue(issues, dirPath, ex.Message);
                    }
                }
            }
            catch (Exception ex) when (IsExpectedFsError(ex))
            {
                AddIssue(issues, root, ex.Message);
            }
        }
    }

    private HashSet<string> BuildInstalledSoftwareTokenSet()
    {
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddTokensFromText(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var cleaned = text.Trim().Trim('"');
            tokens.Add(cleaned);
            foreach (var part in cleaned.Split([' ', '\\', '/', '-', '_', '.', '(', ')', '[', ']', ',', ':'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (part.Length >= 3)
                    tokens.Add(part);
            }
        }

        if (OperatingSystem.IsWindows())
        {
            var roots = new[] { Registry.LocalMachine, Registry.CurrentUser };
            var uninstallSubKeys = new[]
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            };

            foreach (var root in roots)
            {
                foreach (var subKeyPath in uninstallSubKeys)
                {
                    try
                    {
                        using var baseKey = root.OpenSubKey(subKeyPath);
                        if (baseKey == null) continue;

                        foreach (var subName in baseKey.GetSubKeyNames())
                        {
                            try
                            {
                                using var sub = baseKey.OpenSubKey(subName);
                                if (sub == null) continue;
                                AddTokensFromText(sub.GetValue("DisplayName") as string);
                                AddTokensFromText(sub.GetValue("Publisher") as string);
                                AddTokensFromText(sub.GetValue("InstallLocation") as string);
                                AddTokensFromText(sub.GetValue("UninstallString") as string);
                                AddTokensFromText(sub.GetValue("DisplayIcon") as string);
                            }
                            catch { }
                        }
                    }
                    catch { }
                }
            }

            // AppX packages
            try
            {
                using var appxKey = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
                if (appxKey != null)
                {
                    foreach (var name in appxKey.GetSubKeyNames())
                        AddTokensFromText(name);
                }
            }
            catch { }

            // Windows Services image paths
            try
            {
                using var servicesKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
                if (servicesKey != null)
                {
                    foreach (var svcName in servicesKey.GetSubKeyNames())
                    {
                        tokens.Add(svcName);
                        try
                        {
                            using var svc = servicesKey.OpenSubKey(svcName);
                            AddTokensFromText(svc?.GetValue("ImagePath") as string);
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        // Program Files folders
        foreach (var pf in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                     Path.Combine(GetLocalAppData(), "Programs")
                 })
        {
            if (string.IsNullOrWhiteSpace(pf) || !Directory.Exists(pf)) continue;
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(pf))
                    AddTokensFromText(Path.GetFileName(dir));
            }
            catch { }
        }

        // Active processes
        try
        {
            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    AddTokensFromText(proc.ProcessName);
                }
                catch { }
                finally
                {
                    proc.Dispose();
                }
            }
        }
        catch { }

        return tokens;
    }

    private static bool IsWhitelistedOrActiveFolder(string folderName, string fullPath, HashSet<string> installedTokens)
    {
        if (string.IsNullOrWhiteSpace(folderName)) return true;
        if (OrphanStrictWhitelist.Contains(folderName)) return true;

        foreach (var prefix in OrphanProtectedPrefixes)
        {
            if (folderName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        if (folderName.StartsWith("{", StringComparison.Ordinal) || folderName.StartsWith(".", StringComparison.Ordinal))
            return true;

        if (installedTokens.Contains(folderName) || installedTokens.Contains(fullPath))
            return true;

        var normalizedFolder = NormalizeAlphaNum(folderName);
        if (normalizedFolder.Length < 3) return true;

        foreach (var token in installedTokens)
        {
            if (token.Length < 4) continue;
            if (token.Equals(folderName, StringComparison.OrdinalIgnoreCase)) return true;

            var normalizedToken = NormalizeAlphaNum(token);
            if (normalizedToken.Length >= 4 &&
                (normalizedFolder.Contains(normalizedToken, StringComparison.OrdinalIgnoreCase) ||
                 normalizedToken.Contains(normalizedFolder, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    private (long SizeBytes, long FileCount) MeasureDirectoryQuick(string directoryPath, CancellationToken cancellationToken)
    {
        long total = 0;
        long count = 0;
        var stack = new Stack<string>();
        stack.Push(_safeOps.NormalizePathForIo(directoryPath));

        var opts = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.None,
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            ReturnSpecialDirectories = false
        };

        while (stack.Count > 0 && !cancellationToken.IsCancellationRequested)
        {
            var current = stack.Pop();
            try
            {
                var enumerable = new FileSystemEnumerable<(bool IsDir, bool IsReparse, long Length, string FullPath)>(
                    current,
                    (ref FileSystemEntry entry) => (
                        entry.IsDirectory,
                        (entry.Attributes & FileAttributes.ReparsePoint) != 0,
                        entry.IsDirectory ? 0L : entry.Length,
                        entry.ToFullPath()),
                    opts);

                foreach (var entry in enumerable)
                {
                    if (cancellationToken.IsCancellationRequested) break;
                    if (entry.IsReparse) continue;
                    if (entry.IsDir) stack.Push(entry.FullPath);
                    else
                    {
                        count++;
                        total = total > long.MaxValue - entry.Length ? long.MaxValue : total + entry.Length;
                    }
                }
            }
            catch { }
        }

        return (total, count);
    }

    private string GetLocalAppData() =>
        !string.IsNullOrWhiteSpace(_localAppDataOverride)
            ? _localAppDataOverride
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    private string GetRoamingAppData() =>
        !string.IsNullOrWhiteSpace(_roamingAppDataOverride)
            ? _roamingAppDataOverride
            : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    private string GetProgramData() =>
        !string.IsNullOrWhiteSpace(_programDataOverride)
            ? _programDataOverride
            : Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

    private static string NormalizeAlphaNum(string text) =>
        new(text.Where(char.IsLetterOrDigit).ToArray());

    private static void AddIssue(List<CleanupIssue> issues, string path, string message)
    {
        if (issues.Count < MaxReportedIssues)
            issues.Add(new CleanupIssue(path, message));
    }

    private static bool IsExpectedFsError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or SecurityException or PathTooLongException or ArgumentException or NotSupportedException;

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(
        [MarshalAs(UnmanagedType.LPStruct)] Guid rfid,
        uint dwFlags,
        IntPtr hToken,
        out IntPtr pszPath);
}
