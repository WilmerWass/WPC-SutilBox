using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace Wpc_SutilBox.Models
{
    public sealed class CleanupCandidate : INotifyPropertyChanged
    {
        private bool _canDelete = true;
        private bool _isSelected;
        private string _resultMessage = "Pendiente de confirmación.";

        public CleanupCandidate(
            string path,
            long sizeBytes,
            DateTime lastWriteTimeUtc,
            string category,
            bool isDirectory = false,
            string? warningNote = null,
            bool isSelected = false)
        {
            Path = path;
            SizeBytes = sizeBytes;
            LastWriteTimeUtc = lastWriteTimeUtc;
            Category = category;
            IsDirectory = isDirectory;
            WarningNote = warningNote ?? string.Empty;
            _isSelected = isSelected;
        }

        public string Path { get; }
        public long SizeBytes { get; }
        public DateTime LastWriteTimeUtc { get; }
        public string Category { get; }
        public bool IsDirectory { get; }
        public string WarningNote { get; }

        public string DisplayName
        {
            get
            {
                var trimmed = System.IO.Path.TrimEndingDirectorySeparator(Path);
                var name = System.IO.Path.GetFileName(trimmed);
                return string.IsNullOrWhiteSpace(name) ? Path : name;
            }
        }

        public string FormattedSize => DiskFolderEntry.FormatBytes(SizeBytes);
        public string LastWriteTimeLocalDisplay => LastWriteTimeUtc == DateTime.MinValue
            ? "—"
            : LastWriteTimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        public bool CanDelete { get => _canDelete; private set => SetProperty(ref _canDelete, value); }
        public string ResultMessage { get => _resultMessage; private set => SetProperty(ref _resultMessage, value); }

        public event PropertyChangedEventHandler? PropertyChanged;

        public void SetResult(CleanupFileResult result)
        {
            CanDelete = false;
            IsSelected = false;
            ResultMessage = result.Message;
        }

        private void SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (Equals(field, value)) return;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
