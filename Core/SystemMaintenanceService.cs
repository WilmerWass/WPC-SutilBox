using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Threading;
using System.Runtime.InteropServices; // Interopservices
using Wpc_SutilBox.Models;

namespace Wpc_SutilBox.Core
{
    public class SystemMaintenanceService : ISystemMaintenanceService
    {
        [DllImport("psapi.dll")]
        private static extern int EmptyWorkingSet(IntPtr hwProc);

        private const int MaximumCleanupEntries = 20_000;
        private const int MaximumReportedIssues = 1_000;
        private const string UserTemporaryCategory = "Temporales del usuario";
        private static readonly string[] TempFileExtensions = [".tmp", ".temp", ".cache"];
        private readonly string _userTempRoot;

        public SystemMaintenanceService() : this(GetDefaultUserTempRoot()) { }

        public SystemMaintenanceService(string userTempRoot)
        {
            if (string.IsNullOrWhiteSpace(userTempRoot))
                throw new ArgumentException("La raíz temporal del usuario no puede estar vacía.", nameof(userTempRoot));
            _userTempRoot = Path.GetFullPath(userTempRoot);
        }

        public async Task<CleanupPreviewResult> PreviewTemporaryFilesAsync(
            CleaningOptions options,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(options);
            return await Task.Run(() => PreviewTemporaryFiles(options, cancellationToken));
        }

        public CleanupPreviewResult PreviewTemporaryFiles(
            CleaningOptions options,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(options);
            var candidates = new List<CleanupCandidate>();
            var issues = new List<CleanupIssue>();
            var pending = new Stack<string>();
            int entriesScanned = 0;
            bool isCancelled = false;
            bool isTruncated = false;

            if (!options.CleanUserTemp)
                return new CleanupPreviewResult(candidates, issues, entriesScanned, isCancelled, isTruncated);

            if (!Directory.Exists(_userTempRoot))
            {
                AddIssue(issues, _userTempRoot, "La carpeta temporal autorizada no existe o no es accesible.");
                return new CleanupPreviewResult(candidates, issues, entriesScanned, isCancelled, isTruncated);
            }

            if (!IsSafeDirectoryChain(_userTempRoot))
            {
                AddIssue(issues, _userTempRoot, "La carpeta temporal autorizada o uno de sus padres es un punto de reanálisis.");
                return new CleanupPreviewResult(candidates, issues, entriesScanned, isCancelled, isTruncated);
            }

            pending.Push(_userTempRoot);
            while (pending.Count > 0 && !isCancelled && !isTruncated)
            {
                var current = pending.Pop();
                try
                {
                    foreach (var entry in Directory.EnumerateFileSystemEntries(current))
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            isCancelled = true;
                            break;
                        }
                        if (entriesScanned >= MaximumCleanupEntries)
                        {
                            isTruncated = true;
                            AddIssue(issues, current, $"Se alcanzó el límite de {MaximumCleanupEntries:N0} entradas; el análisis es parcial.");
                            break;
                        }

                        entriesScanned++;
                        try
                        {
                            var attributes = File.GetAttributes(entry);
                            if ((attributes & FileAttributes.ReparsePoint) != 0)
                            {
                                AddIssue(issues, entry, "Punto de reanálisis omitido.");
                                continue;
                            }

                            if ((attributes & FileAttributes.Directory) != 0)
                            {
                                if (IsSafeDirectoryChain(entry))
                                    pending.Push(entry);
                                else
                                    AddIssue(issues, entry, "Directorio fuera de la raíz permitida o con un padre no seguro.");
                                continue;
                            }

                            if (!IsAllowedTemporaryFile(entry)) continue;
                            var info = new FileInfo(entry);
                            if (info.Exists && !IsReparsePoint(info))
                                candidates.Add(new CleanupCandidate(info.FullName, info.Length, info.LastWriteTimeUtc, UserTemporaryCategory));
                        }
                        catch (Exception ex) when (IsExpectedFileSystemError(ex))
                        {
                            AddIssue(issues, entry, ex.Message);
                        }
                    }
                }
                catch (Exception ex) when (IsExpectedFileSystemError(ex))
                {
                    AddIssue(issues, current, ex.Message);
                }
            }

