using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Wpc_SutilBox.Models;

namespace Wpc_SutilBox.Core;

public interface ICleanupWorkspaceService
{
    string ResolveDownloadsFolderPath();

    Task<CleanupPreviewResult> PreviewStandardCleanupAsync(
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default);

    Task<CleanupPreviewResult> PreviewExpertCleanupAsync(
        ExpertCleanupSelection selection,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default);

    Task<CleanupPreviewResult> PreviewDownloadsCleanupAsync(
        DownloadsAgeFilter ageFilter,
        string? customDownloadsPath = null,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default);

    Task<CleanupExecutionSummary> ExecuteCleanupAsync(
        IReadOnlyCollection<CleanupCandidate> candidates,
        bool sendToRecycleBin,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default);
}
