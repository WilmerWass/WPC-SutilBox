using System;
using System.Threading;
using System.Threading.Tasks;
using Wpc_SutilBox.Core;
using Wpc_SutilBox.ViewModels;
using Xunit;

namespace Wpc_SutilBox.Tests;

public sealed class NetworkDiagnosticsTests
{
    [Fact]
    public async Task CancelCommand_StopsTheNetworkTestBeforeStartingTheNextProbe()
    {
        var service = new BlockingNetworkTestService();
        var viewModel = new NetworkTestViewModel(service, new TestLogService());

        Task run = viewModel.RunNetworkTestAsync();
        Assert.True(viewModel.IsBusy);

        viewModel.CancelCommand.Execute(null);
        await run.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("Prueba cancelada.", viewModel.StatusMessage);
        Assert.False(viewModel.IsBusy);
        Assert.Equal(1, service.PingCalls);
        Assert.Equal(0, service.DnsCalls);
        Assert.Equal(0, service.DownloadCalls);
        Assert.Equal(0, service.UploadCalls);
    }

    [Fact]
    public async Task NetworkService_PropagatesPreCancelledTokensBeforeExternalRequests()
    {
        var service = new NetworkTestService(new TestLogService());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.PingAsync("127.0.0.1", cancellationToken: cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.ResolveDnsAsync("example.com", cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.MeasureDownloadSpeedAsync(cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.MeasureUploadSpeedAsync(cancellation.Token));
    }

    private sealed class BlockingNetworkTestService : INetworkTestService
    {
        public int PingCalls { get; private set; }
        public int DnsCalls { get; private set; }
        public int DownloadCalls { get; private set; }
        public int UploadCalls { get; private set; }

        public async Task<double?> PingAsync(string host, int timeoutMs = 1000, CancellationToken cancellationToken = default)
        {
            PingCalls++;
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return null;
        }

        public Task<(string Server, double Ms)> ResolveDnsAsync(string domain = "www.google.com", CancellationToken cancellationToken = default)
        {
            DnsCalls++;
            return Task.FromResult(("127.0.0.1", 1d));
        }

        public Task<double?> MeasureDownloadSpeedAsync(CancellationToken cancellationToken = default)
        {
            DownloadCalls++;
            return Task.FromResult<double?>(null);
        }

        public Task<double?> MeasureUploadSpeedAsync(CancellationToken cancellationToken = default)
        {
            UploadCalls++;
            return Task.FromResult<double?>(null);
        }

        public Task<NetworkTestResult> RunNetworkTestAsync(string target = "8.8.8.8", CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class TestLogService : ILogService
    {
        public void Info(string message) { }
        public void Warn(string message) { }
        public void Error(string message, Exception? ex = null) { }
    }
}
