using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Wpc_SutilBox.Core;
using Wpc_SutilBox.Models;
using Wpc_SutilBox.ViewModels;
using Xunit;

namespace Wpc_SutilBox.Tests;

public sealed class StorageRefactorTests
{
    [Fact]
    public async Task DiskMapService_LoadsOnlyImmediateChildrenAndCalculatesSubfolderSizesLazily()
    {
        var root = CreateTempDir();
        try
        {
            var subA = Directory.CreateDirectory(Path.Combine(root, "SubA")).FullName;
            var nested = Directory.CreateDirectory(Path.Combine(subA, "Nested")).FullName;
            var subB = Directory.CreateDirectory(Path.Combine(root, "SubB")).FullName;

            File.WriteAllBytes(Path.Combine(root, "loose.log"), new byte[128]);
            File.WriteAllBytes(Path.Combine(subA, "a.bin"), new byte[1024]);
            File.WriteAllBytes(Path.Combine(nested, "deep.bin"), new byte[2048]);
            File.WriteAllBytes(Path.Combine(subB, "b.bin"), new byte[512]);

            var service = new DiskMapService(new SafeFileOperationsService(), new TestLogService());
            var snapshot = await service.LoadDirectoryAsync(root);

            Assert.Equal(2, snapshot.Folders.Count);
            var loose = Assert.Single(snapshot.Files);
            Assert.Equal("loose.log", loose.Name);
            Assert.Equal(128, loose.SizeBytes);

            await service.ComputeFolderSizesAsync(snapshot.Folders, null, null);

            var folderA = Assert.Single(snapshot.Folders, f => f.Name == "SubA");
            var folderB = Assert.Single(snapshot.Folders, f => f.Name == "SubB");
            Assert.Equal(3072, folderA.SizeBytes);
            Assert.Equal(2, folderA.FileCount);
            Assert.Equal(1, folderA.SubfolderCount);
            Assert.False(folderA.IsSizing);
            Assert.Equal(512, folderB.SizeBytes);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public Task StorageViewModel_SynchronizesAddressBarBidirectionallyOnNavigation() =>
        RunOnStaThread(async () =>
    {
        var root = CreateTempDir();
        try
        {
            var child = Directory.CreateDirectory(Path.Combine(root, "Docs")).FullName;
            File.WriteAllBytes(Path.Combine(child, "report.pdf"), new byte[64]);

            var vm = new StorageViewModel(new TestStorageScanService(), new TestDiskHealthService(), new TestLogService());
            vm.AddressBarText = root;
            await vm.NavigateToAddressAsync();

            Assert.Equal(Path.GetFullPath(root), vm.ActivePath);
            Assert.Equal(Path.GetFullPath(root), vm.AddressBarText);
            var docsFolder = Assert.Single(vm.AllFolders);

            Assert.True(((AsyncRelayCommand)vm.EnterFolderCommand).CanExecute(docsFolder));
            await vm.LoadDirectoryAsync(docsFolder.FullPath, pushHistory: true);

            Assert.Equal(Path.GetFullPath(child), vm.ActivePath);
            Assert.Equal(Path.GetFullPath(child), vm.AddressBarText);
            Assert.True(vm.CanGoBack);
            Assert.True(vm.CanGoUp);
            Assert.True(vm.LooseFiles.Count == 1, vm.StatusMessage);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    });

    [Fact]
    public Task SpaceTreemapPanel_KeepsSmallFoldersVisibleBesideLargeFolder() =>
        RunOnStaThread(() =>
        {
            const double panelWidth = 800;
            const double panelHeight = 600;
            var panel = new SpaceTreemapPanel();

            for (int index = 0; index < 19; index++)
            {
                var folder = new DiskFolderEntry(
                    $"Folder {index}",
                    $@"C:\Folder{index}",
                    DateTime.UtcNow,
                    isProtected: false,
                    isSystem: false,
                    isReparsePoint: false)
                {
                    SizeBytes = index == 0 ? 1_000_000_000_000 : 1_000_000
                };
                panel.Children.Add(new System.Windows.Controls.Button { DataContext = folder });
            }

            panel.Measure(new System.Windows.Size(panelWidth, panelHeight));
            panel.Arrange(new System.Windows.Rect(0, 0, panelWidth, panelHeight));

            var smallFolderButtons = panel.Children
                .Cast<System.Windows.Controls.Button>()
                .Skip(1);

            Assert.All(smallFolderButtons, button =>
            {
                Assert.True(button.RenderSize.Width >= 35, $"Small folder width was {button.RenderSize.Width}.");
                Assert.True(button.RenderSize.Height >= 35, $"Small folder height was {button.RenderSize.Height}.");
            });

            return Task.CompletedTask;
        });

    [Fact]
    public Task PeripheralDiagnosticsViewModel_GroupsSupportedTestsWithoutRepeatingDeviceRows() =>
        RunOnStaThread(async () =>
        {
            var vm = new PeripheralDiagnosticsViewModel(
                new TestPeripheralDiagnosticService(
                [
                    new PeripheralDiagnostic { Category = "Audio", Name = "Auriculares Bluetooth", Status = "Correcto" },
                    new PeripheralDiagnostic { Category = "Audio", Name = "Altavoz USB", Status = "Error de dispositivo (código 43)" },
                    new PeripheralDiagnostic { Category = "Teclado", Name = "Teclado USB", Status = "Correcto" },
                    new PeripheralDiagnostic { Category = "USB", Name = "Controlador de concentrador", Status = "Correcto" },
                    new PeripheralDiagnostic { Category = "Otros", Name = "Adaptador desconocido", Status = "Error de dispositivo (código 10)" }
                ]),
                new TestLogService());

            await vm.RefreshAsync();

            Assert.Equal(2, vm.AvailableTestCount);
            Assert.Equal(2, vm.TestTargets.Count);
            Assert.Single(vm.TestTargets, target => target.Category == "Audio");
            Assert.Equal(2, vm.InformationalDeviceCount);
            Assert.Equal(2, vm.ProblemCount);
        });

    [Fact]
    public Task PeripheralDiagnosticsViewModel_RemembersKeyboardKeysAndProvidesWindowsSettings() =>
        RunOnStaThread(async () =>
        {
            var vm = new PeripheralDiagnosticsViewModel(
                new TestPeripheralDiagnosticService(
                [
                    new PeripheralDiagnostic { Category = "Teclado", Name = "Teclado USB", Status = "Correcto" },
                    new PeripheralDiagnostic { Category = "Mouse", Name = "Mouse USB", Status = "Correcto" }
                ]),
                new TestLogService());

            await vm.RefreshAsync();
            vm.TestCategoryCommand.Execute("Teclado");
            vm.RecordKey("A");
            vm.RecordKey("Return");

            Assert.True(Assert.Single(vm.KeyboardRows.SelectMany(row => row), key => key.Key == "A").IsObserved);
            Assert.True(Assert.Single(vm.KeyboardRows.SelectMany(row => row), key => key.Key == "Return").IsObserved);
            Assert.Contains("A", vm.ObservedKeys);
            Assert.Equal("ms-settings:typing", Assert.Single(vm.TestTargets, target => target.Category == "Teclado").SettingsUri);
            Assert.Equal("ms-settings:mousetouchpad", Assert.Single(vm.TestTargets, target => target.Category == "Mouse").SettingsUri);
            Assert.Equal("ms-settings:troubleshoot", Assert.Single(vm.TestTargets, target => target.Category == "Mouse").TroubleshooterUri);
        });

    [Fact]
    public Task DriversViewModel_LoadsAndFiltersNonTestableDeviceInventory() =>
        RunOnStaThread(async () =>
        {
            var vm = new DriversViewModel(
                new TestDriverService(),
                new TestPeripheralDiagnosticService(
                [
                    new PeripheralDiagnostic { Category = "Audio", Name = "Salida predeterminada", Status = "Correcto" },
                    new PeripheralDiagnostic { Category = "USB", Name = "Controlador de concentrador", Status = "Correcto" },
                    new PeripheralDiagnostic { Category = "Otros", Name = "Adaptador desconocido", Status = "Error de dispositivo (código 10)" }
                ]),
                new TestLogService());

            await vm.LoadDriversAsync();

            Assert.Equal(2, vm.InformationalDeviceCount);
            Assert.Equal(2, vm.FilteredInformationalDeviceCount);

            vm.OnlyInformationalProblems = true;
            Assert.Equal(1, vm.FilteredInformationalDeviceCount);

            vm.InformationalSearchText = "adaptador";
            Assert.Equal(1, vm.FilteredInformationalDeviceCount);

            vm.InformationalSearchText = "USB";
            Assert.Equal(0, vm.FilteredInformationalDeviceCount);
        });

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"C:\Windows")]
    [InlineData(@"C:\Windows\System32")]
    [InlineData(@"C:\Program Files")]
    public void SafeFileOperations_BlocksCriticalSystemDirectories(string criticalPath)
    {
        var safeOps = new SafeFileOperationsService();
        Assert.True(safeOps.IsCriticalSystemPath(criticalPath, out var reason));
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.False(safeOps.DeleteDirectory(criticalPath, sendToRecycleBin: true, out var deleteReason));
        Assert.False(string.IsNullOrWhiteSpace(deleteReason));
    }

    [Fact]
    public void SafeFileOperations_MovesFileSafelyAndBlocksSameDirectoryOrCollision()
    {
        var root = CreateTempDir();
        try
        {
            var srcDir = Directory.CreateDirectory(Path.Combine(root, "Src")).FullName;
            var dstDir = Directory.CreateDirectory(Path.Combine(root, "Dst")).FullName;
            var srcFile = Path.Combine(srcDir, "sample.txt");
            File.WriteAllText(srcFile, "hello");

            var safeOps = new SafeFileOperationsService();
            Assert.False(safeOps.MoveFile(srcFile, srcDir, out _, out _));

            Assert.True(safeOps.MoveFile(srcFile, dstDir, out var movedPath, out _));
            Assert.False(File.Exists(srcFile));
            Assert.True(File.Exists(movedPath));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CleanupWorkspaceService_FiltersDownloadsByAgeAndLeavesCandidatesUnchecked()
    {
        var downloadsDir = CreateTempDir();
        try
        {
            var recentFile = Path.Combine(downloadsDir, "recent.zip");
            var oldFile = Path.Combine(downloadsDir, "old_installer.exe");
            File.WriteAllBytes(recentFile, new byte[10]);
            File.WriteAllBytes(oldFile, new byte[2048]);
            File.SetLastWriteTimeUtc(recentFile, DateTime.UtcNow.AddHours(-2));
            File.SetLastWriteTimeUtc(oldFile, DateTime.UtcNow.AddDays(-45));

            var service = new CleanupWorkspaceService(new SafeFileOperationsService(), new TestLogService());
            var preview = await service.PreviewDownloadsCleanupAsync(DownloadsAgeFilter.OneMonth, downloadsDir);

            var match = Assert.Single(preview.Candidates);
            Assert.Equal(oldFile, match.Path);
            Assert.False(match.IsSelected);
            Assert.Equal(2048, match.SizeBytes);
            Assert.True(File.Exists(oldFile));
            Assert.True(File.Exists(recentFile));
        }
        finally
        {
            Directory.Delete(downloadsDir, recursive: true);
        }
    }

    [Fact]
    public async Task CleanupWorkspaceService_ExpertOrphanDetectorRespectsWhitelistAndRecentFolders()
    {
        var localApp = CreateTempDir();
        var roamingApp = CreateTempDir();
        var programData = CreateTempDir();
        try
        {
            // Whitelisted runtime folder (WebView2), old timestamp -> MUST NOT be flagged
            var webViewDir = Directory.CreateDirectory(Path.Combine(localApp, "WebView2")).FullName;
            File.WriteAllBytes(Path.Combine(webViewDir, "runtime.dat"), new byte[100]);
            Directory.SetLastWriteTimeUtc(webViewDir, DateTime.UtcNow.AddDays(-120));

            // Recent unknown folder -> MUST NOT be flagged
            var recentAppDir = Directory.CreateDirectory(Path.Combine(localApp, "ZzzActivePortableApp")).FullName;
            File.WriteAllBytes(Path.Combine(recentAppDir, "state.dat"), new byte[100]);
            Directory.SetLastWriteTimeUtc(recentAppDir, DateTime.UtcNow.AddDays(-2));

            // Old unassociated orphan folder -> flagged unchecked
            var orphanDir = Directory.CreateDirectory(Path.Combine(roamingApp, "QzxvJqkxVbny")).FullName;
            File.WriteAllBytes(Path.Combine(orphanDir, "cache.bin"), new byte[512]);
            Directory.SetLastWriteTimeUtc(orphanDir, DateTime.UtcNow.AddDays(-180));

            var service = new CleanupWorkspaceService(
                new SafeFileOperationsService(),
                new TestLogService(),
                localApp,
                roamingApp,
                programData);

            var preview = await service.PreviewExpertCleanupAsync(new ExpertCleanupSelection { IncludeOrphanFolders = true });

            var orphan = Assert.Single(preview.Candidates);
            Assert.Equal(orphanDir, orphan.Path);
            Assert.True(orphan.IsDirectory);
            Assert.False(orphan.IsSelected);
        }
        finally
        {
            Directory.Delete(localApp, recursive: true);
            Directory.Delete(roamingApp, recursive: true);
            Directory.Delete(programData, recursive: true);
        }
    }

    [Fact]
    public async Task DuplicateFileService_UsesPartialHashForLargeFilesAndAppliesRetentionRules()
    {
        var root = CreateTempDir();
        try
        {
            // Two 32 KB files with identical head/tail but different middle -> filtered after SHA-256,
            // and two 32 KB files with different tail -> eliminated in Stage 2 (Partial Hash) without full SHA-256!
            var payloadA = new byte[32 * 1024];
            var payloadB = new byte[32 * 1024];
            Array.Fill(payloadA, (byte)0x11);
            Array.Copy(payloadA, payloadB, payloadA.Length);
            payloadB[^1] = 0x99; // Tail differs -> eliminated at partial hash!

            var dup1 = Path.Combine(root, "older.dat");
            var dup2 = Path.Combine(root, "newer.dat");
            var nonDupTail = Path.Combine(root, "different_tail.dat");

            File.WriteAllBytes(dup1, payloadA);
            File.WriteAllBytes(dup2, payloadA);
            File.WriteAllBytes(nonDupTail, payloadB);

            File.SetLastWriteTimeUtc(dup1, DateTime.UtcNow.AddDays(-10));
            File.SetLastWriteTimeUtc(dup2, DateTime.UtcNow.AddDays(-1));

            var service = new DuplicateFileService(new TestLogService());
            var scan = await service.FindDuplicatesAsync([root], null, CancellationToken.None);

            Assert.Equal(3, scan.PartialHashedFiles);
            Assert.Equal(2, scan.HashedFiles); // Only the 2 matching partial hashes proceeded to full SHA-256!
            Assert.Equal(1, scan.DuplicateGroups);

            var vm = new DuplicateFilesViewModel(service, new TestDialogService(), new TestLogService());
            vm.RootPaths.Clear();
            vm.RootPaths.Add(root);
            await vm.ScanAsync();

            vm.RetentionRule = DuplicateRetentionRule.KeepNewest;
            Assert.True(vm.DuplicateFiles.Single(f => f.Path == dup2).Keep);
            Assert.False(vm.DuplicateFiles.Single(f => f.Path == dup1).Keep);
            Assert.Equal(payloadA.Length, vm.RecoverableBytes);

            vm.RetentionRule = DuplicateRetentionRule.KeepOldest;
            Assert.True(vm.DuplicateFiles.Single(f => f.Path == dup1).Keep);
            Assert.False(vm.DuplicateFiles.Single(f => f.Path == dup2).Keep);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string CreateTempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), $"WpcSutilBox.Refactor.{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static async Task RunOnStaThread(Func<Task> action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));

            try
            {
                var operation = action();
                _ = operation.ContinueWith(task =>
                {
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                    if (task.IsCanceled)
                        completion.TrySetCanceled();
                    else if (task.IsFaulted)
                        completion.TrySetException(task.Exception!.InnerExceptions);
                    else
                        completion.TrySetResult();
                }, TaskScheduler.Default);
                Dispatcher.Run();
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task.ConfigureAwait(false);
        thread.Join();
    }

    private sealed class TestLogService : ILogService
    {
        public void Info(string message) { }
        public void Warn(string message) { }
        public void Error(string message, Exception? ex = null) { }
    }

    private sealed class TestStorageScanService : IStorageScanService
    {
        public System.Collections.Generic.IReadOnlyList<StorageVolumeInfo> GetVolumes() => Array.Empty<StorageVolumeInfo>();
        public Task<StorageSnapshot> ScanAsync(string rootPath, IProgress<StorageScanProgress>? progress = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Full scan should not be invoked during lazy navigation.");
    }

    private sealed class TestDiskHealthService : IDiskHealthService
    {
        public Task<System.Collections.Generic.IEnumerable<DiskHealthInfo>> GetDiskHealthAsync() =>
            Task.FromResult<System.Collections.Generic.IEnumerable<DiskHealthInfo>>(Array.Empty<DiskHealthInfo>());
    }

    private sealed class TestPeripheralDiagnosticService(
        System.Collections.Generic.IReadOnlyList<PeripheralDiagnostic> devices) : IPeripheralDiagnosticService
    {
        public Task<System.Collections.Generic.IReadOnlyList<PeripheralDiagnostic>> GetDevicesAsync() =>
            Task.FromResult(devices);

        public Task<System.Collections.Generic.IReadOnlyList<UsbStorageDiagnostic>> GetUsbStorageDevicesAsync() =>
            Task.FromResult<System.Collections.Generic.IReadOnlyList<UsbStorageDiagnostic>>(Array.Empty<UsbStorageDiagnostic>());
    }

    private sealed class TestDriverService : IDriverService
    {
        public Task<(bool Success, string Message)> ExportDriversAsync(
            string destinationPath,
            IProgress<(int, string)> progress,
            CancellationToken cancellationToken) =>
            Task.FromResult((true, string.Empty));

        public Task<System.Collections.Generic.List<DriverInfo>> GetDriversWithProblemsAsync() =>
            Task.FromResult(new System.Collections.Generic.List<DriverInfo>());
    }

    private sealed class TestDialogService : IDialogService
    {
        public Task ShowMessage(string message, string title) => Task.CompletedTask;
        public Task<bool> ShowConfirmation(string message, string title) => Task.FromResult(false);
    }
}
