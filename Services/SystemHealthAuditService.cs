using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LibreHardwareMonitor.Hardware;

namespace ObsidianFan.Services;

public sealed class DiskHealthItem
{
    public string DeviceId { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string MediaType { get; set; } = "Desconocido";
    public string BusType { get; set; } = "Desconocido";
    public double SizeGb { get; set; }
    public string HealthStatusText { get; set; } = "Desconocido";
    public AuditSeverity Severity { get; set; } = AuditSeverity.NotEvaluated;

    public int? WearUsedPercent { get; set; }
    public int? RemainingLifePercent => WearUsedPercent.HasValue ? Math.Clamp(100 - WearUsedPercent.Value, 0, 100) : null;
    public double? TemperatureC { get; set; }
    public double? MaxTemperatureC { get; set; }
    public ulong? PowerOnHours { get; set; }
    public ulong? ReadErrorsUncorrected { get; set; }
    public ulong? WriteErrorsUncorrected { get; set; }
    public string FirmwareVersion { get; set; } = string.Empty;
}

public sealed class VolumeSpaceItem
{
    public string Name { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string FileSystem { get; set; } = string.Empty;
    public double TotalGb { get; set; }
    public double FreeGb { get; set; }
    public double UsedPercent => TotalGb > 0 ? Math.Clamp((TotalGb - FreeGb) / TotalGb * 100.0, 0, 100) : 0;
    public AuditSeverity Severity { get; set; } = AuditSeverity.Healthy;
}

public sealed class BatteryHealthInfo
{
    public bool HasBattery { get; set; }
    public string Name { get; set; } = string.Empty;
    public int? ChargePercent { get; set; }
    public uint? DesignedCapacityMwh { get; set; }
    public uint? FullChargedCapacityMwh { get; set; }
    public uint? CycleCount { get; set; }
    public double? HealthPercent { get; set; }
    public double? WearPercent => HealthPercent.HasValue ? Math.Clamp(100.0 - HealthPercent.Value, 0, 100) : null;
    public AuditSeverity Severity { get; set; } = AuditSeverity.NotEvaluated;
    public string VerdictTitle { get; set; } = "No aplica (PC de escritorio)";
    public string Summary { get; set; } = "Este equipo no reporta batería interna instalada.";
}

public sealed class StabilityAuditInfo
{
    public int WindowDays { get; set; } = 30;
    public int WheaHardwareErrors { get; set; }
    public int KernelPower41Count { get; set; }
    public int BsodBugCheckCount { get; set; }
    public int DiskIoErrors { get; set; }
    public bool EventLogAccessible { get; set; } = true;
    public AuditSeverity Severity { get; set; } = AuditSeverity.Healthy;
    public string VerdictTitle { get; set; } = "ESTABLE";
    public string Summary { get; set; } = string.Empty;
}

public sealed class MemoryAuditInfo
{
    public double TotalRamGb { get; set; }
    public double FreeRamGb { get; set; }
    public double UsedPercent => TotalRamGb > 0 ? Math.Clamp((TotalRamGb - FreeRamGb) / TotalRamGb * 100.0, 0, 100) : 0;
    public int ModuleCount { get; set; }
    public int? SpeedMhz { get; set; }
    public List<string> ModuleSummaries { get; set; } = new();
    public AuditSeverity Severity { get; set; } = AuditSeverity.Healthy;
}

public sealed class PowerProfileInfo
{
    public string ActivePlanName { get; set; } = "No disponible";
    public int? ProcThrottleMinAc { get; set; }
    public int? ProcThrottleMaxAc { get; set; }
    public int? ProcThrottleMinDc { get; set; }
    public int? ProcThrottleMaxDc { get; set; }
}

public sealed class VoltageRailReading
{
    public string Name { get; set; } = string.Empty;
    public double Volts { get; set; }
    public double? MinSpec { get; set; }
    public double? MaxSpec { get; set; }
    public bool OutOfSpec => (MinSpec.HasValue && Volts < MinSpec.Value) || (MaxSpec.HasValue && Volts > MaxSpec.Value);
}

public sealed class MotherboardAndPsuAuditInfo
{
    public string BoardManufacturer { get; set; } = string.Empty;
    public string BoardProduct { get; set; } = string.Empty;
    public string BiosVersion { get; set; } = string.Empty;
    public DateTime? BiosReleaseDate { get; set; }
    public double? BiosAgeYears => BiosReleaseDate.HasValue ? Math.Max(0, (DateTime.Now - BiosReleaseDate.Value).TotalDays / 365.25) : null;

    public int Whea17PcieBusErrors { get; set; }
    public double? VbatVolts { get; set; }
    public double? MaxBoardTempC { get; set; }
    public string MaxBoardTempSensorName { get; set; } = string.Empty;

    public List<VoltageRailReading> AtxRails { get; set; } = new();
    public bool SuperIoSensorsExposed { get; set; }

    // Laptop power/voltage telemetry (from WMI BatteryStatus when available)
    public double? BatteryVoltageV { get; set; }
    public int? BatteryChargeRateMw { get; set; }
    public int? BatteryDischargeRateMw { get; set; }
    public bool? PowerOnline { get; set; }
    public bool SuspectedPowerDropPattern { get; set; }

    public AuditSeverity BoardSeverity { get; set; } = AuditSeverity.Healthy;
    public string BoardVerdictTitle { get; set; } = "PLACA MADRE OK";
    public string BoardSummary { get; set; } = string.Empty;

    public AuditSeverity PsuSeverity { get; set; } = AuditSeverity.NotEvaluated;
    public string PsuVerdictTitle { get; set; } = "NO EXPUESTO POR BIOS";
    public string PsuSummary { get; set; } = string.Empty;
}

public sealed class SystemHealthAuditProgress
{
    public int PercentComplete { get; set; }
    public string PhaseTitle { get; set; } = string.Empty;
    public string DetailLine { get; set; } = string.Empty;
}

public sealed class SystemHealthAuditReport
{
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public string MachineModel { get; set; } = string.Empty;
    public string OsCaption { get; set; } = string.Empty;
    public string CpuName { get; set; } = string.Empty;
    public int CpuCores { get; set; }
    public int CpuLogicalProcessors { get; set; }
    public TimeSpan? SystemUptime { get; set; }

    public int OverallScore { get; set; } // 0..100

    public AuditSeverity StorageSeverity { get; set; } = AuditSeverity.NotEvaluated;
    public string StorageVerdictTitle { get; set; } = "NO EVALUABLE";
    public string StorageSummary { get; set; } = string.Empty;

    public List<DiskHealthItem> Disks { get; set; } = new();
    public List<VolumeSpaceItem> Volumes { get; set; } = new();
    public BatteryHealthInfo Battery { get; set; } = new();
    public StabilityAuditInfo Stability { get; set; } = new();
    public MemoryAuditInfo Memory { get; set; } = new();
    public PowerProfileInfo PowerProfile { get; set; } = new();
    public MotherboardAndPsuAuditInfo BoardAndPsu { get; set; } = new();
    public List<string> Recommendations { get; set; } = new();

