using System;
using System.Diagnostics;

namespace Wpc_SutilBox.Models
{
    public class ProcessInfoDto
    {
        public int Pid { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;
        public ProcessPriorityClass Priority { get; set; }
        public double WorkingSetMb { get; set; }
        public DateTime? StartTime { get; set; }
        public bool IsForeground { get; set; }
        public double CpuUsagePercent { get; set; }
        public string Description { get; set; } = string.Empty;
        public string Publisher { get; set; } = string.Empty;
        public bool IsPaused { get; set; }
        public string DisplayDescription => string.IsNullOrWhiteSpace(Description) ? "—" : Description;
        public string DisplayPublisher => string.IsNullOrWhiteSpace(Publisher) ? "Editor no disponible" : Publisher;
        public string DisplayName => IsPaused ? Name + " (pausado)" : Name;
        public string RamDisplay => WorkingSetMb >= 1024
            ? $"{WorkingSetMb / 1024.0:0.0} GB"
            : $"{WorkingSetMb:0} MB";
        public string CpuDisplay => IsPaused ? "0%" : $"{CpuUsagePercent:0}%";
        public string PauseButtonText => IsPaused ? "Reanudar" : "Pausar";

        // Propiedad para marcar procesos protegidos/crÃ­ticos del sistema
        public bool IsCritical { get; set; }

        // Propiedades dinÃ¡micas para enlace con la UI
        public string ActionButtonText => CanKill ? "Finalizar…" : "Protegido";
        public bool CanKill => !IsCritical && Pid > 4 && Pid != Environment.ProcessId;
    }

    public class ProcessImpactStats
    {
        public int ProcessCount { get; set; }
        public double TotalWorkingSetMb { get; set; }
        public double TotalWorkingSetGb => TotalWorkingSetMb / 1024.0;
    }
}
