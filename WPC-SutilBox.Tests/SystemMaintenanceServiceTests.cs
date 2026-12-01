using System.Collections;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Wpc_SutilBox.Core;
using Wpc_SutilBox.Models;
using Wpc_SutilBox.ViewModels;
using Xunit;

namespace Wpc_SutilBox.Tests;

public sealed class SystemMaintenanceServiceTests
{
    [Fact]
    public void PreviewTemporaryFiles_RestrictsCandidatesToSafeUserTemporaryExtensions()
    {
        var rootPath = CreateTemporaryDirectory();
        try
        {
            var nestedPath = Directory.CreateDirectory(Path.Combine(rootPath, "nested")).FullName;
            var tempFile = WriteFile(rootPath, "candidate.tmp", 3);
            var cacheFile = WriteFile(nestedPath, "candidate.cache", 2);
            var logFile = WriteFile(rootPath, "notes.log", 4);
            var backupFile = WriteFile(rootPath, "backup.bak", 5);
            var personalFile = WriteFile(rootPath, "personal.txt", 6);
            var service = new SystemMaintenanceService(rootPath);

            var preview = service.PreviewTemporaryFiles(new CleaningOptions());

            Assert.Equal(2, preview.Candidates.Count);
            Assert.Contains(preview.Candidates, candidate => candidate.Path == tempFile);
            Assert.Contains(preview.Candidates, candidate => candidate.Path == cacheFile);
            Assert.All(preview.Candidates, candidate => Assert.Equal("Temporales del usuario", candidate.Category));
            Assert.True(File.Exists(tempFile));
            Assert.True(File.Exists(cacheFile));
            Assert.True(File.Exists(logFile));
            Assert.True(File.Exists(backupFile));
            Assert.True(File.Exists(personalFile));
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public void CleanTemporaryFiles_DeletesOnlyExplicitlySelectedPreviewCandidates()
    {
        var rootPath = CreateTemporaryDirectory();
        try
        {
            var selectedPath = WriteFile(rootPath, "selected.tmp", 5);
            var otherPath = WriteFile(rootPath, "other.temp", 7);
            var service = new SystemMaintenanceService(rootPath);
            var preview = service.PreviewTemporaryFiles(new CleaningOptions());
            var selected = Assert.Single(preview.Candidates, candidate => candidate.Path == selectedPath);

            var result = service.CleanTemporaryFiles([selected]);

            Assert.False(File.Exists(selectedPath));
            Assert.True(File.Exists(otherPath));
            Assert.Equal(1, result.FilesDeleted);
            Assert.Equal(5, result.BytesFreed);
            Assert.Equal(CleanupFileOutcome.Deleted, Assert.Single(result.FileResults).Outcome);
            Assert.True(selected.CanDelete);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public void CleanTemporaryFiles_PreservesCandidateWhenSizeOrTimestampChanges()
    {
        var rootPath = CreateTemporaryDirectory();
        try
        {
            var filePath = WriteFile(rootPath, "changed.tmp", 4);
            var service = new SystemMaintenanceService(rootPath);
            var candidate = Assert.Single(service.PreviewTemporaryFiles(new CleaningOptions()).Candidates);
            File.WriteAllBytes(filePath, new byte[4]);
            File.SetLastWriteTimeUtc(filePath, DateTime.UtcNow.AddDays(-1));

            var result = service.CleanTemporaryFiles([candidate]);

            Assert.True(File.Exists(filePath));
            Assert.Equal(1, result.FilesSkipped);
            Assert.Equal(CleanupFileOutcome.Skipped, Assert.Single(result.FileResults).Outcome);
            Assert.Contains("cambió", result.FileResults[0].Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public void CleanTemporaryFiles_RejectsCandidateOutsideAllowedTemporaryRoot()
    {
        var rootPath = CreateTemporaryDirectory();
        var outsidePath = Path.Combine(rootPath, "..", $"outside-{Guid.NewGuid():N}.tmp");
        outsidePath = Path.GetFullPath(outsidePath);
        try
        {
            var outsideFile = WriteFile(Path.GetDirectoryName(outsidePath)!, Path.GetFileName(outsidePath), 4);
            var info = new FileInfo(outsideFile);
            var candidate = new CleanupCandidate(outsideFile, info.Length, info.LastWriteTimeUtc, "Temporales del usuario");
            var result = new SystemMaintenanceService(rootPath).CleanTemporaryFiles([candidate]);

            Assert.True(File.Exists(outsideFile));
            Assert.Equal(1, result.FilesFailed);
            Assert.Equal(CleanupFileOutcome.Failed, Assert.Single(result.FileResults).Outcome);
        }
        finally
        {
            if (Directory.Exists(rootPath)) Directory.Delete(rootPath, recursive: true);
            if (File.Exists(outsidePath)) File.Delete(outsidePath);
        }
    }

    [Fact]
    public async Task CleanTemporaryFilesAsync_ReportsCancellationWithoutDeletingUnprocessedFiles()
    {
        var rootPath = CreateTemporaryDirectory();
        try
        {
            var firstPath = WriteFile(rootPath, "first.tmp", 1);
            var secondPath = WriteFile(rootPath, "second.tmp", 1);
            var candidates = new SystemMaintenanceService(rootPath).PreviewTemporaryFiles(new CleaningOptions()).Candidates;
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();

            var result = await new SystemMaintenanceService(rootPath).CleanTemporaryFilesAsync(candidates, cancellation.Token);

            Assert.True(result.IsCancelled);
            Assert.Equal(2, result.FileResults.Count);
            Assert.All(result.FileResults, item => Assert.Equal(CleanupFileOutcome.Cancelled, item.Outcome));
            Assert.True(File.Exists(firstPath));
            Assert.True(File.Exists(secondPath));
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task CleanupViewModel_RequiresConfirmationAndReportsSelectedFileResult()
    {
        var rootPath = CreateTemporaryDirectory();
        try
        {
            var selectedPath = WriteFile(rootPath, "selected.tmp", 2);
            var otherPath = WriteFile(rootPath, "other.tmp", 3);
            var dialog = new TestDialogService { ConfirmationResult = false };
            var viewModel = new CleanupViewModel(new SystemMaintenanceService(rootPath), dialog, new TestLogService());

            await viewModel.PreviewCleanupAsync();
            var selected = Assert.Single(viewModel.CleanupCandidates, candidate => candidate.Path == selectedPath);
            await viewModel.ExecuteCleanAsync(new ArrayList { selected });

            Assert.True(File.Exists(selectedPath));
            Assert.True(File.Exists(otherPath));
            Assert.Equal(1, dialog.ConfirmationCount);

            dialog.ConfirmationResult = true;
            await viewModel.ExecuteCleanAsync(new ArrayList { selected });

            Assert.False(File.Exists(selectedPath));
            Assert.True(File.Exists(otherPath));
            Assert.False(selected.CanDelete);
            Assert.Contains("Eliminado.", selected.ResultMessage);
            Assert.Equal(2, dialog.ConfirmationCount);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"WpcSutilBox.Cleanup.{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static string WriteFile(string directory, string name, int size)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, new byte[size]);
        return path;
    }

    private sealed class TestDialogService : IDialogService
    {
        public bool ConfirmationResult { get; set; }
        public int ConfirmationCount { get; private set; }

        public Task ShowMessage(string message, string title) => Task.CompletedTask;

        public Task<bool> ShowConfirmation(string message, string title)
        {
            ConfirmationCount++;
            return Task.FromResult(ConfirmationResult);
        }
    }

    private sealed class TestLogService : ILogService
    {
        public void Info(string message) { }
        public void Warn(string message) { }
        public void Error(string message, Exception? ex = null) { }
    }
}