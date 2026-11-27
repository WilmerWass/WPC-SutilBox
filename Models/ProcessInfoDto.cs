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