    public string ToFormattedTextReport()
    {
        var sb = new StringBuilder();
        sb.AppendLine("======================================================================");
        sb.AppendLine("   OBSIDIANFAN PRO — AUDITORÍA INTEGRAL DE HARDWARE Y DISCOS (REAL)   ");
        sb.AppendLine("======================================================================");
        sb.AppendLine($"Fecha y hora:      {Timestamp:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Equipo:            {MachineModel}");
        sb.AppendLine($"Sistema operativo: {OsCaption}");
        sb.AppendLine($"Procesador:        {CpuName} ({CpuCores} núcleos / {CpuLogicalProcessors} hilos)");
        if (SystemUptime.HasValue)
            sb.AppendLine($"Tiempo encendido:  {(int)SystemUptime.Value.TotalHours} h {SystemUptime.Value.Minutes} min");
        sb.AppendLine($"PUNTAJE INTEGRAL:  {OverallScore} / 100");
        sb.AppendLine();

        sb.AppendLine("--- 1. SALUD DE DISCOS DUROS Y SSD / NVMe (SMART REAL) ---");
        sb.AppendLine($"Veredicto:         {StorageVerdictTitle}");
        sb.AppendLine($"Resumen:           {StorageSummary}");
        if (Disks.Count == 0)
        {
            sb.AppendLine("  • No se pudieron enumerar discos físicos en WMI Storage.");
        }
        else
        {
            foreach (var d in Disks)
            {
                string life = d.RemainingLifePercent.HasValue ? $"Vida restante: {d.RemainingLifePercent}% (Desgaste: {d.WearUsedPercent}%)" : "Desgaste SMART: No expuesto por controlador";
                string temp = d.TemperatureC.HasValue ? $"{d.TemperatureC:0} °C" : "N/D";
                string poh = d.PowerOnHours.HasValue ? $"{d.PowerOnHours:N0} h" : "N/D";
                string errs = (d.ReadErrorsUncorrected.HasValue || d.WriteErrorsUncorrected.HasValue)
                    ? $"Errores R/W: {d.ReadErrorsUncorrected ?? 0}/{d.WriteErrorsUncorrected ?? 0}"
                    : "Errores R/W: N/D";
                sb.AppendLine($"  • [{d.BusType} {d.MediaType}] {d.Model} ({d.SizeGb:0.0} GB)");
                sb.AppendLine($"      Estado: {d.HealthStatusText} | {life} | Temp: {temp} | Horas: {poh} | {errs}");
            }
        }
        if (Volumes.Count > 0)
        {
            sb.AppendLine("  Particiones locales:");
            foreach (var v in Volumes)
                sb.AppendLine($"    - {v.Name} ({v.Label}) [{v.FileSystem}]: {v.FreeGb:0.0} GB libres de {v.TotalGb:0.0} GB ({v.UsedPercent:0.0}% usado)");
        }
        sb.AppendLine();

        sb.AppendLine("--- 2. SALUD DE BATERÍA ---");
        sb.AppendLine($"Veredicto:         {Battery.VerdictTitle}");
        sb.AppendLine($"Detalle:           {Battery.Summary}");
        if (Battery.HasBattery)
        {
            if (Battery.DesignedCapacityMwh.HasValue && Battery.FullChargedCapacityMwh.HasValue)
                sb.AppendLine($"  • Capacidad diseño / actual: {Battery.DesignedCapacityMwh} mWh / {Battery.FullChargedCapacityMwh} mWh");
            if (Battery.HealthPercent.HasValue)
                sb.AppendLine($"  • Salud real: {Battery.HealthPercent:0.0}% (Desgaste: {Battery.WearPercent:0.0}%)");
            if (Battery.CycleCount.HasValue && Battery.CycleCount.Value > 0)
                sb.AppendLine($"  • Ciclos de carga: {Battery.CycleCount}");
        }
        sb.AppendLine();

        sb.AppendLine($"--- 3. ESTABILIDAD DE HARDWARE Y SISTEMA (ÚLTIMOS {Stability.WindowDays} DÍAS) ---");
        sb.AppendLine($"Veredicto:         {Stability.VerdictTitle}");
        sb.AppendLine($"Detalle:           {Stability.Summary}");
        sb.AppendLine($"  • Errores CPU/Hardware WHEA (18/19/47): {Stability.WheaHardwareErrors}");
        sb.AppendLine($"  • Reinicios bruscos Kernel-Power 41:    {Stability.KernelPower41Count}");
        sb.AppendLine($"  • Pantallazos azules (BugCheck 1001):   {Stability.BsodBugCheckCount}");
        sb.AppendLine($"  • Errores de E/S en disco (disk/nvme):  {Stability.DiskIoErrors}");
        sb.AppendLine();

        sb.AppendLine("--- 4. MEMORIA RAM Y PLAN DE ENERGÍA ---");
        sb.AppendLine($"  • RAM Total / Libre: {Memory.TotalRamGb:0.0} GB / {Memory.FreeRamGb:0.0} GB ({Memory.UsedPercent:0.0}% en uso)");
        if (Memory.ModuleSummaries.Count > 0)
            sb.AppendLine($"  • Módulos ({Memory.ModuleCount}): {string.Join(" + ", Memory.ModuleSummaries)}");
        sb.AppendLine($"  • Plan de energía:   {PowerProfile.ActivePlanName}");
        if (PowerProfile.ProcThrottleMinAc.HasValue || PowerProfile.ProcThrottleMaxAc.HasValue)
            sb.AppendLine($"  • CPU AC (Min/Max):  {PowerProfile.ProcThrottleMinAc?.ToString() ?? "N/D"}% / {PowerProfile.ProcThrottleMaxAc?.ToString() ?? "N/D"}%");
        if (PowerProfile.ProcThrottleMinDc.HasValue || PowerProfile.ProcThrottleMaxDc.HasValue)
            sb.AppendLine($"  • CPU Bat (Min/Max): {PowerProfile.ProcThrottleMinDc?.ToString() ?? "N/D"}% / {PowerProfile.ProcThrottleMaxDc?.ToString() ?? "N/D"}%");
        sb.AppendLine();

        sb.AppendLine("--- 5. PLACA MADRE, BIOS Y FUENTE DE ENERGÍA (ATX) ---");
        sb.AppendLine($"Placa Madre:       {BoardAndPsu.BoardManufacturer} {BoardAndPsu.BoardProduct}".Trim());
        string biosDateStr = BoardAndPsu.BiosReleaseDate.HasValue
            ? $"{BoardAndPsu.BiosReleaseDate.Value:yyyy-MM-dd} ({BoardAndPsu.BiosAgeYears:0.0} años)"
            : "N/D";
        sb.AppendLine($"BIOS / UEFI:       {BoardAndPsu.BiosVersion} — Fecha: {biosDateStr}");
        sb.AppendLine($"Estado Placa:      {BoardAndPsu.BoardVerdictTitle} — {BoardAndPsu.BoardSummary}");
        sb.AppendLine($"  • Errores bus PCIe WHEA-17 (30 d): {BoardAndPsu.Whea17PcieBusErrors}");
        if (BoardAndPsu.VbatVolts.HasValue)
            sb.AppendLine($"  • Pila CMOS (VBAT):                {BoardAndPsu.VbatVolts:0.00} V");
        if (BoardAndPsu.MaxBoardTempC.HasValue)
            sb.AppendLine($"  • Temp. máx. placa/VRM:            {BoardAndPsu.MaxBoardTempC:0.0} °C ({BoardAndPsu.MaxBoardTempSensorName})");
        sb.AppendLine($"Estado Fuente/PSU: {BoardAndPsu.PsuVerdictTitle} — {BoardAndPsu.PsuSummary}");
        if (BoardAndPsu.AtxRails.Count > 0)
        {
            foreach (var rail in BoardAndPsu.AtxRails)
            {
                string spec = (rail.MinSpec.HasValue && rail.MaxSpec.HasValue)
                    ? $" (norma ATX {rail.MinSpec:0.00}–{rail.MaxSpec:0.00} V)"
                    : "";
                string flag = rail.OutOfSpec ? " [FUERA DE RANGO]" : " [OK]";
                sb.AppendLine($"  • Riel {rail.Name}: {rail.Volts:0.000} V{spec}{flag}");
            }
        }
        if (BoardAndPsu.BatteryVoltageV.HasValue)
            sb.AppendLine($"  • Voltaje batería/DC: {BoardAndPsu.BatteryVoltageV:0.00} V");
        sb.AppendLine();

        sb.AppendLine("--- 6. RECOMENDACIONES TÉCNICAS ---");
        for (int i = 0; i < Recommendations.Count; i++)
            sb.AppendLine($"  {i + 1}. {Recommendations[i]}");

        return sb.ToString();
    }
}

/// <summary>
/// Performs a 100% real, read-only hardware and storage health audit using native Windows
/// WMI Storage (SMART/Reliability), Battery WMI, Windows Event Log, Memory and PowerCfg.
/// Zero simulated data: if a controller/BIOS does not expose a metric, it is reported honestly.
/// </summary>
public sealed class SystemHealthAuditService
{
    public Task<SystemHealthAuditReport> RunAuditAsync(
        IProgress<SystemHealthAuditProgress>? progress,
        CancellationToken ct)
    {
        return Task.Run(() => RunAuditInternal(progress, ct), ct);
    }

