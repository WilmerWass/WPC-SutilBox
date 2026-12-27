using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Wpc_SutilBox.Core;
using Wpc_SutilBox.Models;
using Wpc_SutilBox.ViewModels;
using Xunit;

namespace Wpc_SutilBox.Tests;

public class NavigationAndSecurityTests
{
    [Theory]
    [InlineData(AppSection.ProgramasInstalar, AppSection.ProgramasActualizar)]
    [InlineData(AppSection.Bloatware, AppSection.Desinstalador)]
    [InlineData(AppSection.Red, AppSection.TestRed)]
    [InlineData(AppSection.Hardware, AppSection.RevisarPC)]
    [InlineData(AppSection.Escala, AppSection.Configuracion)]
    [InlineData(AppSection.VerificarUSB, AppSection.Periféricos)]
    [InlineData(AppSection.ArchivosDuplicados, AppSection.SaludDiscos)]
    [InlineData(AppSection.Limpieza, AppSection.SaludDiscos)]
    [InlineData(AppSection.MapaEspacio, AppSection.SaludDiscos)]
    [InlineData(AppSection.Almacenamiento, AppSection.SaludDiscos)]
    [InlineData(AppSection.Dashboard, AppSection.Dashboard)]
    [InlineData(AppSection.ZonaGamer, AppSection.ZonaGamer)]
    [InlineData(AppSection.SaludDiscos, AppSection.SaludDiscos)]
    public void AppSectionRoutes_Canonicalize_ResolvesCorrectly(AppSection input, AppSection expected)
    {
        var result = AppSectionRoutes.Canonicalize(input);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(AppSection.SaludDiscos, 0)]
    [InlineData(AppSection.Almacenamiento, 0)]
    [InlineData(AppSection.MapaEspacio, 0)]
    [InlineData(AppSection.Limpieza, 1)]
    [InlineData(AppSection.ArchivosDuplicados, 1)]
    public void AppSectionRoutes_MapsStorageAliasesToInternalTabs(AppSection section, int expectedTabIndex)
    {
        Assert.Equal(expectedTabIndex, AppSectionRoutes.GetStorageTabIndex(section));
    }

    [Theory]
    [InlineData(AppSection.Periféricos, 0)]
    [InlineData(AppSection.VerificarUSB, 1)]
    [InlineData(AppSection.TestRed, 2)]
    public void AppSectionRoutes_MapsConnectionAliasesToInternalTabs(AppSection section, int expectedTabIndex)
    {
        Assert.Equal(expectedTabIndex, AppSectionRoutes.GetConnectionsTabIndex(section));
    }

