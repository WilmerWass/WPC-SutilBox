using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Wpc_SutilBox.Models
{
    public sealed class CleanupCandidate : INotifyPropertyChanged
    {
        private bool _canDelete = true;
        private string _resultMessage = "Pendiente de confirmación.";

        public CleanupCandidate(string path, long sizeBytes, DateTime lastWriteTimeUtc, string category)
        {
            Path = path;
            SizeBytes = sizeBytes;
            LastWriteTimeUtc = lastWriteTimeUtc;
            Category = category;
        }

        public string Path { get; }
        public long SizeBytes { get; }
        public DateTime LastWriteTimeUtc { get; }
        public string Category { get; }
        public bool CanDelete { get => _canDelete; private set => SetProperty(ref _canDelete, value); }
        public string ResultMessage { get => _resultMessage; private set => SetProperty(ref _resultMessage, value); }

        public event PropertyChangedEventHandler? PropertyChanged;

        public void SetResult(CleanupFileResult result)
        {
            CanDelete = false;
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
