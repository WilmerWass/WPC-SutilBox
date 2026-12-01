using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Wpc_SutilBox.Core;
using Wpc_SutilBox.Models;
using Wpc_SutilBox.ViewModels;
using Xunit;

namespace Wpc_SutilBox.Tests;

public sealed class DuplicateFileServiceTests
{
    [Fact]
    public async Task FindDuplicatesAsync_ScansMultipleRootsAndConfirmsBySha256()
    {
        var firstRoot = CreateTemporaryDirectory();
        var secondRoot = CreateTemporaryDirectory();
        try
        {
            var nested = Directory.CreateDirectory(Path.Combine(firstRoot, "nested")).FullName;
            var firstCopy = WriteFile(nested, "first-name.bin", [1, 2, 3, 4]);
            var identicalCopy = WriteFile(secondRoot, "different-name.dat", [1, 2, 3, 4]);
            var sameSizeDifferentContent = WriteFile(secondRoot, "same-size.bin", [4, 3, 2, 1]);
            var service = CreateService();

            var result = await service.FindDuplicatesAsync([firstRoot, secondRoot], null, CancellationToken.None);

            Assert.Equal(3, result.ScannedFiles);
            Assert.Equal(3, result.HashedFiles);
            Assert.Equal(1, result.DuplicateGroups);
            Assert.Equal(2, result.Files.Count);
            Assert.Equal(result.Files[0].Hash, result.Files[1].Hash);
            Assert.NotEqual(firstRoot, secondRoot);
            Assert.Contains(result.Files, file => file.Path == firstCopy);
            Assert.Contains(result.Files, file => file.Path == identicalCopy);
            Assert.DoesNotContain(result.Files, file => file.Path == sameSizeDifferentContent);
            Assert.All(result.Files, file => Assert.True(file.Keep));
            Assert.True(File.Exists(firstCopy));
            Assert.True(File.Exists(identicalCopy));
            Assert.True(File.Exists(sameSizeDifferentContent));
        }
        finally
        {
            Directory.Delete(firstRoot, recursive: true);
            Directory.Delete(secondRoot, recursive: true);
        }
    }