    private static SystemHealthAuditReport RunAuditInternal(
        IProgress<SystemHealthAuditProgress>? progress,
        CancellationToken ct)
    {
        var report = new SystemHealthAuditReport { Timestamp = DateTime.Now };

        // 1. System & CPU Identity
        ct.ThrowIfCancellationRequested();
        progress?.Report(new SystemHealthAuditProgress
        {
            PercentComplete = 12,
            PhaseTitle = "Paso 1/5: Identificando equipo, procesador y RAM...",
            DetailLine = "Consultando Win32_ComputerSystem, CPU y módulos de memoria..."
        });
        ReadSystemAndCpuInfo(report);
        report.Memory = ReadMemoryInfo();

        // 2. Physical Disks SMART & Partitions
        ct.ThrowIfCancellationRequested();
        progress?.Report(new SystemHealthAuditProgress
        {
            PercentComplete = 35,
            PhaseTitle = "Paso 2/5: Auditando discos duros / SSD NVMe (SMART real)...",
            DetailLine = "Leyendo desgaste, errores de medios, temperatura y espacio libre..."
        });
        report.Disks = ReadPhysicalDisksHealth();
        report.Volumes = ReadVolumeSpace();
        EvaluateStorageVerdict(report);

        // 3. Battery Health
        ct.ThrowIfCancellationRequested();
        progress?.Report(new SystemHealthAuditProgress
        {
            PercentComplete = 58,
            PhaseTitle = "Paso 3/5: Verificando salud real de batería...",
            DetailLine = "Comparando capacidad de diseño vs. carga máxima actual..."
        });
        report.Battery = ReadBatteryHealth();

        // 4. Event Log Hardware Stability (30 days)
        ct.ThrowIfCancellationRequested();
        progress?.Report(new SystemHealthAuditProgress
        {
            PercentComplete = 80,
            PhaseTitle = "Paso 4/5: Analizando estabilidad del sistema (últimos 30 días)...",
            DetailLine = "Revisando eventos WHEA-18, Kernel-Power 41, BSOD y errores de disco..."
        });
        report.Stability = ReadStabilityEvents(30);

        // 5. Motherboard, BIOS & PSU/ATX Voltages
        ct.ThrowIfCancellationRequested();
        progress?.Report(new SystemHealthAuditProgress
        {
            PercentComplete = 88,
            PhaseTitle = "Paso 5/6: Auditando Placa Madre, BIOS y voltajes de fuente (ATX)...",
            DetailLine = "Leyendo SMBIOS, pila CMOS (VBAT), errores PCIe WHEA-17 y rieles +12V/+5V/+3.3V..."
        });
        report.BoardAndPsu = ReadMotherboardAndPsu(report.Stability, report.Battery.HasBattery);

        // 6. Power Profile & Final Scoring
        ct.ThrowIfCancellationRequested();
        progress?.Report(new SystemHealthAuditProgress
        {
            PercentComplete = 96,
            PhaseTitle = "Paso 6/6: Revisando plan de energía y calculando diagnóstico...",
            DetailLine = "Evaluando PROCTHROTTLEMIN/MAX y generando recomendaciones..."
        });
        report.PowerProfile = ReadPowerProfile();
        ComputeOverallScoreAndRecommendations(report);

        progress?.Report(new SystemHealthAuditProgress
        {
            PercentComplete = 100,
            PhaseTitle = "Auditoría completada.",
            DetailLine = $"Puntaje integral de salud: {report.OverallScore}/100"
        });

        return report;
    }

    private static void ReadSystemAndCpuInfo(SystemHealthAuditReport report)
    {
        try
        {
            using var cs = new ManagementObjectSearcher("SELECT Manufacturer, Model FROM Win32_ComputerSystem");
            foreach (ManagementObject obj in cs.Get())
            {
                string mfg = obj["Manufacturer"]?.ToString()?.Trim() ?? "";
                string model = obj["Model"]?.ToString()?.Trim() ?? "";
                report.MachineModel = $"{mfg} {model}".Trim();
                break;
            }
        }
        catch { report.MachineModel = Environment.MachineName; }

        try
        {
            using var os = new ManagementObjectSearcher("SELECT Caption, Version, LastBootUpTime FROM Win32_OperatingSystem");
            foreach (ManagementObject obj in os.Get())
            {
                string caption = obj["Caption"]?.ToString()?.Trim() ?? "Windows";
                string ver = obj["Version"]?.ToString()?.Trim() ?? "";
                report.OsCaption = string.IsNullOrWhiteSpace(ver) ? caption : $"{caption} ({ver})";
                string? bootRaw = obj["LastBootUpTime"]?.ToString();
                if (!string.IsNullOrWhiteSpace(bootRaw))
                {
                    DateTime bootTime = ManagementDateTimeConverter.ToDateTime(bootRaw);
                    if (bootTime <= DateTime.Now)
                        report.SystemUptime = DateTime.Now - bootTime;
                }
                break;
            }
        }
        catch { report.OsCaption = Environment.OSVersion.ToString(); }

        try
        {
            using var cpu = new ManagementObjectSearcher("SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor");
            foreach (ManagementObject obj in cpu.Get())
            {
                report.CpuName = obj["Name"]?.ToString()?.Trim() ?? "Procesador";
                report.CpuCores = Convert.ToInt32(obj["NumberOfCores"] ?? 0);
                report.CpuLogicalProcessors = Convert.ToInt32(obj["NumberOfLogicalProcessors"] ?? Environment.ProcessorCount);
                break;
            }
        }
        catch
        {
            report.CpuName = "Procesador";
            report.CpuLogicalProcessors = Environment.ProcessorCount;
        }
    }