            isCancelled |= cancellationToken.IsCancellationRequested;
            var distinctCandidates = candidates
                .GroupBy(candidate => candidate.Path, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .OrderByDescending(candidate => candidate.SizeBytes)
                .ThenBy(candidate => candidate.Path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            return new CleanupPreviewResult(distinctCandidates, issues, entriesScanned, isCancelled, isTruncated);
        }

        public async Task<CleanResult> CleanTemporaryFilesAsync(
            IReadOnlyCollection<CleanupCandidate> candidates,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(candidates);
            return await Task.Run(() => CleanTemporaryFiles(candidates, cancellationToken));
        }

        public CleanResult CleanTemporaryFiles(
            IReadOnlyCollection<CleanupCandidate> candidates,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(candidates);
            var result = new CleanResult();
            var files = candidates.ToArray();

            for (int index = 0; index < files.Length; index++)
            {
                var candidate = files[index];
                if (cancellationToken.IsCancellationRequested)
                {
                    result.IsCancelled = true;
                    for (int remaining = index; remaining < files.Length; remaining++)
                    {
                        var pending = files[remaining];
                        AddFileResult(result, new CleanupFileResult(pending.Path, pending.SizeBytes,
                            CleanupFileOutcome.Cancelled, "Cancelado antes de volver a validar el archivo."));
                    }
                    break;
                }

                if (candidate == null || !IsSafeCandidateFile(candidate.Path))
                {
                    AddFileResult(result, new CleanupFileResult(candidate?.Path ?? string.Empty, candidate?.SizeBytes ?? 0,
                        CleanupFileOutcome.Failed, "Ruta o extensión fuera de la política permitida."));
                    continue;
                }

                try
                {
                    var fullPath = Path.GetFullPath(candidate.Path);
                    var info = new FileInfo(fullPath);
                    if (!info.Exists)
                    {
                        AddFileResult(result, new CleanupFileResult(fullPath, candidate.SizeBytes,
                            CleanupFileOutcome.Skipped, "El archivo ya no existe."));
                        continue;
                    }

                    if (IsReparsePoint(info) || !IsSafeDirectoryChain(info.DirectoryName ?? string.Empty))
                    {
                        AddFileResult(result, new CleanupFileResult(fullPath, candidate.SizeBytes,
                            CleanupFileOutcome.Failed, "El archivo o uno de sus directorios es un punto de reanálisis o está fuera de la raíz permitida."));
                        continue;
                    }

                    if (info.Length != candidate.SizeBytes || info.LastWriteTimeUtc != candidate.LastWriteTimeUtc)
                    {
                        AddFileResult(result, new CleanupFileResult(fullPath, candidate.SizeBytes,
                            CleanupFileOutcome.Skipped, "El tamaño o la fecha cambió desde la vista previa; vuelve a analizar."));
                        continue;
                    }

                    File.Delete(fullPath);
                    if (File.Exists(fullPath))
                    {
                        AddFileResult(result, new CleanupFileResult(fullPath, candidate.SizeBytes,
                            CleanupFileOutcome.Failed, "Windows no confirmó la eliminación."));
                        continue;
                    }

                    AddFileResult(result, new CleanupFileResult(fullPath, candidate.SizeBytes,
                        CleanupFileOutcome.Deleted, "Eliminado."));
                }
                catch (Exception ex) when (IsExpectedFileSystemError(ex) || ex is ArgumentException or NotSupportedException)
                {
                    AddFileResult(result, new CleanupFileResult(candidate.Path, candidate.SizeBytes,
                        CleanupFileOutcome.Failed, ex.Message));
                }
            }

            return result;
        }

        private bool IsSafeCandidateDirectory(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory)) return false;
            try
            {
                var fullPath = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var root = Path.GetFullPath(_userTempRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return fullPath.Equals(root, StringComparison.OrdinalIgnoreCase)
                       || fullPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private bool IsSafeCandidateFile(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return false;
            try
            {
                var fullPath = Path.GetFullPath(filePath);
                var directory = Path.GetDirectoryName(fullPath);
                var root = Path.GetFullPath(_userTempRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                           + Path.DirectorySeparatorChar;
                return directory != null && fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                       && IsSafeCandidateDirectory(directory) && IsAllowedTemporaryFile(fullPath);
            }
            catch { return false; }
        }

        private bool IsSafeDirectoryChain(string directory)
        {
            try
            {
                if (!IsSafeCandidateDirectory(directory)) return false;
                var current = Path.GetFullPath(directory);

                while (!string.IsNullOrWhiteSpace(current))
                {
                    if (IsReparsePoint(new DirectoryInfo(current))) return false;
                    current = Directory.GetParent(current)?.FullName ?? string.Empty;
                }

                return true;
            }
            catch (Exception ex) when (IsExpectedFileSystemError(ex) || ex is ArgumentException or NotSupportedException)
            {
                return false;
            }
        }

        private static bool IsAllowedTemporaryFile(string path) =>
            TempFileExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

        private static string GetDefaultUserTempRoot()
        {
            var localApplicationData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localApplicationData))
                throw new InvalidOperationException("No se pudo determinar la carpeta LocalAppData del usuario actual.");
            return Path.Combine(localApplicationData, "Temp");
        }

        private static void AddIssue(List<CleanupIssue> issues, string path, string message)
        {
            if (issues.Count < MaximumReportedIssues)
                issues.Add(new CleanupIssue(path, message));
        }

        private static void AddFileResult(CleanResult result, CleanupFileResult fileResult)
        {
            result.FileResults.Add(fileResult);
            switch (fileResult.Outcome)
            {
                case CleanupFileOutcome.Deleted:
                    result.FilesDeleted++;
                    result.BytesFreed = result.BytesFreed > long.MaxValue - fileResult.SizeBytes
                        ? long.MaxValue
                        : result.BytesFreed + fileResult.SizeBytes;
                    break;
                case CleanupFileOutcome.Skipped:
                    result.FilesSkipped++;
                    break;
                case CleanupFileOutcome.Failed:
                    result.FilesFailed++;
                    break;
                case CleanupFileOutcome.Cancelled:
                    result.IsCancelled = true;
                    break;
            }
        }

        private static bool IsExpectedFileSystemError(Exception ex) =>
            ex is IOException or UnauthorizedAccessException or System.Security.SecurityException;

        private static bool IsReparsePoint(FileSystemInfo info) =>
            (info.Attributes & FileAttributes.ReparsePoint) != 0;

        public async Task<CleanResult> OptimizeMemoryAsync()
        {
             return await Task.Run(() => OptimizeMemory());
        }

        public CleanResult OptimizeMemory()
        {
            try 
            {
                // Simplemente ejecutaremos la optimización.
                
                // Simplemente ejecutaremos la optimización.
                var processes = Process.GetProcesses();
                foreach (var p in processes)
                {
                    try 
                    {
                        if (!p.HasExited)
                        {
                            EmptyWorkingSet(p.Handle);
                        }
                    } 
                    catch { } // Ignorar acceso denegado, etc.
                }

                // Como marcador de posición para los bytes liberados, no podemos calcularlos fácilmente sin verificar la memoria global antes y después.
                // Devolveremos 0 bytes pero estableceremos un mensaje de éxito.
                return new CleanResult { BytesFreed = 0, Notes = "Procesos optimizados." };
            }
            catch (Exception ex)
            {
                 return new CleanResult { FilesFailed = 1, Notes = ex.Message };
            }
        }

        public async Task OptimizeSelfAsync()
        {
            await Task.Run(() =>
            {
                try
                {
                    // 1. Forzar recolección de basura
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();

                    // 2. Liberar Working Set (Memoria en Task Manager)
                    EmptyWorkingSet(Process.GetCurrentProcess().Handle);
                }
                catch { }
            });
        }

        public async Task<ProcessLaunchResult> FlushDnsAsync()
        {
            return await Task.Run(() => LaunchElevated("cmd.exe", "/c ipconfig /flushdns"));
        }

        public async Task<ProcessLaunchResult> AnalyzeDiskAsync()
        {
            return await Task.Run(() =>
            {
                string? sysDrive = Path.GetPathRoot(Environment.SystemDirectory);
                if (string.IsNullOrEmpty(sysDrive))
                {
                    return new ProcessLaunchResult { Started = false, Message = "No se pudo determinar la unidad del sistema." };
                }
                // /A = Analizar, /V = Verbose
                return LaunchElevated("cmd.exe", $"/c defrag {sysDrive.TrimEnd('\\')} /A /V");
            });
        }


        public async Task<ProcessLaunchResult> RebuildSearchIndexAsync()
        {
            // La forma segura es abrir el panel de control
            return await Task.Run(() => LaunchElevated("control.exe", "srchadmin.dll"));
        }

        public async Task<ProcessLaunchResult> ResetNetworkAsync()
        {
            // Ejecutar una secuencia de comandos de red
            return await Task.Run(() => LaunchElevated("cmd.exe", "/c ipconfig /release && ipconfig /renew && ipconfig /flushdns && netsh int ip reset && netsh winsock reset"));
        }

        public bool IsAdministrator()
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }

        public async Task<ProcessLaunchResult> LaunchSystemFileCheckerAsync()
        {
            // sfc /scannow debe ejecutarse con privilegios elevados; abrimos una consola elevada si no somos administradores
            return await Task.Run(() => LaunchElevated("cmd.exe", "/c sfc /scannow"));
        }

        public async Task<ProcessLaunchResult> LaunchDISMHealthRestoreAsync()
        {
            // Restauración de salud de DISM
            return await Task.Run(() => LaunchElevated("cmd.exe", "/c DISM /Online /Cleanup-Image /RestoreHealth"));
        }

        public async Task<ProcessLaunchResult> LaunchCHKDSKAsync()
        {
            // Programar chkdsk en el próximo arranque para la unidad del sistema
            return await Task.Run(() =>
            {
                string? sysDrive = Path.GetPathRoot(Environment.SystemDirectory);
                if (string.IsNullOrEmpty(sysDrive))
                {
                    return new ProcessLaunchResult { Started = false, Message = "No se pudo determinar la unidad del sistema." };
                }
                // Usamos echo Y | para confirmar automáticamente la programación del análisis en el próximo reinicio
                return LaunchElevated("cmd.exe", $"/c echo Y | chkdsk {sysDrive.TrimEnd('\\')} /F /R");
            });
        }