    [Fact]
    public async Task FindDuplicatesAsync_ReportsInvalidRootsAndHonorsEntryLimit()
    {
        var rootPath = CreateTemporaryDirectory();
        try
        {
            WriteFile(rootPath, "one.bin", [1, 2]);
            WriteFile(rootPath, "two.bin", [1, 2]);
            WriteFile(rootPath, "three.bin", [1, 2]);
            var missingRoot = Path.Combine(rootPath, "missing");
            var service = CreateService(maximumEntries: 2);

            var result = await service.FindDuplicatesAsync([rootPath, missingRoot], null, CancellationToken.None);

            Assert.True(result.IsTruncated);
            Assert.True(result.IsPartial);
            Assert.Contains(result.Errors, issue => issue.Contains("missing", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(result.Errors, issue => issue.Contains("límite", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(2, result.ScannedFiles);
            Assert.Equal(1, result.DuplicateGroups);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task DeleteDuplicatesAsync_DeletesOnlyChosenCopyAfterRootSizeAndHashRevalidation()
    {
        var firstRoot = CreateTemporaryDirectory();
        var secondRoot = CreateTemporaryDirectory();
        try
        {
            var keepPath = WriteFile(firstRoot, "keep.bin", [5, 6, 7]);
            var deletePath = WriteFile(secondRoot, "delete.bin", [5, 6, 7]);
            var service = CreateService();
            var scan = await service.FindDuplicatesAsync([firstRoot, secondRoot], null, CancellationToken.None);
            var duplicate = Assert.Single(scan.Files, file => file.Path == deletePath);
            duplicate.Keep = false;

            var result = await service.DeleteDuplicatesAsync([duplicate], scan.RootPaths, CancellationToken.None);

            Assert.False(File.Exists(deletePath));
            Assert.True(File.Exists(keepPath));
            Assert.Equal(1, result.DeletedFiles);
            Assert.Equal(DuplicateFileStatus.Deleted, Assert.Single(result.Files).Status);
        }
        finally
        {
            Directory.Delete(firstRoot, recursive: true);
            Directory.Delete(secondRoot, recursive: true);
        }
    }

    [Fact]
    public async Task DeleteDuplicatesAsync_PreservesFileWhoseContentChangesAfterScan()
    {
        var firstRoot = CreateTemporaryDirectory();
        var secondRoot = CreateTemporaryDirectory();
        try
        {
            var keepPath = WriteFile(firstRoot, "keep.bin", [8, 8, 8, 8]);
            var deletePath = WriteFile(secondRoot, "candidate.bin", [8, 8, 8, 8]);
            var service = CreateService();
            var scan = await service.FindDuplicatesAsync([firstRoot, secondRoot], null, CancellationToken.None);
            var candidate = Assert.Single(scan.Files, file => file.Path == deletePath);
            candidate.Keep = false;
            File.WriteAllBytes(deletePath, [9, 9, 9, 9]);
            File.SetLastWriteTimeUtc(deletePath, DateTime.UtcNow.AddDays(-1));

            var result = await service.DeleteDuplicatesAsync([candidate], scan.RootPaths, CancellationToken.None);

            Assert.True(File.Exists(deletePath));
            Assert.True(File.Exists(keepPath));
            Assert.Equal(1, result.SkippedFiles);
            Assert.Contains("cambió", Assert.Single(result.Files).Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(firstRoot, recursive: true);
            Directory.Delete(secondRoot, recursive: true);
        }
    }

    [Fact]
    public async Task DeleteDuplicatesAsync_RejectsFileFromRootNoLongerSelected()
    {
        var firstRoot = CreateTemporaryDirectory();
        var secondRoot = CreateTemporaryDirectory();
        try
        {
            WriteFile(firstRoot, "one.bin", [2, 2, 2]);
            var unselectedCopy = WriteFile(secondRoot, "two.bin", [2, 2, 2]);
            var service = CreateService();
            var scan = await service.FindDuplicatesAsync([firstRoot, secondRoot], null, CancellationToken.None);
            var candidate = Assert.Single(scan.Files, file => file.Path == unselectedCopy);
            candidate.Keep = false;

            var result = await service.DeleteDuplicatesAsync([candidate], [firstRoot], CancellationToken.None);

            Assert.True(File.Exists(unselectedCopy));
            Assert.Equal(1, result.FailedFiles);
            Assert.Equal(DuplicateFileStatus.Failed, Assert.Single(result.Files).Status);
        }
        finally
        {
            Directory.Delete(firstRoot, recursive: true);
            Directory.Delete(secondRoot, recursive: true);
        }
    }

    [Fact]
    public async Task DeleteDuplicatesAsync_DoesNotDeleteWhenCancellationIsRequested()
    {
        var firstRoot = CreateTemporaryDirectory();
        var secondRoot = CreateTemporaryDirectory();
        try
        {
            WriteFile(firstRoot, "keep.bin", [3, 3]);
            var deletePath = WriteFile(secondRoot, "candidate.bin", [3, 3]);
            var service = CreateService();
            var scan = await service.FindDuplicatesAsync([firstRoot, secondRoot], null, CancellationToken.None);
            var candidate = Assert.Single(scan.Files, file => file.Path == deletePath);
            candidate.Keep = false;
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();

            var result = await service.DeleteDuplicatesAsync([candidate], scan.RootPaths, cancellation.Token);

            Assert.True(File.Exists(deletePath));
            Assert.Equal(1, result.CancelledFiles);
        }
        finally
        {
            Directory.Delete(firstRoot, recursive: true);
            Directory.Delete(secondRoot, recursive: true);
        }
    }

    [Fact]
    public async Task DuplicateFilesViewModel_RequiresConfirmationAndDeletesOnlyUnkeptCopy()
    {
        var firstRoot = CreateTemporaryDirectory();
        var secondRoot = CreateTemporaryDirectory();
        try
        {
            var keepPath = WriteFile(firstRoot, "keep.bin", [1, 4, 9]);
            var deletePath = WriteFile(secondRoot, "delete.bin", [1, 4, 9]);
            var dialog = new TestDialogService { ConfirmationResult = false };
            var viewModel = new DuplicateFilesViewModel(CreateService(), dialog, new TestLogService());
            viewModel.RootPaths.Clear();
            viewModel.RootPaths.Add(firstRoot);
            viewModel.RootPaths.Add(secondRoot);

            await viewModel.ScanAsync();
            var selected = Assert.Single(viewModel.DuplicateFiles, file => file.Path == deletePath);
            selected.Keep = false;
            await viewModel.DeleteNotKeptAsync();

            Assert.True(File.Exists(deletePath));
            Assert.True(File.Exists(keepPath));
            Assert.Equal(1, dialog.ConfirmationCount);

            dialog.ConfirmationResult = true;
            await viewModel.DeleteNotKeptAsync();

            Assert.False(File.Exists(deletePath));
            Assert.True(File.Exists(keepPath));
            Assert.Equal(DuplicateFileStatus.Deleted, selected.Status);
            Assert.Equal(2, dialog.ConfirmationCount);
        }
        finally
        {
            Directory.Delete(firstRoot, recursive: true);
            Directory.Delete(secondRoot, recursive: true);
        }
    }

    private static DuplicateFileService CreateService(int maximumEntries = DuplicateFileService.DefaultMaximumEntries) =>
        new(new TestLogService(), maximumEntries);

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"WpcSutilBox.Duplicates.{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static string WriteFile(string directory, string name, byte[] content)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, content);
        return path;
    }

    private sealed class TestLogService : ILogService
    {
        public void Info(string message) { }
        public void Warn(string message) { }
        public void Error(string message, Exception? ex = null) { }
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
}