    [Theory]
    [InlineData("SaludDiscos", 0)]
    [InlineData("Almacenamiento", 0)]
    [InlineData("MapaEspacio", 0)]
    [InlineData("Limpieza", 1)]
    [InlineData("ArchivosDuplicados", 1)]
    public async Task MainViewModel_NavigatesStorageAliasesToInternalTabs(string route, int expectedTabIndex)
    {
        var viewModel = new MainViewModel();
        var navigated = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(viewModel.CurrentSection)
                && viewModel.CurrentSection == AppSection.SaludDiscos)
            {
                navigated.TrySetResult(true);
            }
        };

        viewModel.NavigateCommand.Execute(route);

        await navigated.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(AppSection.SaludDiscos, viewModel.CurrentSection);
        Assert.Equal(expectedTabIndex, viewModel.DiskHealthTabIndex);
    }

    [Fact]
    public async Task MainViewModel_NavigatesVerificarUsbToConnectionsUsbTab()
    {
        var viewModel = new MainViewModel();
        var navigated = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(viewModel.CurrentSection)
                && viewModel.CurrentSection == AppSection.Periféricos)
            {
                navigated.TrySetResult(true);
            }
        };

        viewModel.NavigateCommand.Execute(nameof(AppSection.VerificarUSB));

        await navigated.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(AppSection.Periféricos, viewModel.CurrentSection);
        Assert.Equal(1, viewModel.ConnectionsTabIndex);
    }

    [Fact]
    public async Task SwitchingStorageTabs_LoadsLazilyWithoutFullScanAndPreservesActivePath()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"WpcSutilBox.LazyNav.{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var scanner = new TestStorageScanService();
            var storageViewModel = new StorageViewModel(scanner, new TestDiskHealthService(), new TestLogService());
            await storageViewModel.LoadDirectoryAsync(tempRoot, pushHistory: false);

            Assert.Equal(0, scanner.ScanCount);
            Assert.Equal(Path.GetFullPath(tempRoot), storageViewModel.ActivePath);
            Assert.Equal(storageViewModel.ActivePath, storageViewModel.AddressBarText);

            var mainViewModel = new MainViewModel(storageViewModel: storageViewModel);
            var tabSelected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var sectionSelected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            mainViewModel.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(mainViewModel.DiskHealthTabIndex)
                    && mainViewModel.DiskHealthTabIndex == 1)
                    tabSelected.TrySetResult(true);
                if (args.PropertyName == nameof(mainViewModel.CurrentSection)
                    && mainViewModel.CurrentSection == AppSection.SaludDiscos)
                    sectionSelected.TrySetResult(true);
            };

            mainViewModel.NavigateCommand.Execute(nameof(AppSection.Limpieza));
            await Task.WhenAll(tabSelected.Task, sectionSelected.Task).WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(1, mainViewModel.DiskHealthTabIndex);
            Assert.Equal(0, scanner.ScanCount);
            Assert.Equal(Path.GetFullPath(tempRoot), storageViewModel.ActivePath);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public async Task ProcessManagerService_ProtectsCriticalPids(int pid)
    {
        var log = new TestLogService();
        var mgr = new ProcessManagerService(log);
        bool result = await mgr.KillProcessAsync(pid);
        Assert.False(result);
        Assert.Contains(log.Messages, m => m.Contains($"Blocked attempt to terminate protected PID {pid}"));
    }

    [Fact]
    public async Task ProcessManagerService_ProtectsCriticalProcessesByName()
    {
        var log = new TestLogService();
        var mgr = new ProcessManagerService(log);

        var explorer = System.Diagnostics.Process.GetProcessesByName("explorer");
        if (explorer.Length > 0)
        {
            int explorerPid = explorer[0].Id;
            bool killed = await mgr.KillProcessAsync(explorerPid);
            Assert.False(killed);
            Assert.Contains(log.Messages, m => m.Contains("Blocked attempt to terminate protected process explorer"));
        }
    }

    [Fact]
    public void ProcessInfoDto_DisablesActionsForSystemAndCurrentProcess()
    {
        Assert.False(new ProcessInfoDto { Pid = 4 }.CanKill);
        Assert.False(new ProcessInfoDto { Pid = Environment.ProcessId }.CanKill);
        Assert.False(new ProcessInfoDto { Pid = 100, IsCritical = true }.CanKill);
        Assert.True(new ProcessInfoDto { Pid = 100 }.CanKill);
    }

    [Fact]
    public async Task MainViewModel_ProcessSearchFiltersByNameAndPidImmediately()
    {
        var service = new TestProcessManagerService(new[]
        {
            new ProcessInfoDto { Pid = 42, Name = "explorer", WorkingSetMb = 100 },
            new ProcessInfoDto { Pid = 77, Name = "browser", WorkingSetMb = 200 },
            new ProcessInfoDto { Pid = 99, Name = "notepad", WorkingSetMb = 50 }
        });
        var viewModel = new MainViewModel(processManagerService: service);
        var refreshed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.Processes.CollectionChanged += (_, _) => refreshed.TrySetResult(true);

        viewModel.RefreshProcessesCommand.Execute(null);
        await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(3, viewModel.Processes.Count);
        viewModel.ProcessSearchText = "explorer";
        Assert.Equal("explorer", Assert.Single(viewModel.Processes).Name);
        viewModel.ProcessSearchText = "77";
        Assert.Equal(77, Assert.Single(viewModel.Processes).Pid);
        viewModel.ProcessSearchText = string.Empty;
        Assert.Equal(3, viewModel.Processes.Count);
    }

    [Fact]
    public async Task MainViewModel_RequiresConfirmationBeforeChangingProcessPriority()
    {
        var process = new ProcessInfoDto { Pid = 100, Name = "test-app", Priority = ProcessPriorityClass.Normal };
        var processService = new TestProcessManagerService(new[] { process });
        var dialogService = new TestDialogService(confirmed: false);
        var viewModel = new MainViewModel(processManagerService: processService, dialogService: dialogService);

        viewModel.SetProcessPriorityHighCommand.Execute(process);

        await dialogService.ConfirmationRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(processService.PriorityChanges);
        Assert.Contains("test-app", dialogService.LastMessage);
        Assert.Contains("alta", dialogService.LastMessage);
    }

    [Fact]
    public async Task MainViewModel_AppliesPriorityOnlyAfterConfirmation()
    {
        var process = new ProcessInfoDto { Pid = 100, Name = "test-app", Priority = ProcessPriorityClass.Normal };
        var processService = new TestProcessManagerService(new[] { process });
        var dialogService = new TestDialogService(confirmed: true);
        var viewModel = new MainViewModel(processManagerService: processService, dialogService: dialogService);

        viewModel.SetProcessPriorityHighCommand.Execute(process);

        await dialogService.ConfirmationRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal((100, ProcessPriorityClass.High), Assert.Single(processService.PriorityChanges));
    }

    [Fact]
    public async Task MainViewModel_ConvertsNetworkAndDiskRatesToDisplayedUnits()
    {
        var monitoring = new TestMonitoringService(systemUsage: new SystemUsage
        {
            NetBytesReceivedPerSec = 1_000_000,
            DiskReadsPerSec = 2 * 1024 * 1024,
            DiskWritesPerSec = 512 * 1024
        });
        var viewModel = new MainViewModel(monitoringService: monitoring);

        await viewModel.UpdateSystemUsageAsync();

        Assert.Equal(8, viewModel.NetRecvMbps, precision: 3);
        Assert.Equal(2, viewModel.DiskReadMiBPerSec, precision: 3);
        Assert.Equal(0.5, viewModel.DiskWriteMiBPerSec, precision: 3);
    }

    [Fact]
    public void AppSettings_ZonaGamerEsParteDeRendimientoPorDefecto()
    {
        var settings = AppSettings.Default();

        Assert.False(settings.ShowZoneGamerSeparately);
    }

    [Fact]
    public void DashboardViewModel_HealthScore_ReturnsSinDatos_WhenNoData()
    {
        var monitoring = new TestMonitoringService();
        var temp = new TestTempService();
        var battery = new TestBatteryService();
        var disk = new TestDiskHealthService();
        var sec = new TestSecurityService();
        var sys = new TestSystemInfoService();
        var startup = new TestStartupService();
        var storage = new TestStorageScanService();
        var scan = new TestSystemScanService();

        var vm = new DashboardViewModel(monitoring, temp, battery, disk, sec, sys, startup, storage, scan);

        Assert.Null(vm.HealthScore);
        Assert.Equal("Sin datos", vm.HealthScoreDisplay);
    }

    [Fact]
    public async Task DashboardViewModel_UsesSystemVolumeAndDoesNotAssumeDiskHealth()
    {
        string systemDrive = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
        const long totalBytes = 4L * 1024 * 1024 * 1024;
        var storage = new TestStorageScanService(new[]
        {
            new StorageVolumeInfo(systemDrive, "System", "NTFS", totalBytes, totalBytes / 4)
        });
        var vm = new DashboardViewModel(
            new TestMonitoringService(),
            new TestTempService(),
            new TestBatteryService(),
            new TestDiskHealthService(),
            new TestSecurityService(),
            new TestSystemInfoService(),
            new TestStartupService(),
            storage,
            new TestSystemScanService());

        await vm.RefreshAllAsync();

        Assert.NotNull(vm.SystemVolume);
        Assert.Equal(systemDrive, vm.SystemVolume!.Name);
        Assert.Equal(75, vm.SystemVolume.UsedPercentage);
        Assert.Equal("No disponible", vm.DiskHealthSummary);
    }

    [Fact]
    public async Task DashboardViewModel_AddsActionableWarningForElevatedRam()
    {
        var vm = new DashboardViewModel(
            new TestMonitoringService(ramUsage: 75),
            new TestTempService(),
            new TestBatteryService(),
            new TestDiskHealthService(),
            new TestSecurityService(),
            new TestSystemInfoService(),
            new TestStartupService(),
            new TestStorageScanService(),
            new TestSystemScanService());

        await vm.RefreshAllAsync();

        var alert = Assert.Single(vm.Alerts);
        Assert.Equal("Uso de RAM elevado", alert.Title);
        Assert.Equal("Rendimiento", alert.NavigateTo);
        Assert.Equal("Atención recomendada (1 hallazgos con evidencia)", vm.AttentionHeading);
        Assert.True(vm.HasAlerts);
    }

    [Fact]
    public void SmartScannerViewModel_StartCommandAcceptsNullAndDoesNotShowFakeScore()
    {
        var vm = new SmartScannerViewModel(new TestSystemScanService());

        Assert.True(vm.StartScanCommand.CanExecute(null));
        Assert.False(vm.ExportReportCommand.CanExecute(null));
        Assert.Null(vm.HealthScore);
        Assert.Equal("—", vm.HealthScoreDisplay);
        Assert.False(vm.HasHealthScore);
    }

    [Fact]
    public async Task GameLibraryService_DeduplicatesAndVerifiesManifests()
    {
        var service = new GameLibraryService();
        var games = await service.DetectInstalledGamesAsync(CancellationToken.None);

        Assert.NotNull(games);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in games)
        {
            Assert.True(paths.Add(g.InstallPath), $"Duplicate game install path: {g.InstallPath}");
            Assert.False(string.IsNullOrWhiteSpace(g.Name));
            Assert.False(string.IsNullOrWhiteSpace(g.Platform));
            Assert.True(Directory.Exists(g.InstallPath), $"Game path must exist: {g.InstallPath}");
        }
    }

    [Fact]
    public async Task PcReviewViewModel_LeavesCpuTemperatureUnavailableWhenSensorHasNoReading()
    {
        var vm = new PcReviewViewModel(
            new TestSystemInfoService(),
            new TestDiskHealthService(),
            new TestDriverService(),
            new TestMonitoringService(),
            new TestTempService());

        await vm.LoadDataAsync();

        Assert.Null(vm.CpuTempC);
    }

    #region Mock Services for Testing
    private class TestLogService : ILogService
    {
        public List<string> Messages { get; } = new();
        public void Info(string message) => Messages.Add($"INFO: {message}");
        public void Warn(string message) => Messages.Add($"WARN: {message}");
        public void Error(string message, Exception? ex = null) => Messages.Add($"ERROR: {message} | {ex?.Message}");
    }

    private class TestMonitoringService : IMonitoringService
    {
        private readonly double _ramUsage;
        private readonly SystemUsage _systemUsage;

        public TestMonitoringService(double ramUsage = 40, SystemUsage? systemUsage = null)
        {
            _ramUsage = ramUsage;
            _systemUsage = systemUsage ?? new SystemUsage { CpuUsage = 15, RamUsage = ramUsage, DiskUsage = 50 };
        }

        public Task StartAsync() => Task.CompletedTask;
        public Task StopAsync() => Task.CompletedTask;
        public Task<SystemUsage> GetSystemUsageAsync() => Task.FromResult(_systemUsage);
        public Task<GlobalUsageSnapshot> GetGlobalUsageAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new GlobalUsageSnapshot { CpuUsage = 15.0, RamUsage = _ramUsage });
        public TimeSpan GetIdleTime() => TimeSpan.Zero;
        public void Dispose() { }
    }

    private class TestTempService : ITemperatureMonitorService
    {
        public Task<double?> GetCpuTemperatureCAsync() => Task.FromResult<double?>(null);
    }

    private class TestBatteryService : IBatteryService
    {
        public Task<BatteryInfo> GetBatteryStatusAsync() => Task.FromResult(new BatteryInfo());
    }

    private class TestDiskHealthService : IDiskHealthService
    {
        public Task<IEnumerable<DiskHealthInfo>> GetDiskHealthAsync() =>
            Task.FromResult<IEnumerable<DiskHealthInfo>>(Array.Empty<DiskHealthInfo>());
    }

    private class TestSecurityService : ISecurityService
    {
        public Task<SecurityStatus> GetSecurityStatusAsync() => Task.FromResult(new SecurityStatus());
        public Task<bool> IsRealTimeProtectionEnabledAsync() => Task.FromResult(true);
        public Task<bool> IsFirewallEnabledAsync() => Task.FromResult(true);
    }

    private class TestSystemInfoService : ISystemInfoService
    {
        public Task<SystemInfo> GetSystemInfoAsync() => Task.FromResult(new SystemInfo());
    }

    private class TestStartupService : IStartupService
    {
        public Task<IEnumerable<StartupItem>> GetStartupItemsAsync() =>
            Task.FromResult<IEnumerable<StartupItem>>(Array.Empty<StartupItem>());
        public Task<bool> EnableStartupItemAsync(StartupItem item) => Task.FromResult(true);
        public Task<bool> DisableStartupItemAsync(StartupItem item) => Task.FromResult(true);
    }

    private class TestStorageScanService : IStorageScanService
    {
        private readonly IReadOnlyList<StorageVolumeInfo> _volumes;
        public int ScanCount { get; private set; }

        public TestStorageScanService(IReadOnlyList<StorageVolumeInfo>? volumes = null) =>
            _volumes = volumes ?? Array.Empty<StorageVolumeInfo>();

        public IReadOnlyList<StorageVolumeInfo> GetVolumes() => _volumes;
        public Task<StorageSnapshot> ScanAsync(string rootPath, IProgress<StorageScanProgress>? progress = null, CancellationToken cancellationToken = default)
        {
            ScanCount++;
            var root = new StorageSnapshotNode(rootPath, true, 0, null);
            return Task.FromResult(new StorageSnapshot(rootPath, root, Array.Empty<StorageScanError>(), 0, 1, 0,
                false, false, 1, StorageScanService.DefaultMaximumEntries));
        }
    }

    private class TestSystemScanService : ISystemScanService
    {
        public Task<ScanResult> RunFullScanAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ScanResult());
    }

    private class TestDriverService : IDriverService
    {
        public Task<(bool Success, string Message)> ExportDriversAsync(
            string destinationPath,
            IProgress<(int, string)> progress,
            CancellationToken cancellationToken) =>
            Task.FromResult((true, string.Empty));

        public Task<List<DriverInfo>> GetDriversWithProblemsAsync() =>
            Task.FromResult(new List<DriverInfo>());
    }

    private sealed class TestProcessManagerService : IProcessManagerService
    {
        private readonly IEnumerable<ProcessInfoDto> _processes;
        public List<(int Pid, ProcessPriorityClass Priority)> PriorityChanges { get; } = new();

        public TestProcessManagerService(IEnumerable<ProcessInfoDto> processes) => _processes = processes;

        public Task<IEnumerable<ProcessInfoDto>> GetProcessesAsync() => Task.FromResult(_processes);
        public Task<bool> SetPriorityAsync(int pid, ProcessPriorityClass priority)
        {
            PriorityChanges.Add((pid, priority));
            return Task.FromResult(true);
        }
        public Task<bool> KillProcessAsync(int pid) => Task.FromResult(false);
        public Task<bool> SuspendProcessAsync(int pid) => Task.FromResult(false);
        public Task<bool> ResumeProcessAsync(int pid) => Task.FromResult(false);
        public Task<ProcessImpactStats> ComputeImpactAsync() => Task.FromResult(new ProcessImpactStats());
        public Task<int> ReduceBackgroundProcessesAsync(ProcessPriorityClass targetPriority) => Task.FromResult(0);
        public Task OptimizeRamAsync() => Task.CompletedTask;
    }

    private sealed class TestDialogService : IDialogService
    {
        private readonly bool _confirmed;
        public TaskCompletionSource<bool> ConfirmationRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string LastMessage { get; private set; } = string.Empty;

        public TestDialogService(bool confirmed) => _confirmed = confirmed;
        public Task ShowMessage(string message, string title) => Task.CompletedTask;
        public Task<bool> ShowConfirmation(string message, string title)
        {
            LastMessage = message;
            ConfirmationRequested.TrySetResult(true);
            return Task.FromResult(_confirmed);
        }
    }
    #endregion
}
