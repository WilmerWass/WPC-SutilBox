using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Wpc_SutilBox.Models;

namespace Wpc_SutilBox.Core;

public interface IDiskMapService
{
    IReadOnlyList<StorageVolumeInfo> GetVolumes();
    Task<DiskDirectorySnapshot> LoadDirectoryAsync(string path, CancellationToken cancellationToken = default);
    Task ComputeFolderSizesAsync(
        IReadOnlyList<DiskFolderEntry> folders,
        Action? onFolderUpdated,
        Action<StorageScanError>? onOmittedItem,
        CancellationToken cancellationToken = default);
    Task RefreshInUseFlagsAsync(IReadOnlyList<DiskFileEntry> files, int maxAutoProbeCount, CancellationToken cancellationToken = default);
    void InvalidateCache(string? pathPrefix = null);
}
