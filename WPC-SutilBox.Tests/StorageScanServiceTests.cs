using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Wpc_SutilBox.Core;
using Wpc_SutilBox.Models;
using Xunit;

namespace Wpc_SutilBox.Tests;

public sealed class StorageScanServiceTests
{
    [Fact]
    public async Task ScanAsync_BuildsHierarchyAndAggregatesDirectorySizes()
    {
        var rootPath = CreateTemporaryDirectory();
        try
        {
            var folderPath = Directory.CreateDirectory(Path.Combine(rootPath, "Folder")).FullName;
            var nestedPath = Directory.CreateDirectory(Path.Combine(folderPath, "Nested")).FullName;
            File.WriteAllBytes(Path.Combine(rootPath, "small.bin"), new byte[1]);
            File.WriteAllBytes(Path.Combine(folderPath, "medium.bin"), new byte[7]);
            File.WriteAllBytes(Path.Combine(nestedPath, "large.bin"), new byte[3]);

            var snapshot = await CreateService().ScanAsync(rootPath);

            Assert.Equal(3, snapshot.FilesScanned);
            Assert.Equal(3, snapshot.DirectoriesScanned);
            Assert.Equal(11, snapshot.TotalFileBytes);
            Assert.Equal(snapshot.TotalFileBytes, snapshot.Root.SizeBytes);
            Assert.False(snapshot.IsPartial);

            var folder = Assert.Single(snapshot.Root.Children, node => node.Name == "Folder");
            Assert.Equal(10, folder.SizeBytes);
            var nested = Assert.Single(folder.Children, node => node.Name == "Nested");
            Assert.Equal(3, nested.SizeBytes);
            Assert.Equal("large.bin", Assert.Single(nested.Children).Name);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_ReportsTruncatedSnapshotAtConfiguredEntryLimit()
    {
        var rootPath = CreateTemporaryDirectory();
        try
        {
            for (var index = 0; index < 5; index++)
                File.WriteAllBytes(Path.Combine(rootPath, $"file-{index}.bin"), new byte[index + 1]);

            var snapshot = await CreateService(maximumEntries: 3).ScanAsync(rootPath);

            Assert.True(snapshot.IsTruncated);
            Assert.True(snapshot.IsPartial);
            Assert.Equal(3, snapshot.MaximumEntries);
            Assert.Equal(3, snapshot.EntriesScanned);
            Assert.Equal(2, snapshot.FilesScanned);
            Assert.Contains(snapshot.Errors, error => error.Message.Contains("límite", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(snapshot.TotalFileBytes, snapshot.Root.SizeBytes);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task ScanAsync_StopsPromptlyAndMarksResultWhenCancelledFromProgress()
    {
        var rootPath = CreateTemporaryDirectory();
        using var cancellation = new CancellationTokenSource();
        try
        {
            for (var index = 0; index < 20; index++)
                File.WriteAllBytes(Path.Combine(rootPath, $"file-{index}.bin"), new byte[1]);

            var progress = new CallbackProgress<StorageScanProgress>(value =>
            {
                if (value.FilesScanned > 0)
                    cancellation.Cancel();
            });
            var snapshot = await CreateService().ScanAsync(rootPath, progress, cancellation.Token);

            Assert.True(snapshot.IsCancelled);
            Assert.True(snapshot.IsPartial);
            Assert.Equal(1, snapshot.FilesScanned);
            Assert.Equal(1, snapshot.Root.SizeBytes);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    private static StorageScanService CreateService(int maximumEntries = StorageScanService.DefaultMaximumEntries) =>
        new(new TestLogService(), maximumEntries);

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"WpcSutilBox.StorageScan.{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class CallbackProgress<T>(Action<T> callback) : IProgress<T>
    {
        public void Report(T value) => callback(value);
    }

    private sealed class TestLogService : ILogService
    {
        public void Info(string message) { }
        public void Warn(string message) { }
        public void Error(string message, Exception? ex = null) { }
    }
}