using System;
using System.IO;
using System.Linq;
using System.Management;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Wpc_SutilBox.Core
{
    public sealed class HardwareInventory
    {
        public string CpuName { get; set; } = "No disponible";
        public string CpuDetail { get; set; } = "No disponible";
        public string RamInstalled { get; set; } = "No disponible";
        public string RamTypeSpeed { get; set; } = "No disponible";
        public string RamSlots { get; set; } = "No disponible";
        public string GpuName { get; set; } = "No disponible";
        public string GpuDriverVersion { get; set; } = "No disponible";
        public string Screen { get; set; } = "No disponible";
        public string Board { get; set; } = "No disponible";
        public string Bios { get; set; } = "No disponible";
        public string MachineModel { get; set; } = string.Empty;
        public string FormFactor { get; set; } = "Equipo";
        public string FirmwareDetail { get; set; } = "x64";
        public string StorageSummary { get; set; } = "No disponible";
    }

    public interface IHardwareInventoryService
    {
        Task<HardwareInventory> GetAsync();
    }

    public sealed class HardwareInventoryService : IHardwareInventoryService
    {
        public Task<HardwareInventory> GetAsync() => Task.Run(() =>
        {
            var inv = new HardwareInventory();
            Try(() =>
            {
                using var searcher = new ManagementObjectSearcher("SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed FROM Win32_Processor");
                foreach (var cpu in searcher.Get().Cast<ManagementObject>())
                {
                    inv.CpuName = cpu["Name"]?.ToString()?.Trim() ?? inv.CpuName;
                    inv.CpuDetail = $"{cpu["NumberOfCores"]} núcleos · {cpu["NumberOfLogicalProcessors"]} hilos · hasta {Convert.ToDouble(cpu["MaxClockSpeed"] ?? 0) / 1000.0:0.0} GHz";
                    break;
                }
            });

            Try(() =>
            {
                long total = 0;
                var speeds = new System.Collections.Generic.List<long>();
                var slotsUsed = 0;
                using var searcher = new ManagementObjectSearcher("SELECT Capacity, Speed, SMBIOSMemoryType FROM Win32_PhysicalMemory");
                foreach (var mem in searcher.Get().Cast<ManagementObject>())
                {
                    if (long.TryParse(mem["Capacity"]?.ToString(), out var cap)) total += cap;
                    if (long.TryParse(mem["Speed"]?.ToString(), out var speed)) speeds.Add(speed);
                    slotsUsed++;
                    if (inv.RamTypeSpeed == "No disponible")
                        inv.RamTypeSpeed = $"{MemoryType(mem["SMBIOSMemoryType"])}" + (speeds.Count > 0 ? $" · {speeds[0]} MT/s" : string.Empty);
                }
                if (total > 0)
                    inv.RamInstalled = $"{total / (1024.0 * 1024.0 * 1024.0):0.#} GB";
                var totalSlots = slotsUsed;
                Try(() =>
                {
                    using var array = new ManagementObjectSearcher("SELECT MemoryDevices FROM Win32_PhysicalMemoryArray");
                    foreach (var item in array.Get().Cast<ManagementObject>())
                    {
                        if (int.TryParse(item["MemoryDevices"]?.ToString(), out var devices)) totalSlots = devices;
                        break;
                    }
                });
                if (slotsUsed > 0) inv.RamSlots = $"{slotsUsed} de {totalSlots} ranuras utilizadas";
            });

            Try(() =>
            {
                using var searcher = new ManagementObjectSearcher("SELECT Name, DriverVersion, CurrentHorizontalResolution, CurrentVerticalResolution, CurrentRefreshRate FROM Win32_VideoController");
                foreach (var gpu in searcher.Get().Cast<ManagementObject>())
                {
                    var name = gpu["Name"]?.ToString()?.Trim();
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    if (inv.GpuName == "No disponible") inv.GpuName = name;
                    inv.GpuDriverVersion = gpu["DriverVersion"]?.ToString() ?? inv.GpuDriverVersion;
                    if (inv.Screen == "No disponible" && gpu["CurrentHorizontalResolution"] != null)
                    {
                        var hz = gpu["CurrentRefreshRate"]?.ToString();
                        inv.Screen = $"{gpu["CurrentHorizontalResolution"]} × {gpu["CurrentVerticalResolution"]}" + (string.IsNullOrWhiteSpace(hz) ? string.Empty : $" · {hz} Hz");
                    }
                    break;
                }
            });

            Try(() =>
            {
                using var board = new ManagementObjectSearcher("SELECT Manufacturer, Product FROM Win32_BaseBoard");
                foreach (var item in board.Get().Cast<ManagementObject>())
                {
                    inv.Board = Mssm(item["Manufacturer"]?.ToString(), item["Product"]?.ToString());
                    break;
                }
            });

            Try(() =>
            {
                using var bios = new ManagementObjectSearcher("SELECT Manufacturer, SMBIOSBIOSVersion FROM Win32_BIOS");
                foreach (var item in bios.Get().Cast<ManagementObject>())
                {
                    var version = item["SMBIOSBIOSVersion"]?.ToString();
                    inv.Bios = string.IsNullOrWhiteSpace(version) ? "No disponible" : version;
                    break;
                }
            });

            Try(() =>
            {
                using var system = new ManagementObjectSearcher("SELECT Manufacturer, Model FROM Win32_ComputerSystem");
                foreach (var item in system.Get().Cast<ManagementObject>())
                {
                    inv.MachineModel = Mssm(item["Manufacturer"]?.ToString(), item["Model"]?.ToString());
                    break;
                }
            });

            Try(() =>
            {
                using var enclosure = new ManagementObjectSearcher("SELECT ChassisTypes FROM Win32_SystemEnclosure");
                foreach (var item in enclosure.Get().Cast<ManagementObject>())
                {
                    if (item["ChassisTypes"] is ushort[] types && types.Length > 0)
                    {
                        var t = types[0];
                        inv.FormFactor = t is 8 or 9 or 10 or 11 or 12 or 14 or 18 or 21 or 30 or 31 or 32 ? "Portátil" : t is 3 or 4 or 5 or 6 or 7 or 13 or 15 or 16 or 17 or 23 or 35 ? "Escritorio" : "Equipo";
                        break;
                    }
                }
            });

            var firmware = new System.Collections.Generic.List<string> { Environment.Is64BitProcess ? "x64" : "x86" };
            Try(() =>
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State");
                var value = key?.GetValue("UEFISecureBootEnabled");
                if (value != null)
                {
                    var enabled = Convert.ToInt32(value) == 1;
                    firmware.Add("UEFI");
                    firmware.Add(enabled ? "Secure Boot Activado" : "Secure Boot Desactivado");
                }
            });
            Try(() =>
            {
                using var searcher = new ManagementObjectSearcher(@"root\CIMV2\Security\MicrosoftTpm", "SELECT IsEnabled_InitialValue FROM Win32_Tpm");
                foreach (var item in searcher.Get())
                {
                    firmware.Add(Convert.ToBoolean(item["IsEnabled_InitialValue"]) ? "TPM activado" : "TPM desactivado");
                    break;
                }
            });
            inv.FirmwareDetail = string.Join(" · ", firmware);

            Try(() =>
            {
                inv.StorageSummary = string.Join(" + ", DriveInfo.GetDrives()
                    .Where(d => d.IsReady && d.DriveType == DriveType.Fixed)
                    .Select(d => $"{d.Name.TrimEnd('\\')} {d.TotalSize / (1024.0 * 1024.0 * 1024.0):0} GB"));
                if (string.IsNullOrWhiteSpace(inv.StorageSummary)) inv.StorageSummary = "No disponible";
            });

            return inv;
        });

        private static string MemoryType(object? value)
        {
            if (!int.TryParse(value?.ToString(), out var code)) return "RAM";
            return code switch
            {
                20 => "DDR",
                21 => "DDR2",
                24 => "DDR3",
                26 => "DDR4",
                34 => "DDR5",
                _ => "RAM"
            };
        }

        private static string Mssm(string? a, string? b) =>
            string.IsNullOrWhiteSpace(a) ? (string.IsNullOrWhiteSpace(b) ? "No disponible" : b!) : string.IsNullOrWhiteSpace(b) ? a! : $"{a} {b}";

        private static void Try(Action action)
        {
            try { action(); } catch { }
        }
    }
}
