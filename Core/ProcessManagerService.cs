using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using Wpc_SutilBox.Models;

namespace Wpc_SutilBox.Core
{
    public class ProcessManagerService : IProcessManagerService
    {
        private readonly Dictionary<int, (DateTime observedAt, TimeSpan processorTime)> _cpuSamples = new();
        private static readonly HashSet<string> ProtectedProcesses = new(StringComparer.OrdinalIgnoreCase)
        {
            "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon", "services",
            "lsass", "svchost", "explorer", "dwm", "fontdrvhost", "sihost", "taskhostw",
            "RuntimeBroker", "audiodg", "spoolsv", "WmiPrvSE"
        };
        [DllImport("psapi.dll")]
        static extern bool EmptyWorkingSet(IntPtr hProcess);
        [DllImport("ntdll.dll")]
        static extern int NtSuspendProcess(IntPtr processHandle);
        [DllImport("ntdll.dll")]
        static extern int NtResumeProcess(IntPtr processHandle);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);

        private readonly ILogService _log;

        public ProcessManagerService(ILogService log)
        {
            _log = log;
        }

        public async Task<IEnumerable<ProcessInfoDto>> GetProcessesAsync()
        {
            return await Task.Run(() =>
            {
                var list = new List<ProcessInfoDto>();
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        var info = new ProcessInfoDto
                        {
                            Pid = p.Id,
                            Name = p.ProcessName,
                            Priority = p.PriorityClass,
                            WorkingSetMb = p.WorkingSet64 / (1024.0 * 1024.0),
                            StartTime = SafeStartTime(p),
                            IsForeground = !string.IsNullOrEmpty(p.MainWindowTitle) || p.MainWindowHandle != IntPtr.Zero,
                            IsCritical = ProtectedProcesses.Contains(p.ProcessName) ||
                                         p.Id <= 4 ||
                                         p.Id == Environment.ProcessId
                        };
                        try
                        {
                            var modulePath = p.MainModule?.FileName;
                            if (!string.IsNullOrWhiteSpace(modulePath))
                            {
                                info.Path = modulePath;
                                var version = FileVersionInfo.GetVersionInfo(modulePath);
                                info.Description = version.FileDescription?.Trim() ?? string.Empty;
                                info.Publisher = version.CompanyName?.Trim() ?? string.Empty;
                            }
                        }
                        catch { }
                        try
                        {
                            var now = DateTime.UtcNow;
                            var processorTime = p.TotalProcessorTime;
                            if (_cpuSamples.TryGetValue(p.Id, out var previous))
                            {
                                var elapsed = (now - previous.observedAt).TotalMilliseconds;
                                var cpuDelta = (processorTime - previous.processorTime).TotalMilliseconds;
                                if (elapsed > 0)
                                    info.CpuUsagePercent = Math.Clamp(
                                        cpuDelta / elapsed / Environment.ProcessorCount * 100.0,
                                        0,
                                        100);
                            }
                            _cpuSamples[p.Id] = (now, processorTime);
                        }
                        catch { }
                        list.Add(info);
                    }
                    catch { }
                }
                var liveIds = list.Select(x => x.Pid).ToHashSet();
                foreach (var staleId in _cpuSamples.Keys.Where(id => !liveIds.Contains(id)).ToList())
                    _cpuSamples.Remove(staleId);

                return list.OrderByDescending(x => x.CpuUsagePercent)
                    .ThenByDescending(x => x.WorkingSetMb);
            });
        }

        public async Task<bool> SetPriorityAsync(int pid, ProcessPriorityClass priority)
        {
            return await Task.Run(() =>
            {
                try
                {
                    using var p = Process.GetProcessById(pid);
                    p.PriorityClass = priority;
                    _log.Info($"Priority changed for {p.ProcessName}({pid}) to {priority}");
                    return true;
                }
                catch (Exception ex)
                {
                    _log.Error($"Error changing priority for pid {pid}", ex);
                    return false;
                }
            });
        }

        public async Task<bool> KillProcessAsync(int pid)
        {
            return await Task.Run(() =>
            {
                try
                {
                    if (pid <= 4 || pid == Environment.ProcessId)
                    {
                        _log.Warn($"Blocked attempt to terminate protected PID {pid}");
                        return false;
                    }
                    using var p = Process.GetProcessById(pid);
                    if (ProtectedProcesses.Contains(p.ProcessName))
                    {
                        _log.Warn($"Blocked attempt to terminate protected process {p.ProcessName}({pid})");
                        return false;
                    }
                    p.Kill(entireProcessTree: false);
                    _log.Warn($"Process killed {p.ProcessName}({pid})");
                    return true;
                }
                catch (Exception ex)
                {
                    _log.Error($"Error killing pid {pid}", ex);
                    return false;
                }
            });
        }

        public Task<bool> SuspendProcessAsync(int pid) => ToggleSuspendAsync(pid, suspend: true);

        public Task<bool> ResumeProcessAsync(int pid) => ToggleSuspendAsync(pid, suspend: false);

        private async Task<bool> ToggleSuspendAsync(int pid, bool suspend)
        {
            return await Task.Run(() =>
            {
                const uint ProcessSuspendResume = 0x0800;
                try
                {
                    if (pid <= 4 || pid == Environment.ProcessId)
                    {
                        _log.Warn($"Blocked attempt to suspend protected PID {pid}");
                        return false;
                    }
                    using var process = Process.GetProcessById(pid);
                    if (ProtectedProcesses.Contains(process.ProcessName))
                    {
                        _log.Warn($"Blocked attempt to suspend protected process {process.ProcessName}({pid})");
                        return false;
                    }
                    var handle = OpenProcess(ProcessSuspendResume, false, pid);
                    if (handle == IntPtr.Zero) return false;
                    try
                    {
                        var status = suspend ? NtSuspendProcess(handle) : NtResumeProcess(handle);
                        if (status != 0)
                        {
                            _log.Error($"{(suspend ? "Suspend" : "Resume")} failed for pid {pid} with NTSTATUS 0x{status:X8}");
                            return false;
                        }
                        _log.Info($"{(suspend ? "Suspended" : "Resumed")} process {process.ProcessName}({pid})");
                        return true;
                    }
                    finally
                    {
                        CloseHandle(handle);
                    }
                }
                catch (Exception ex)
                {
                    _log.Error($"Error {(suspend ? "suspending" : "resuming")} pid {pid}", ex);
                    return false;
                }
            });
        }

        public async Task<ProcessImpactStats> ComputeImpactAsync()
        {
            return await Task.Run(() =>
            {
                double totalMb = 0;
                int count = 0;
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        totalMb += p.WorkingSet64 / (1024.0 * 1024.0);
                        count++;
                    }
                    catch { }
                }
                return new ProcessImpactStats
                {
                    ProcessCount = count,
                    TotalWorkingSetMb = totalMb
                };
            });
        }

        public async Task<int> ReduceBackgroundProcessesAsync(ProcessPriorityClass targetPriority)
        {
            return await Task.Run(() =>
            {
                int changed = 0;
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        if (IsBackgroundCandidate(p))
                        {
                            p.PriorityClass = targetPriority;
                            changed++;
                        }
                    }
                    catch { }
                }
                _log.Info($"Background reduction applied to {changed} processes");
                return changed;
            });
        }

        public async Task OptimizeRamAsync()
        {
            await Task.Run(() =>
            {
                int count = 0;
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        if (!p.HasExited)
                        {
                            EmptyWorkingSet(p.Handle);
                            count++;
                        }
                    }
                    catch { }
                }
                _log.Info($"RAM optimizada: {count} procesos procesados.");
            });
        }

        private static DateTime? SafeStartTime(Process p)
        {
            try { return p.StartTime; } catch { return null; }
        }

        private static bool IsBackgroundCandidate(Process p)
        {
            try
            {
                var name = p.ProcessName.ToLowerInvariant();
                if (name.Contains("system") || name.Contains("idle")) return false;
                if (p.SessionId != 1 && p.MainWindowHandle == IntPtr.Zero) return true;
                return false;
            }
            catch { return false; }
        }
    }
}