    private static MemoryAuditInfo ReadMemoryInfo()
    {
        var mem = new MemoryAuditInfo();
        try
        {
            using var os = new ManagementObjectSearcher("SELECT TotalVisibleMemorySize, FreePhysicalMemory FROM Win32_OperatingSystem");
            foreach (ManagementObject obj in os.Get())
            {
                double totalKb = Convert.ToDouble(obj["TotalVisibleMemorySize"] ?? 0);
                double freeKb = Convert.ToDouble(obj["FreePhysicalMemory"] ?? 0);
                mem.TotalRamGb = totalKb / (1024.0 * 1024.0);
                mem.FreeRamGb = freeKb / (1024.0 * 1024.0);
                break;
            }
        }
        catch { }

        try
        {
            using var dimms = new ManagementObjectSearcher("SELECT Capacity, ConfiguredClockSpeed, Speed, Manufacturer FROM Win32_PhysicalMemory");
            int? firstSpeed = null;
            foreach (ManagementObject obj in dimms.Get())
            {
                ulong capBytes = Convert.ToUInt64(obj["Capacity"] ?? 0UL);
                if (capBytes == 0) continue;
                double capGb = capBytes / (1024.0 * 1024.0 * 1024.0);
                int spd = Convert.ToInt32(obj["ConfiguredClockSpeed"] ?? obj["Speed"] ?? 0);
                if (spd > 0 && !firstSpeed.HasValue) firstSpeed = spd;
                string spdStr = spd > 0 ? $" @ {spd} MHz" : "";
                mem.ModuleSummaries.Add($"{capGb:0} GB{spdStr}");
                mem.ModuleCount++;
            }
            mem.SpeedMhz = firstSpeed;
        }
        catch { }

        if (mem.TotalRamGb > 0)
        {
            if (mem.UsedPercent >= 92) mem.Severity = AuditSeverity.Urgent;
            else if (mem.UsedPercent >= 82) mem.Severity = AuditSeverity.Preventive;
            else mem.Severity = AuditSeverity.Healthy;
        }

        return mem;
    }

    private static List<DiskHealthItem> ReadPhysicalDisksHealth()
    {
        var list = new List<DiskHealthItem>();

        // Fallback temperature map from StorageTempService (IOCTL_STORAGE_QUERY_PROPERTY)
        var ioctlTemps = new Dictionary<int, double>();
        try
        {
            var tempSvc = new StorageTempService();
            foreach (var r in tempSvc.ReadAllDrives(8))
            {
                if (r.TemperatureCelsius > 0 && r.TemperatureCelsius < 110)
                    ioctlTemps[r.DriveIndex] = r.TemperatureCelsius;
            }
        }
        catch { }

        // Read Reliability Counters from root\Microsoft\Windows\Storage
        var reliabilityByDeviceId = new Dictionary<string, (int? Wear, double? Temp, double? TempMax, ulong? Poh, ulong? ReadErr, ulong? WriteErr)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
            scope.Connect();

            try
            {
                using var relSearcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DeviceId, Wear, Temperature, TemperatureMax, PowerOnHours, ReadErrorsUncorrected, WriteErrorsUncorrected FROM MSFT_StorageReliabilityCounter"));
                foreach (ManagementObject rel in relSearcher.Get())
                {
                    string devId = rel["DeviceId"]?.ToString()?.Trim() ?? "";
                    if (string.IsNullOrEmpty(devId)) continue;

                    int? wear = rel["Wear"] != null ? Convert.ToInt32(rel["Wear"]) : null;
                    double? temp = rel["Temperature"] != null ? Convert.ToDouble(rel["Temperature"]) : null;
                    double? tempMax = rel["TemperatureMax"] != null ? Convert.ToDouble(rel["TemperatureMax"]) : null;
                    ulong? poh = rel["PowerOnHours"] != null ? Convert.ToUInt64(rel["PowerOnHours"]) : null;
                    ulong? rErr = rel["ReadErrorsUncorrected"] != null ? Convert.ToUInt64(rel["ReadErrorsUncorrected"]) : null;
                    ulong? wErr = rel["WriteErrorsUncorrected"] != null ? Convert.ToUInt64(rel["WriteErrorsUncorrected"]) : null;

                    if (temp.HasValue && (temp.Value <= 0 || temp.Value > 110)) temp = null;
                    if (tempMax.HasValue && (tempMax.Value <= 0 || tempMax.Value > 120)) tempMax = null;

                    reliabilityByDeviceId[devId] = (wear, temp, tempMax, poh, rErr, wErr);
                }
            }
            catch
            {
                // Requires Administrator elevation; continue cleanly with MSFT_PhysicalDisk + IOCTL temperature
            }

            using var diskSearcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DeviceId, FriendlyName, MediaType, BusType, HealthStatus, Size, FirmwareVersion FROM MSFT_PhysicalDisk"));
            foreach (ManagementObject disk in diskSearcher.Get())
            {
                string devId = disk["DeviceId"]?.ToString()?.Trim() ?? "";
                string model = disk["FriendlyName"]?.ToString()?.Trim() ?? $"Disco #{devId}";
                ushort mediaCode = Convert.ToUInt16(disk["MediaType"] ?? 0);
                ushort busCode = Convert.ToUInt16(disk["BusType"] ?? 0);
                ushort healthCode = Convert.ToUInt16(disk["HealthStatus"] ?? 5);
                ulong sizeBytes = Convert.ToUInt64(disk["Size"] ?? 0UL);
                string fw = disk["FirmwareVersion"]?.ToString()?.Trim() ?? "";

                var item = new DiskHealthItem
                {
                    DeviceId = devId,
                    Model = model,
                    MediaType = MapMediaType(mediaCode),
                    BusType = MapBusType(busCode),
                    SizeGb = sizeBytes / (1024.0 * 1024.0 * 1024.0),
                    FirmwareVersion = fw
                };

                if (reliabilityByDeviceId.TryGetValue(devId, out var rel))
                {
                    item.WearUsedPercent = rel.Wear;
                    item.TemperatureC = rel.Temp;
                    item.MaxTemperatureC = rel.TempMax;
                    item.PowerOnHours = rel.Poh;
                    item.ReadErrorsUncorrected = rel.ReadErr;
                    item.WriteErrorsUncorrected = rel.WriteErr;
                }

                if (!item.TemperatureC.HasValue && int.TryParse(devId, out int idx) && ioctlTemps.TryGetValue(idx, out double fallbackTemp))
                    item.TemperatureC = fallbackTemp;

                // Evaluate per-disk severity using real Windows HealthStatus + Wear + Errors + Temp
                bool hasIoErr = (item.ReadErrorsUncorrected ?? 0) > 0 || (item.WriteErrorsUncorrected ?? 0) > 0;
                if (healthCode == 2 || (item.WearUsedPercent.HasValue && item.WearUsedPercent.Value >= 90) || hasIoErr)
                {
                    item.Severity = AuditSeverity.Urgent;
                    item.HealthStatusText = healthCode == 2 ? "CRÍTICO (Fallo inminente)" : "CRÍTICO (Desgaste/Errores)";
                }
                else if (healthCode == 1 || (item.WearUsedPercent.HasValue && item.WearUsedPercent.Value >= 75) || (item.TemperatureC.HasValue && item.TemperatureC.Value >= 65))
                {
                    item.Severity = AuditSeverity.Preventive;
                    item.HealthStatusText = healthCode == 1 ? "ADVERTENCIA" : "PREVENTIVO";
                }
                else if (healthCode == 0)
                {
                    item.Severity = AuditSeverity.Healthy;
                    item.HealthStatusText = "SALUDABLE";
                }
                else
                {
                    item.Severity = AuditSeverity.NotEvaluated;
                    item.HealthStatusText = "DESCONOCIDO";
                }

                list.Add(item);
            }
        }
        catch { }

        return list.OrderBy(d => int.TryParse(d.DeviceId, out int n) ? n : 999).ToList();
    }

