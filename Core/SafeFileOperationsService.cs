using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace Wpc_SutilBox.Core;

public sealed class SafeFileOperationsService : ISafeFileOperationsService
{
    private const int ErrorSharingViolation = 32;
    private const int ErrorLockViolation = 33;

    private static readonly HashSet<string> CriticalSystemFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "pagefile.sys",
        "hiberfil.sys",
        "swapfile.sys",
        "bootmgr",
        "bootnxt",
        "ntuser.dat",
        "ntuser.dat.log1",
        "ntuser.dat.log2",
        "usrclass.dat"
    };

    private static readonly HashSet<string> CriticalRootFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "$Recycle.Bin",
        "System Volume Information",
        "Recovery",
        "Boot",
        "EFI",
        "Config.Msi"
    };

    public string NormalizePathForIo(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        var trimmed = path.Trim().Trim('"');
        if (trimmed.StartsWith(@"\\?\", StringComparison.Ordinal))
            return trimmed;

        var full = Path.GetFullPath(trimmed);
        if (full.Length < 248)
            return full;

        return full.StartsWith(@"\\", StringComparison.Ordinal)
            ? @"\\?\UNC\" + full[2..]
            : @"\\?\" + full;
    }

    public string ToDisplayPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            return @"\\" + path[8..];

        return path.StartsWith(@"\\?\", StringComparison.Ordinal)
            ? path[4..]
            : path;
    }

    public bool IsCriticalSystemPath(string path, out string reason)
    {
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            reason = "La ruta está vacía.";
            return true;
        }

        string normalized;
        try
        {
            normalized = TrimTrailingSeparators(Path.GetFullPath(ToDisplayPath(path)));
        }
        catch (Exception ex)
        {
            reason = $"Ruta no válida: {ex.Message}";
            return true;
        }

        var root = Path.GetPathRoot(normalized);
        if (!string.IsNullOrEmpty(root) && normalized.Equals(TrimTrailingSeparators(root), StringComparison.OrdinalIgnoreCase))
        {
            reason = "No se puede eliminar la raíz de una unidad de disco.";
            return true;
        }

        var fileName = Path.GetFileName(normalized);
        if (CriticalRootFolderNames.Contains(fileName) &&
            string.Equals(Path.GetDirectoryName(normalized), TrimTrailingSeparators(root ?? string.Empty), StringComparison.OrdinalIgnoreCase))
        {
            reason = $"La carpeta crítica del sistema «{fileName}» está protegida.";
            return true;
        }

        var windowsDir = TrimTrailingSeparators(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        var systemDir = TrimTrailingSeparators(Environment.SystemDirectory);
        var programFiles = TrimTrailingSeparators(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        var programFilesX86 = TrimTrailingSeparators(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        var programData = TrimTrailingSeparators(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
        var userProfile = TrimTrailingSeparators(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        var usersRoot = string.IsNullOrEmpty(userProfile) ? string.Empty : TrimTrailingSeparators(Path.GetDirectoryName(userProfile) ?? string.Empty);

        var criticalExact = new (string Path, string Label)[]
        {
            (windowsDir, "Windows"),
            (systemDir, "System32"),
            (Path.Combine(windowsDir, "SysWOW64"), "SysWOW64"),
            (Path.Combine(windowsDir, "WinSxS"), "WinSxS"),
            (Path.Combine(windowsDir, "Boot"), "Windows\\Boot"),
            (Path.Combine(windowsDir, "Fonts"), "Windows\\Fonts"),
            (Path.Combine(windowsDir, "servicing"), "Windows\\servicing"),
            (Path.Combine(windowsDir, "SystemApps"), "Windows\\SystemApps"),
            (programFiles, "Program Files"),
            (programFilesX86, "Program Files (x86)"),
            (programData, "ProgramData"),
            (usersRoot, "Users"),
            (userProfile, "Perfil de usuario"),
            (TrimTrailingSeparators(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)), "AppData\\Local"),
            (TrimTrailingSeparators(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)), "AppData\\Roaming"),
            (TrimTrailingSeparators(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)), "Escritorio"),
            (TrimTrailingSeparators(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)), "Documentos")
        };

        foreach (var (critical, label) in criticalExact)
        {
            if (string.IsNullOrWhiteSpace(critical)) continue;
            if (normalized.Equals(critical, StringComparison.OrdinalIgnoreCase))
            {
                reason = $"La ruta crítica «{label}» está bloqueada contra borrado.";
                return true;
            }
        }

        // Also block deleting subfolders directly inside Windows core directories except Temp/Prefetch/Minidump/Logs/SoftwareDistribution
        if (!string.IsNullOrEmpty(windowsDir) && IsSubpathOf(normalized, windowsDir))
        {
            var windowsAllowedCleanupDirs = new[]
            {
                Path.Combine(windowsDir, "Temp"),
                Path.Combine(windowsDir, "Prefetch"),
                Path.Combine(windowsDir, "Minidump"),
                Path.Combine(windowsDir, "Logs")
            };

            bool isUnderAllowedWindowsSubdir = false;
            foreach (var allowed in windowsAllowedCleanupDirs)
            {
                if (IsSubpathOf(normalized, allowed) && !normalized.Equals(TrimTrailingSeparators(allowed), StringComparison.OrdinalIgnoreCase))
                {
                    isUnderAllowedWindowsSubdir = true;
                    break;
                }
            }

            if (!isUnderAllowedWindowsSubdir)
            {
                reason = "Las carpetas dentro del directorio de Windows están protegidas.";
                return true;
            }
        }

        if ((!string.IsNullOrEmpty(programFiles) && IsSubpathOf(normalized, programFiles)) ||
            (!string.IsNullOrEmpty(programFilesX86) && IsSubpathOf(normalized, programFilesX86)))
        {
            reason = "No se pueden borrar carpetas dentro de Program Files desde el mapa de espacio.";
            return true;
        }

        return false;
    }

    public bool IsProtectedPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return true;

        try
        {
            var display = ToDisplayPath(path);
            var full = TrimTrailingSeparators(Path.GetFullPath(display));
            var name = Path.GetFileName(full);
            if (CriticalSystemFileNames.Contains(name))
                return true;

            var windowsDir = TrimTrailingSeparators(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            var programFiles = TrimTrailingSeparators(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            var programFilesX86 = TrimTrailingSeparators(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));

            if (!string.IsNullOrEmpty(windowsDir) &&
                (full.Equals(windowsDir, StringComparison.OrdinalIgnoreCase) || IsSubpathOf(full, windowsDir)))
            {
                var temp = TrimTrailingSeparators(Path.Combine(windowsDir, "Temp"));
                var prefetch = TrimTrailingSeparators(Path.Combine(windowsDir, "Prefetch"));
                var minidump = TrimTrailingSeparators(Path.Combine(windowsDir, "Minidump"));
                var logs = TrimTrailingSeparators(Path.Combine(windowsDir, "Logs"));
                bool isSafeRotatedWindowsLog = IsSubpathOf(full, logs)
                    && (name.StartsWith("CbsPersist", StringComparison.OrdinalIgnoreCase)
                        || name.EndsWith(".old", StringComparison.OrdinalIgnoreCase)
                        || name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase));

                if (!IsSubpathOf(full, temp) && !IsSubpathOf(full, prefetch) && !IsSubpathOf(full, minidump) && !isSafeRotatedWindowsLog)
                    return true;
            }

            if ((!string.IsNullOrEmpty(programFiles) && IsSubpathOf(full, programFiles)) ||
                (!string.IsNullOrEmpty(programFilesX86) && IsSubpathOf(full, programFilesX86)))
            {
                return true;
            }

            var root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root))
            {
                foreach (var folder in CriticalRootFolderNames)
                {
                    var sysFolder = TrimTrailingSeparators(Path.Combine(root, folder));
                    if (full.Equals(sysFolder, StringComparison.OrdinalIgnoreCase) || IsSubpathOf(full, sysFolder))
                        return true;
                }
            }

            return false;
        }
        catch
        {
            return true;
        }
    }

    public bool IsFileInUse(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        try
        {
            var ioPath = NormalizePathForIo(path);
            if (!File.Exists(ioPath)) return false;
            var attributes = File.GetAttributes(ioPath);
            if ((attributes & FileAttributes.Directory) != 0) return false;
            if ((attributes & FileAttributes.ReparsePoint) != 0) return false;

            using var stream = new FileStream(ioPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException ex) when (IsSharingOrLockViolation(ex))
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }

    public bool DeleteFile(string path, bool sendToRecycleBin, out string reason)
    {
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            reason = "Ruta vacía.";
            return false;
        }

        try
        {
            var displayPath = Path.GetFullPath(ToDisplayPath(path));
            var ioPath = NormalizePathForIo(displayPath);

            if (!File.Exists(ioPath))
            {
                reason = "El archivo ya no existe.";
                return false;
            }

            if ((File.GetAttributes(ioPath) & FileAttributes.ReparsePoint) != 0)
            {
                reason = "Punto de reanálisis omitido por seguridad.";
                return false;
            }

            if (IsProtectedPath(displayPath))
            {
                reason = "Ruta protegida del sistema.";
                return false;
            }

            if (sendToRecycleBin)
            {
                if (displayPath.Length >= 260)
                {
                    reason = "Ruta >260 caracteres: la Papelera no admite esta longitud; usa borrado permanente o mueve el archivo.";
                    return false;
                }

                return TrySendToRecycleBin(displayPath, out reason);
            }

            ClearReadOnlyAttributeIfNeeded(ioPath);
            File.Delete(ioPath);
            if (File.Exists(ioPath))
            {
                reason = "Windows no confirmó la eliminación del archivo.";
                return false;
            }

            reason = "Eliminado permanentemente.";
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            reason = "Acceso denegado.";
            return false;
        }
        catch (IOException ex)
        {
            reason = IsSharingOrLockViolation(ex) ? "En uso por otro proceso." : ex.Message;
            return false;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            reason = ex.Message;
            return false;
        }
    }

    public bool DeleteDirectory(string path, bool sendToRecycleBin, out string reason)
    {
        reason = string.Empty;
        if (IsCriticalSystemPath(path, out var blockReason))
        {
            reason = blockReason;
            return false;
        }

        try
        {
            var displayPath = Path.GetFullPath(ToDisplayPath(path));
            var ioPath = NormalizePathForIo(displayPath);

            if (!Directory.Exists(ioPath))
            {
                reason = "La carpeta ya no existe.";
                return false;
            }

            if ((File.GetAttributes(ioPath) & FileAttributes.ReparsePoint) != 0)
            {
                reason = "Punto de reanálisis o junction omitido por seguridad.";
                return false;
            }

            if (sendToRecycleBin)
            {
                if (displayPath.Length >= 260)
                {
                    reason = "Ruta >260 caracteres: la Papelera no admite esta longitud; usa borrado permanente tras revisar.";
                    return false;
                }

                return TrySendToRecycleBin(displayPath, out reason);
            }

            Directory.Delete(ioPath, recursive: true);
            if (Directory.Exists(ioPath))
            {
                reason = "Windows no confirmó la eliminación de la carpeta.";
                return false;
            }

            reason = "Carpeta eliminada permanentemente.";
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            reason = "Acceso denegado.";
            return false;
        }
        catch (IOException ex)
        {
            reason = IsSharingOrLockViolation(ex) ? "Carpeta o archivo interno en uso." : ex.Message;
            return false;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            reason = ex.Message;
            return false;
        }
    }

    public bool MoveFile(string sourcePath, string destinationDirectory, out string destinationPath, out string reason)
    {
        destinationPath = string.Empty;
        reason = string.Empty;

        if (string.IsNullOrWhiteSpace(sourcePath) || string.IsNullOrWhiteSpace(destinationDirectory))
        {
            reason = "Origen o destino no válido.";
            return false;
        }

        try
        {
            var displaySource = Path.GetFullPath(ToDisplayPath(sourcePath));
            var displayDestDir = Path.GetFullPath(ToDisplayPath(destinationDirectory));
            var ioSource = NormalizePathForIo(displaySource);
            var ioDestDir = NormalizePathForIo(displayDestDir);

            if (IsProtectedPath(displaySource))
            {
                reason = "Archivo protegido del sistema; operación bloqueada.";
                return false;
            }

            if (!File.Exists(ioSource))
            {
                reason = "El archivo de origen ya no existe.";
                return false;
            }

            if (!Directory.Exists(ioDestDir))
            {
                reason = "La carpeta de destino no existe.";
                return false;
            }

            var currentDir = TrimTrailingSeparators(Path.GetDirectoryName(displaySource) ?? string.Empty);
            if (currentDir.Equals(TrimTrailingSeparators(displayDestDir), StringComparison.OrdinalIgnoreCase))
            {
                reason = "El archivo ya se encuentra en esa carpeta.";
                return false;
            }

            var fileName = Path.GetFileName(displaySource);
            destinationPath = Path.Combine(displayDestDir, fileName);
            var ioDestination = NormalizePathForIo(destinationPath);

            if (File.Exists(ioDestination))
            {
                reason = $"Ya existe «{fileName}» en la carpeta de destino.";
                return false;
            }

            File.Move(ioSource, ioDestination);
            reason = "Archivo movido correctamente.";
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            reason = "Acceso denegado.";
            return false;
        }
        catch (IOException ex)
        {
            reason = IsSharingOrLockViolation(ex) ? "En uso por otro proceso." : ex.Message;
            return false;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            reason = ex.Message;
            return false;
        }
    }

    private static bool TrySendToRecycleBin(string displayPath, out string reason)
    {
        if (!OperatingSystem.IsWindows())
        {
            reason = "La Papelera de reciclaje solo está disponible en Windows.";
            return false;
        }

        const uint foDelete = 0x0003;
        const ushort fofSilent = 0x0004;
        const ushort fofNoConfirmation = 0x0010;
        const ushort fofAllowUndo = 0x0040;
        const ushort fofNoErrorUi = 0x0400;

        string doubleNullPath = displayPath.TrimEnd('\0') + "\0\0";
        ushort flags = fofAllowUndo | fofNoConfirmation | fofNoErrorUi | fofSilent;

        int result;
        bool aborted;

        if (IntPtr.Size == 8)
        {
            var op64 = new SHFILEOPSTRUCT64
            {
                hwnd = IntPtr.Zero,
                wFunc = foDelete,
                pFrom = doubleNullPath,
                pTo = null,
                fFlags = flags,
                fAnyOperationsAborted = false,
                hNameMappings = IntPtr.Zero,
                lpszProgressTitle = null
            };
            result = SHFileOperation64(ref op64);
            aborted = op64.fAnyOperationsAborted;
        }
        else
        {
            var op32 = new SHFILEOPSTRUCT32
            {
                hwnd = IntPtr.Zero,
                wFunc = foDelete,
                pFrom = doubleNullPath,
                pTo = null,
                fFlags = flags,
                fAnyOperationsAborted = false,
                hNameMappings = IntPtr.Zero,
                lpszProgressTitle = null
            };
            result = SHFileOperation32(ref op32);
            aborted = op32.fAnyOperationsAborted;
        }

        if (result == 0 && !aborted)
        {
            reason = "Enviado a la Papelera de reciclaje.";
            return true;
        }

        if (aborted)
        {
            reason = "Operación cancelada.";
            return false;
        }

        reason = MapShellOperationError(result);
        return false;
    }

    private static string MapShellOperationError(int code) => code switch
    {
        0x05 or 0x78 or 0x79 => "Acceso denegado.",
        0x20 or 0x21 => "En uso por otro proceso.",
        0x7C or 0xCE => "Ruta no válida o demasiado larga para la Papelera.",
        _ => new Win32Exception(code).Message
    };

    private static void ClearReadOnlyAttributeIfNeeded(string ioPath)
    {
        var attrs = File.GetAttributes(ioPath);
        if ((attrs & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(ioPath, attrs & ~FileAttributes.ReadOnly);
    }

    private static bool IsSharingOrLockViolation(IOException ex)
    {
        int win32Code = ex.HResult & 0xFFFF;
        return win32Code is ErrorSharingViolation or ErrorLockViolation;
    }

    private static bool IsSubpathOf(string candidate, string parent)
    {
        var cleanParent = TrimTrailingSeparators(parent);
        var cleanCandidate = TrimTrailingSeparators(candidate);
        if (string.IsNullOrEmpty(cleanParent)) return false;
        return cleanCandidate.StartsWith(cleanParent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string TrimTrailingSeparators(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT64
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpszProgressTitle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    private struct SHFILEOPSTRUCT32
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation64(ref SHFILEOPSTRUCT64 lpFileOp);

    [DllImport("shell32.dll", EntryPoint = "SHFileOperationW", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation32(ref SHFILEOPSTRUCT32 lpFileOp);
}
