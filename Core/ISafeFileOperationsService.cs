namespace Wpc_SutilBox.Core;

public interface ISafeFileOperationsService
{
    bool IsCriticalSystemPath(string path, out string reason);
    bool IsProtectedPath(string path);
    bool IsFileInUse(string path);
    string NormalizePathForIo(string path);
    string ToDisplayPath(string path);
    bool DeleteFile(string path, bool sendToRecycleBin, out string reason);
    bool DeleteDirectory(string path, bool sendToRecycleBin, out string reason);
    bool MoveFile(string sourcePath, string destinationDirectory, out string destinationPath, out string reason);
}
