using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;

namespace Wpc_SutilBox.Models
{
    public enum DuplicateFileStatus
    {
        Pending,
        Deleted,
        Skipped,
        Failed,
        Cancelled
    }

    public sealed record DuplicateScanProgress(int ScannedFiles, int HashedFiles, int SkippedItems, string CurrentPath, string Phase);

    public sealed record DuplicateFileOperationResult(string Path, DuplicateFileStatus Status, string Message);

    public sealed class DuplicateDeletionResult
    {
        public IReadOnlyList<DuplicateFileOperationResult> Files { get; init; } = Array.Empty<DuplicateFileOperationResult>();
        public int DeletedFiles => Count(DuplicateFileStatus.Deleted);
        public int SkippedFiles => Count(DuplicateFileStatus.Skipped);
        public int FailedFiles => Count(DuplicateFileStatus.Failed);
        public int CancelledFiles => Count(DuplicateFileStatus.Cancelled);
        public long BytesFreed { get; init; }

        private int Count(DuplicateFileStatus status) =>
            Files.Count(file => file.Status == status);
    }

    public sealed class DuplicateFileRecord : INotifyPropertyChanged
    {
        private bool _keep = true;
        private DuplicateFileStatus _status = DuplicateFileStatus.Pending;
        private string _statusMessage = "Pendiente de decisión.";

        public int GroupNumber { get; init; }
        public string Hash { get; init; } = string.Empty;
        public string Path { get; init; } = string.Empty;
        public string RootPath { get; init; } = string.Empty;
        public long SizeBytes { get; init; }
        public DateTime LastWriteTimeUtc { get; init; }
        public string FileName => System.IO.Path.GetFileName(Path);
        public string FormattedSize => DiskFolderEntry.FormatBytes(SizeBytes);
        public string LastWriteTimeLocalDisplay => LastWriteTimeUtc == DateTime.MinValue
            ? "—"
            : LastWriteTimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

        public bool Keep
        {
            get => _keep;
            set
            {
                if (!SetProperty(ref _keep, value)) return;
                OnPropertyChanged(nameof(CanDelete));
            }
        }

        public bool CanDelete => !Keep && Status == DuplicateFileStatus.Pending;
        public DuplicateFileStatus Status { get => _status; private set => SetProperty(ref _status, value); }
        public string StatusMessage { get => _statusMessage; private set => SetProperty(ref _statusMessage, value); }

        public event PropertyChangedEventHandler? PropertyChanged;

        public void SetOperationResult(DuplicateFileOperationResult result)
        {
            Status = result.Status;
            StatusMessage = result.Message;
            OnPropertyChanged(nameof(CanDelete));
        }

        private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (Equals(field, value)) return false;
            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public sealed class DuplicateScanResult
    {
        public IReadOnlyList<DuplicateFileRecord> Files { get; init; } = Array.Empty<DuplicateFileRecord>();
        public IReadOnlyList<string> RootPaths { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
        public int ScannedFiles { get; init; }
        public int PartialHashedFiles { get; init; }
        public int HashedFiles { get; init; }
        public int SkippedItems { get; init; }
        public int DuplicateGroups { get; init; }
        public bool IsCancelled { get; init; }
        public bool IsTruncated { get; init; }
        public bool IsPartial => IsCancelled || IsTruncated || SkippedItems > 0 || Errors.Count > 0;
    }
}