    private static List<VolumeSpaceItem> ReadVolumeSpace()
    {
        var result = new List<VolumeSpaceItem>();
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                double totalGb = drive.TotalSize / (1024.0 * 1024.0 * 1024.0);
                double freeGb = drive.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                var v = new VolumeSpaceItem
                {
                    Name = drive.Name.TrimEnd('\\'),
                    Label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "Local" : drive.VolumeLabel,
                    FileSystem = drive.DriveFormat,
                    TotalGb = totalGb,
                    FreeGb = freeGb
                };
                if (v.UsedPercent >= 92 || v.FreeGb < 8.0) v.Severity = AuditSeverity.Urgent;
                else if (v.UsedPercent >= 85 || v.FreeGb < 20.0) v.Severity = AuditSeverity.Preventive;
                else v.Severity = AuditSeverity.Healthy;

                result.Add(v);
            }
        }
        catch { }
        return result;
    }

    private static void EvaluateStorageVerdict(SystemHealthAuditReport report)
    {
        if (report.Disks.Count == 0 && report.Volumes.Count == 0)
        {
            report.StorageSeverity = AuditSeverity.NotEvaluated;
            report.StorageVerdictTitle = "NO EVALUABLE";
            report.StorageSummary = "Windows no devolvió discos físicos desde el proveedor WMI Storage.";
            return;
        }

        bool anyUrgentDisk = report.Disks.Any(d => d.Severity == AuditSeverity.Urgent);
        bool anyWarnDisk = report.Disks.Any(d => d.Severity == AuditSeverity.Preventive);
        bool anyUrgentVol = report.Volumes.Any(v => v.Severity == AuditSeverity.Urgent);
        bool anyWarnVol = report.Volumes.Any(v => v.Severity == AuditSeverity.Preventive);

        if (anyUrgentDisk)
        {
            report.StorageSeverity = AuditSeverity.Urgent;
            report.StorageVerdictTitle = "RIESGO ALTO EN DISCO";
            report.StorageSummary = "Al menos un disco reporta estado crítico, desgaste extremo o errores no corregidos. Haz copia de seguridad inmediata.";
        }
        else if (anyUrgentVol)
        {
            report.StorageSeverity = AuditSeverity.Urgent;
            report.StorageVerdictTitle = "ESPACIO CRÍTICO EN PARTICIÓN";
            report.StorageSummary = "Los discos están sanos a nivel SMART, pero una partición supera el 92% de ocupación (degrada SSD y estabilidad de Windows).";
        }
        else if (anyWarnDisk || anyWarnVol)
        {
            report.StorageSeverity = AuditSeverity.Preventive;
            report.StorageVerdictTitle = "ATENCIÓN PREVENTIVA";
            report.StorageSummary = "Se detectó desgaste moderado, temperatura elevada o espacio libre ajustado en alguna unidad.";
        }
        else
        {
            report.StorageSeverity = AuditSeverity.Healthy;
            report.StorageVerdictTitle = "DISCOS SALUDABLES";
            report.StorageSummary = $"Se verificaron {report.Disks.Count} disco(s) físico(s) y {report.Volumes.Count} partición(es) sin alertas SMART ni errores de medios.";
        }
    }

    private static BatteryHealthInfo ReadBatteryHealth()
    {
        var info = new BatteryHealthInfo();
        try
        {
            using var batSearcher = new ManagementObjectSearcher("SELECT Name, EstimatedChargeRemaining FROM Win32_Battery");
            foreach (ManagementObject b in batSearcher.Get())
            {
                info.HasBattery = true;
                info.Name = b["Name"]?.ToString()?.Trim() ?? "Batería interna";
                if (b["EstimatedChargeRemaining"] != null)
                    info.ChargePercent = Convert.ToInt32(b["EstimatedChargeRemaining"]);
                break;
            }
        }
        catch { }

        if (!info.HasBattery)
        {
            info.Severity = AuditSeverity.NotEvaluated;
            info.VerdictTitle = "NO APLICA (PC DE ESCRITORIO)";
            info.Summary = "No se detectó batería interna instalada en este equipo.";
            return info;
        }

        try
        {
            var wmiScope = new ManagementScope(@"\\.\root\WMI");
            wmiScope.Connect();

            using var staticQ = new ManagementObjectSearcher(wmiScope, new ObjectQuery("SELECT DesignedCapacity FROM BatteryStaticData"));
            foreach (ManagementObject obj in staticQ.Get())
            {
                uint val = Convert.ToUInt32(obj["DesignedCapacity"] ?? 0u);
                if (val > 0) { info.DesignedCapacityMwh = val; break; }
            }

            using var fullQ = new ManagementObjectSearcher(wmiScope, new ObjectQuery("SELECT FullChargedCapacity FROM BatteryFullChargedCapacity"));
            foreach (ManagementObject obj in fullQ.Get())
            {
                uint val = Convert.ToUInt32(obj["FullChargedCapacity"] ?? 0u);
                if (val > 0) { info.FullChargedCapacityMwh = val; break; }
            }

            using var cycleQ = new ManagementObjectSearcher(wmiScope, new ObjectQuery("SELECT CycleCount FROM BatteryCycleCount"));
            foreach (ManagementObject obj in cycleQ.Get())
            {
                uint val = Convert.ToUInt32(obj["CycleCount"] ?? 0u);
                if (val > 0) { info.CycleCount = val; break; }
            }
        }
        catch { }

        if (info.DesignedCapacityMwh.HasValue && info.DesignedCapacityMwh.Value > 0 && info.FullChargedCapacityMwh.HasValue)
        {
            double pct = Math.Min(100.0, (double)info.FullChargedCapacityMwh.Value / info.DesignedCapacityMwh.Value * 100.0);
            info.HealthPercent = pct;
            if (pct < 60.0)
            {
                info.Severity = AuditSeverity.Urgent;
                info.VerdictTitle = $"BATERÍA DEGRADADA ({pct:0}%)";
                info.Summary = $"La batería conserva solo {pct:0.0}% de su capacidad de fábrica. Se recomienda reemplazo.";
            }
            else if (pct < 80.0)
            {
                info.Severity = AuditSeverity.Preventive;
                info.VerdictTitle = $"DESGASTE MODERADO ({pct:0}%)";
                info.Summary = $"Conserva {pct:0.0}% de su capacidad original (desgaste {100.0 - pct:0.0}%).";
            }
            else
            {
                info.Severity = AuditSeverity.Healthy;
                info.VerdictTitle = $"BATERÍA SALUDABLE ({pct:0}%)";
                info.Summary = $"Conserva {pct:0.0}% de su capacidad de fábrica.";
            }
        }
        else
        {
            info.Severity = AuditSeverity.NotEvaluated;
            info.VerdictTitle = "CAPACIDAD NO EXPUESTA";
            info.Summary = $"Batería detectada ({info.ChargePercent?.ToString() ?? "N/D"}% carga), pero el BIOS/EC no expone capacidad de diseño en WMI.";
        }

        return info;
    }

    private static StabilityAuditInfo ReadStabilityEvents(int days)
    {
        var info = new StabilityAuditInfo { WindowDays = days };
        long windowMs = days * 24L * 3600L * 1000L;

        try
        {
            info.WheaHardwareErrors = CountSystemEvents(
                $"*[System[Provider[@Name='Microsoft-Windows-WHEA-Logger'] and (EventID=18 or EventID=19 or EventID=47) and TimeCreated[timediff(@SystemTime) <= {windowMs}]]]");

            info.KernelPower41Count = CountSystemEvents(
                $"*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41 and TimeCreated[timediff(@SystemTime) <= {windowMs}]]]");

            info.BsodBugCheckCount = CountSystemEvents(
                $"*[System[Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001 and TimeCreated[timediff(@SystemTime) <= {windowMs}]]]");

            info.DiskIoErrors = CountSystemEvents(
                $"*[System[(Provider[@Name='disk'] or Provider[@Name='stornvme'] or Provider[@Name='Ntfs']) and (Level=1 or Level=2) and (EventID=7 or EventID=11 or EventID=51 or EventID=55 or EventID=129 or EventID=153) and TimeCreated[timediff(@SystemTime) <= {windowMs}]]]");
        }
        catch
        {
            info.EventLogAccessible = false;
            info.Severity = AuditSeverity.NotEvaluated;
            info.VerdictTitle = "SIN ACCESO AL REGISTRO";
            info.Summary = "No fue posible leer el Visor de Eventos de Windows.";
            return info;
        }

        if (info.WheaHardwareErrors >= 3 || info.BsodBugCheckCount >= 2 || info.DiskIoErrors >= 3 || info.KernelPower41Count >= 4)
        {
            info.Severity = AuditSeverity.Urgent;
            info.VerdictTitle = "INESTABILIDAD DETECTADA";
            info.Summary = $"Se registraron {info.WheaHardwareErrors} errores WHEA, {info.KernelPower41Count} apagones Kernel-Power 41, {info.BsodBugCheckCount} BSOD y {info.DiskIoErrors} errores de E/S en disco.";
        }
        else if (info.WheaHardwareErrors > 0 || info.BsodBugCheckCount > 0 || info.DiskIoErrors > 0 || info.KernelPower41Count > 0)
        {
            info.Severity = AuditSeverity.Preventive;
            info.VerdictTitle = "EVENTOS AISLADOS";
            info.Summary = $"Se detectaron eventos puntuales en los últimos {days} días (WHEA: {info.WheaHardwareErrors}, KP-41: {info.KernelPower41Count}, BSOD: {info.BsodBugCheckCount}, Disco I/O: {info.DiskIoErrors}).";
        }
        else
        {
            info.Severity = AuditSeverity.Healthy;
            info.VerdictTitle = "SISTEMA ESTABLE";
            info.Summary = $"Cero errores WHEA, cero pantallazos azules, cero apagones Kernel-Power 41 y cero errores de E/S de disco en los últimos {days} días.";
        }

        return info;
    }

    private static int CountSystemEvents(string xPath)
    {
        int count = 0;
        var query = new EventLogQuery("System", PathType.LogName, xPath);
        using var reader = new EventLogReader(query);
        while (reader.ReadEvent() is EventRecord ev)
        {
            ev.Dispose();
            count++;
            if (count >= 999) break;
        }
        return count;
    }

    private static MotherboardAndPsuAuditInfo ReadMotherboardAndPsu(StabilityAuditInfo stability, bool hasBattery)
    {
        var info = new MotherboardAndPsuAuditInfo();

        // 1. BaseBoard & BIOS via WMI
        try
        {
            using var bb = new ManagementObjectSearcher("SELECT Manufacturer, Product FROM Win32_BaseBoard");
            foreach (ManagementObject obj in bb.Get())
            {
                info.BoardManufacturer = obj["Manufacturer"]?.ToString()?.Trim() ?? "";
                info.BoardProduct = obj["Product"]?.ToString()?.Trim() ?? "";
                break;
            }
        }
        catch { }

        try
        {
            using var bios = new ManagementObjectSearcher("SELECT SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS");
            foreach (ManagementObject obj in bios.Get())
            {
                info.BiosVersion = obj["SMBIOSBIOSVersion"]?.ToString()?.Trim() ?? "Desconocida";
                string? rawDate = obj["ReleaseDate"]?.ToString();
                if (!string.IsNullOrWhiteSpace(rawDate))
                {
                    try { info.BiosReleaseDate = ManagementDateTimeConverter.ToDateTime(rawDate); } catch { }
                }
                break;
            }
        }
        catch { }

        // 2. WHEA-17 PCIe / Motherboard bus errors (last 30 days)
        try
        {
            long windowMs = 30L * 24L * 3600L * 1000L;
            info.Whea17PcieBusErrors = CountSystemEvents(
                $"*[System[Provider[@Name='Microsoft-Windows-WHEA-Logger'] and EventID=17 and TimeCreated[timediff(@SystemTime) <= {windowMs}]]]");
        }
        catch { }

        // 3. Super I/O & Digital PSU sensors via LibreHardwareMonitorLib (Motherboard + PSU)
        try
        {
            var computer = new Computer
            {
                IsMotherboardEnabled = true,
                IsPsuEnabled = true
            };
            computer.Open();
            try
            {
                foreach (var hw in computer.Hardware)
                {
                    CollectBoardAndPsuSensors(hw, info);
                }
            }
            finally
            {
                computer.Close();
            }
        }
        catch { }

        // 4. Laptop BatteryStatus voltage / power rate via WMI (when battery exists)
        if (hasBattery)
        {
            try
            {
                var wmiScope = new ManagementScope(@"\\.\root\WMI");
                wmiScope.Connect();
                using var bs = new ManagementObjectSearcher(wmiScope, new ObjectQuery("SELECT Voltage, ChargeRate, DischargeRate, PowerOnline FROM BatteryStatus"));
                foreach (ManagementObject obj in bs.Get())
                {
                    uint mv = Convert.ToUInt32(obj["Voltage"] ?? 0u);
                    if (mv > 1000 && mv < 30000) info.BatteryVoltageV = mv / 1000.0;
                    uint chg = Convert.ToUInt32(obj["ChargeRate"] ?? 0u);
                    uint dis = Convert.ToUInt32(obj["DischargeRate"] ?? 0u);
                    if (chg > 0 && chg < 250000) info.BatteryChargeRateMw = (int)chg;
                    if (dis > 0 && dis < 250000) info.BatteryDischargeRateMw = (int)dis;
                    if (obj["PowerOnline"] != null) info.PowerOnline = Convert.ToBoolean(obj["PowerOnline"]);
                    break;
                }
            }
            catch { }
        }

        // 5. Evaluate Motherboard Verdict
        bool vbatLow = info.VbatVolts.HasValue && info.VbatVolts.Value < 2.75;
        bool vbatCritical = info.VbatVolts.HasValue && info.VbatVolts.Value < 2.50;
        bool boardHot = info.MaxBoardTempC.HasValue && info.MaxBoardTempC.Value >= 85.0;
        bool biosOld = info.BiosAgeYears.HasValue && info.BiosAgeYears.Value >= 4.0;

        if (vbatCritical || info.Whea17PcieBusErrors >= 10 || (info.MaxBoardTempC.HasValue && info.MaxBoardTempC.Value >= 95.0))
        {
            info.BoardSeverity = AuditSeverity.Urgent;
            info.BoardVerdictTitle = "ATENCIÓN EN PLACA MADRE";
            info.BoardSummary = vbatCritical
                ? $"La pila CMOS (VBAT) está crítica ({info.VbatVolts:0.00} V). Reemplaza la pila CR2032."
                : info.Whea17PcieBusErrors >= 10
                    ? $"Se detectaron {info.Whea17PcieBusErrors} errores PCIe/bus WHEA-17 en 30 días. Revisa ranuras M.2/GPU y BIOS."
                    : $"Temperatura muy elevada en placa/VRM ({info.MaxBoardTempC:0.0} °C).";
        }
        else if (vbatLow || info.Whea17PcieBusErrors > 0 || boardHot || biosOld)
        {
            info.BoardSeverity = AuditSeverity.Preventive;
            info.BoardVerdictTitle = "REVISIÓN PREVENTIVA";
            var reasons = new List<string>();
            if (vbatLow) reasons.Add($"pila CMOS baja ({info.VbatVolts:0.00} V)");
            if (info.Whea17PcieBusErrors > 0) reasons.Add($"{info.Whea17PcieBusErrors} errores PCIe WHEA-17");
            if (boardHot) reasons.Add($"VRM/placa a {info.MaxBoardTempC:0.0} °C");
            if (biosOld) reasons.Add($"BIOS con {info.BiosAgeYears:0.0} años");
            info.BoardSummary = "Placa operativa con avisos preventivos: " + string.Join(", ", reasons) + ".";
        }
        else
        {
            info.BoardSeverity = AuditSeverity.Healthy;
            info.BoardVerdictTitle = "PLACA MADRE SALUDABLE";
            info.BoardSummary = info.SuperIoSensorsExposed
                ? "BIOS, sensores Super I/O y bus PCIe sin errores ni alertas."
                : "BIOS y bus PCIe sin errores (sensores Super I/O no expuestos por BIOS OEM).";
        }

        // 6. Evaluate PSU / Power Supply Verdict
        // Pattern: >= 2 Kernel-Power 41 hard shutdowns with 0 BSODs strongly correlates with PSU / voltage rail drop
        info.SuspectedPowerDropPattern = stability.KernelPower41Count >= 2 && stability.BsodBugCheckCount == 0;
        var outOfSpecRails = info.AtxRails.Where(r => r.OutOfSpec).ToList();

        if (outOfSpecRails.Count > 0)
        {
            info.PsuSeverity = AuditSeverity.Urgent;
            info.PsuVerdictTitle = "VOLTAJE ATX FUERA DE RANGO";
            string bad = string.Join(", ", outOfSpecRails.Select(r => $"{r.Name}={r.Volts:0.00}V"));
            info.PsuSummary = $"Riel(es) fuera de tolerancia ATX (±5%): {bad}. Posible fuente fatigada o regulación inestable.";
        }
        else if (info.SuspectedPowerDropPattern)
        {
            info.PsuSeverity = AuditSeverity.Preventive;
            info.PsuVerdictTitle = "POSIBLE CAÍDA ELÉCTRICA";
            info.PsuSummary = $"Se registraron {stability.KernelPower41Count} apagones Kernel-Power 41 sin pantallazo azul (BSOD), patrón típico de corte eléctrico o fuente/cargador inestable.";
        }
        else if (info.AtxRails.Count > 0)
        {
            info.PsuSeverity = AuditSeverity.Healthy;
            info.PsuVerdictTitle = "RIELES ATX ESTABLES";
            info.PsuSummary = $"Todos los rieles de voltaje medidos ({info.AtxRails.Count}) están dentro de la norma ATX (±5%) y sin cortes Kernel-Power.";
        }
        else if (info.BatteryVoltageV.HasValue)
        {
            info.PsuSeverity = AuditSeverity.Healthy;
            info.PsuVerdictTitle = "ALIMENTACIÓN DC ESTABLE";
            info.PsuSummary = $"Voltaje DC de batería estable ({info.BatteryVoltageV:0.00} V) y sin cortes inesperados de energía.";
        }
        else
        {
            info.PsuSeverity = AuditSeverity.NotEvaluated;
            info.PsuVerdictTitle = "VOLTAJES NO EXPUESTOS (OEM)";
            info.PsuSummary = "El BIOS OEM no expone rieles ATX (+12V/+5V/+3.3V) por software; sin cortes eléctricos Kernel-Power 41 en 30 días.";
        }

        return info;
    }

    private static void CollectBoardAndPsuSensors(IHardware hw, MotherboardAndPsuAuditInfo info)
    {
        try { hw.Update(); } catch { }

        foreach (var sensor in hw.Sensors)
        {
            if (!sensor.Value.HasValue) continue;
            double val = sensor.Value.Value;
            if (double.IsNaN(val) || double.IsInfinity(val)) continue;

            string name = sensor.Name ?? "";
            string lower = name.ToLowerInvariant();

            if (sensor.SensorType == SensorType.Voltage && val > 0.1 && val < 25.0)
            {
                info.SuperIoSensorsExposed = true;

                if (lower.Contains("vbat") || lower.Contains("cmos") || lower.Contains("battery"))
                {
                    if (val >= 1.5 && val <= 4.0 && !info.VbatVolts.HasValue)
                        info.VbatVolts = val;
                }
                else if (lower.Contains("+12v") || lower == "12v" || lower.Contains("12v rail"))
                {
                    if (val >= 8.0 && val <= 16.0 && !info.AtxRails.Any(r => r.Name == "+12V"))
                        info.AtxRails.Add(new VoltageRailReading { Name = "+12V", Volts = val, MinSpec = 11.40, MaxSpec = 12.60 });
                }
                else if (lower.Contains("+5v") || lower == "5v" || lower.Contains("5v rail"))
                {
                    if (val >= 3.5 && val <= 6.5 && !info.AtxRails.Any(r => r.Name == "+5V"))
                        info.AtxRails.Add(new VoltageRailReading { Name = "+5V", Volts = val, MinSpec = 4.75, MaxSpec = 5.25 });
                }
                else if (lower.Contains("+3.3v") || lower == "3.3v" || lower.Contains("3vcc") || lower.Contains("avcc") || lower.Contains("3vsb"))
                {
                    if (val >= 2.2 && val <= 4.2 && !info.AtxRails.Any(r => r.Name == "+3.3V"))
                        info.AtxRails.Add(new VoltageRailReading { Name = "+3.3V", Volts = val, MinSpec = 3.14, MaxSpec = 3.47 });
                }
                else if (lower.Contains("vcore") || lower.Contains("cpu core"))
                {
                    if (val >= 0.4 && val <= 1.8 && !info.AtxRails.Any(r => r.Name == "Vcore"))
                        info.AtxRails.Add(new VoltageRailReading { Name = "Vcore", Volts = val });
                }
            }
            else if (sensor.SensorType == SensorType.Temperature && val >= 10.0 && val <= 115.0)
            {
                info.SuperIoSensorsExposed = true;
                if (!info.MaxBoardTempC.HasValue || val > info.MaxBoardTempC.Value)
                {
                    info.MaxBoardTempC = val;
                    info.MaxBoardTempSensorName = name;
                }
            }
        }

        foreach (var sub in hw.SubHardware)
        {
            CollectBoardAndPsuSensors(sub, info);
        }
    }

    private static PowerProfileInfo ReadPowerProfile()
    {
        var info = new PowerProfileInfo();
        try
        {
            string schemeOut = RunPowerCfg("/getactivescheme");
            var m = Regex.Match(schemeOut, @"\(([^)]+)\)");
            if (m.Success) info.ActivePlanName = m.Groups[1].Value.Trim();

            string minOut = RunPowerCfg("/q SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMIN");
            ParsePowerCfgAcDc(minOut, out int? minAc, out int? minDc);
            info.ProcThrottleMinAc = minAc;
            info.ProcThrottleMinDc = minDc;

            string maxOut = RunPowerCfg("/q SCHEME_CURRENT SUB_PROCESSOR PROCTHROTTLEMAX");
            ParsePowerCfgAcDc(maxOut, out int? maxAc, out int? maxDc);
            info.ProcThrottleMaxAc = maxAc;
            info.ProcThrottleMaxDc = maxDc;
        }
        catch { }
        return info;
    }

    private static string RunPowerCfg(string args)
    {
        string sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
        string exe = Path.Combine(sys32, "powercfg.exe");
        using var p = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            }
        };
        p.Start();
        var readTask = p.StandardOutput.ReadToEndAsync();
        if (!p.WaitForExit(3000))
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            return string.Empty;
        }
        return readTask.Wait(1000) ? readTask.Result : string.Empty;
    }

    private static void ParsePowerCfgAcDc(string output, out int? acPct, out int? dcPct)
    {
        acPct = null;
        dcPct = null;
        // Works across Spanish & English Windows ("0x0000003c")
        var matches = Regex.Matches(output, @"0x([0-9a-fA-F]{8})");
        if (matches.Count >= 2)
        {
            // Last two hex indices in powercfg /q output are Current AC and Current DC
            if (int.TryParse(matches[matches.Count - 2].Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int ac))
                acPct = Math.Clamp(ac, 0, 100);
            if (int.TryParse(matches[matches.Count - 1].Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int dc))
                dcPct = Math.Clamp(dc, 0, 100);
        }
    }

    private static void ComputeOverallScoreAndRecommendations(SystemHealthAuditReport r)
    {
        int score = 100;

        if (r.StorageSeverity == AuditSeverity.Urgent) score -= 35;
        else if (r.StorageSeverity == AuditSeverity.Preventive) score -= 12;

        if (r.Stability.Severity == AuditSeverity.Urgent) score -= 30;
        else if (r.Stability.Severity == AuditSeverity.Preventive) score -= 10;

        if (r.Battery.HasBattery)
        {
            if (r.Battery.Severity == AuditSeverity.Urgent) score -= 18;
            else if (r.Battery.Severity == AuditSeverity.Preventive) score -= 8;
        }

        if (r.Memory.Severity == AuditSeverity.Urgent) score -= 10;
        else if (r.Memory.Severity == AuditSeverity.Preventive) score -= 5;

        if (r.BoardAndPsu.BoardSeverity == AuditSeverity.Urgent) score -= 15;
        else if (r.BoardAndPsu.BoardSeverity == AuditSeverity.Preventive) score -= 5;

        if (r.BoardAndPsu.PsuSeverity == AuditSeverity.Urgent) score -= 22;
        else if (r.BoardAndPsu.PsuSeverity == AuditSeverity.Preventive) score -= 10;

        r.OverallScore = Math.Clamp(score, 5, 100);

        // Build concrete technical recommendations
        if (r.Disks.Any(d => d.Severity == AuditSeverity.Urgent))
            r.Recommendations.Add("PRIORIDAD ALTA: Realiza respaldo inmediato de tus archivos. Al menos un disco presenta estado SMART crítico, desgaste extremo o errores de lectura/escritura.");
        else if (r.Disks.Any(d => d.Severity == AuditSeverity.Preventive))
            r.Recommendations.Add("Monitorea periódicamente el desgaste y la temperatura de tus unidades SSD/NVMe; evita mantenerlas por encima de 65 °C de forma continua.");

        foreach (var v in r.Volumes.Where(x => x.Severity != AuditSeverity.Healthy))
            r.Recommendations.Add($"Libera espacio en la unidad {v.Name} ({v.UsedPercent:0.0}% ocupada, {v.FreeGb:0.0} GB libres). Mantener al menos 15-20% libre prolonga la vida útil del SSD.");

        if (r.Stability.WheaHardwareErrors > 0)
            r.Recommendations.Add($"Se detectaron {r.Stability.WheaHardwareErrors} errores de hardware WHEA en 30 días. Verifica temperaturas de CPU, pasta térmica y estabilidad de voltaje (ej. PROCTHROTTLEMIN en MacBook Pro Intel).");

        if (r.Stability.DiskIoErrors > 0)
            r.Recommendations.Add($"Se registraron {r.Stability.DiskIoErrors} errores de E/S en disco en el Visor de Eventos. Ejecuta 'chkdsk /scan' y revisa cableado/ranura M.2 o estado SMART.");

        if (r.Stability.KernelPower41Count >= 2 || r.Stability.BsodBugCheckCount > 0)
            r.Recommendations.Add($"Se detectaron reinicios inesperados (Kernel-Power 41: {r.Stability.KernelPower41Count}, BSOD: {r.Stability.BsodBugCheckCount}). Revisa controladores recientes y temperaturas bajo carga.");

        if (r.Battery.HasBattery && r.Battery.Severity == AuditSeverity.Urgent)
            r.Recommendations.Add($"Tu batería conserva solo {r.Battery.HealthPercent:0.0}% de su capacidad de fábrica. Considera planificar su reemplazo para evitar hinchazón o apagones.");

        if (r.Memory.Severity != AuditSeverity.Healthy)
            r.Recommendations.Add($"Uso de memoria RAM elevado ({r.Memory.UsedPercent:0.0}% de {r.Memory.TotalRamGb:0.0} GB). Cerrar procesos en segundo plano o ampliar RAM mejorará la fluidez.");

        if (r.BoardAndPsu.PsuSeverity == AuditSeverity.Urgent)
            r.Recommendations.Add("PRIORIDAD ALTA (FUENTE/PSU): Uno o más rieles de voltaje ATX están fuera de norma (±5%). Prueba con otra fuente de poder certificada para evitar daños en placa y SSD.");
        else if (r.BoardAndPsu.SuspectedPowerDropPattern)
            r.Recommendations.Add("Se detectaron apagones Kernel-Power 41 sin BSOD: revisa la fuente de poder, cable de corriente, estabilizador/UPS o adaptador AC.");

        if (r.BoardAndPsu.VbatVolts.HasValue && r.BoardAndPsu.VbatVolts.Value < 2.75)
            r.Recommendations.Add($"La pila CMOS de la placa madre marca {r.BoardAndPsu.VbatVolts:0.00} V (nominal 3.0 V). Reemplaza la pila CR2032 para evitar desconfiguraciones del BIOS.");

        if (r.BoardAndPsu.Whea17PcieBusErrors > 0)
            r.Recommendations.Add($"Se registraron {r.BoardAndPsu.Whea17PcieBusErrors} errores de bus PCIe (WHEA-17) en la placa madre. Revisa ajuste físico del SSD NVMe/GPU y actualiza controladores de chipset.");

        if (r.BoardAndPsu.BiosAgeYears.HasValue && r.BoardAndPsu.BiosAgeYears.Value >= 4.0)
            r.Recommendations.Add($"Tu BIOS/UEFI tiene {r.BoardAndPsu.BiosAgeYears:0.0} años ({r.BoardAndPsu.BiosReleaseDate:yyyy-MM-dd}). Verifica en la web del fabricante si existe una actualización de estabilidad/seguridad.");

        if (r.Recommendations.Count == 0)
            r.Recommendations.Add("Excelente estado general: discos SMART sanos, sistema libre de errores WHEA/BSOD y memoria operativa dentro de rangos óptimos.");
    }

    private static string MapMediaType(ushort code) => code switch
    {
        3 => "HDD",
        4 => "SSD",
        5 => "SCM",
        _ => "Disco"
    };

    private static string MapBusType(ushort code) => code switch
    {
        17 => "NVMe",
        11 => "SATA",
        7 => "USB",
        8 => "RAID",
        10 => "SAS",
        3 => "ATA",
        _ => "Bus"
    };
}
