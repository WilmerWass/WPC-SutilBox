using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Wpc_SutilBox.Models;

namespace Wpc_SutilBox.Core
{
    public interface IDuplicateFileService
    {
        Task<DuplicateScanResult> FindDuplicatesAsync(
            IReadOnlyCollection<string> rootPaths,
            IProgress<DuplicateScanProgress>? progress,
            CancellationToken cancellationToken);

        Task<DuplicateDeletionResult> DeleteDuplicatesAsync(
            IReadOnlyCollection<DuplicateFileRecord> files,
            IReadOnlyCollection<string> selectedRoots,
            CancellationToken cancellationToken);

        Task<DuplicateDeletionResult> DeleteDuplicatesAsync(
            IReadOnlyCollection<DuplicateFileRecord> files,
            IReadOnlyCollection<string> selectedRoots,
            bool sendToRecycleBin,
            CancellationToken cancellationToken);
    }
}
