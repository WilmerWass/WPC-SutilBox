using System;
using System.Collections.Generic;

namespace Wpc_SutilBox.Models
{
    public enum CleanupFileOutcome
    {
        Deleted,
        Skipped,
        Failed,
        Cancelled
    }

    public sealed record CleanupFileResult(string Path, long SizeBytes, CleanupFileOutcome Outcome, string Message);

    public class CleanResult
    {
        public int FilesDeleted { get; set; }
        public int FoldersDeleted { get; set; }
        public int FilesFailed { get; set; }
        public int FilesSkipped { get; set; }
        public int FoldersFailed { get; set; }
        public long BytesFreed { get; set; }
        public string? Notes { get; set; }
        public bool IsCancelled { get; set; }
        public List<CleanupFileResult> FileResults { get; } = new();

        public override string ToString()
        {
            string freed = BytesFreed > 0 ? FormatBytes(BytesFreed) : "0 B";
            var status = IsCancelled ? " Limpieza cancelada." : string.Empty;
            var notes = string.IsNullOrWhiteSpace(Notes) ? string.Empty : $" {Notes}";
            return $"Eliminados: {FilesDeleted} archivos. Omitidos: {FilesSkipped}. Fallidos: {FilesFailed}. Tamaño liberado: {freed}.{status}{notes}";
        }

        private static string FormatBytes(long bytes)
        {
            string[] sizes = { "B", "KB", "MB", "GB", "TB" };
            double len = bytes;
            int order = 0;
            while (len >= 1024 && order < sizes.Length - 1)
            {
                order++;
                len = len / 1024;
            }
            return $"{len:0.##} {sizes[order]}";
        }
    }
}

