using System.Collections.Generic;

namespace Wpc_SutilBox.Models
{
    public sealed record CleanupIssue(string Path, string Message);

    public sealed record CleanupPreviewResult(
        IReadOnlyList<CleanupCandidate> Candidates,
        IReadOnlyList<CleanupIssue> Issues,
        int EntriesScanned,
        bool IsCancelled,
        bool IsTruncated);
}