        private ProcessLaunchResult LaunchElevated(string fileName, string arguments)
        {
            Process? p = null;
            string standardOutput = string.Empty;
            string standardError = string.Empty;
            int? exitCode = null;
            try
            {
                if (IsAdministrator())
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = fileName,
                        Arguments = arguments,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    p = Process.Start(psi);
                    if (p == null) return new ProcessLaunchResult { Started = false, Message = "No se pudo iniciar el proceso." };
                    standardOutput = p.StandardOutput.ReadToEnd();
                    standardError = p.StandardError.ReadToEnd();
                    p.WaitForExit();
                    exitCode = p.ExitCode;
                    return new ProcessLaunchResult
                    {
                        Started = true,
                        ExitCode = exitCode,
                        Message = $"Proceso completado. Código de salida: {exitCode}.",
                        StandardOutput = standardOutput,
                        StandardError = standardError
                    };
                }
                else
                {
                    var psCommand = $"Start-Process -FilePath \\\"{fileName}\\\" -ArgumentList \\\"{arguments}\\\" -Verb RunAs";
                    var psi = new ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = $"-NoProfile -ExecutionPolicy Bypass -Command \"{psCommand}\"",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    p = Process.Start(psi);
                    if (p == null) return new ProcessLaunchResult { Started = false, Message = "No se pudo solicitar elevación." };
                    standardOutput = p.StandardOutput.ReadToEnd();
                    standardError = p.StandardError.ReadToEnd();
                    p.WaitForExit();
                    exitCode = p.ExitCode;
                    return new ProcessLaunchResult
                    {
                        Started = exitCode == 0,
                        ExitCode = exitCode,
                        Message = "Se solicitó elevación. Acepte el cuadro de UAC para continuar.",
                        StandardOutput = standardOutput,
                        StandardError = standardError
                    };
                }
            }
            catch (Exception ex)
            {
                return new ProcessLaunchResult { Started = false, Message = $"Error al iniciar o ejecutar el proceso: {ex.Message}", StandardError = ex.ToString() };
            }
            finally
            {
                p?.Dispose();
            }
        }
    }
}

