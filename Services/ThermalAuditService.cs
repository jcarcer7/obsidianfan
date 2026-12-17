using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ObsidianFan.Models;

namespace ObsidianFan.Services;

public enum AuditSeverity
{
    Healthy = 0,
    Preventive = 1,
    Urgent = 2,
    NotEvaluated = 3
}

public sealed class FanMechanicalAuditResult
{
    public string FanName { get; set; } = string.Empty;
    public int RatedMaxRpm { get; set; }
    public int PeakObservedRpm { get; set; }
    public int SteadyJitterRpm { get; set; }
    public double MaxRpmRatioPct { get; set; }
    public bool UsesPercentage { get; set; }
    public bool CanControl { get; set; }
    public string Summary { get; set; } = string.Empty;
}

public sealed class ThermalAuditProgress
{
    public int PercentComplete { get; set; }
    public string PhaseTitle { get; set; } = string.Empty;
    public string LiveTelemetryLine { get; set; } = string.Empty;
}

public sealed class ThermalAuditReport
{
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public string MachineInfo { get; set; } = string.Empty;
    public string CpuInfo { get; set; } = string.Empty;

    public int OverallScore { get; set; } // 0..100
    public AuditSeverity PasteSeverity { get; set; }
    public string PasteVerdictTitle { get; set; } = string.Empty;
    public string PasteEvidence { get; set; } = string.Empty;

    public AuditSeverity FanCleanSeverity { get; set; }
    public string FanCleanVerdictTitle { get; set; } = string.Empty;
    public string FanCleanEvidence { get; set; } = string.Empty;

    // Raw measured physics metrics
    public double BaselineCpuLoadPct { get; set; }
    public double BaselineCpuMaxC { get; set; }
    public double BaselineCpuAvgC { get; set; }
    public double BaselineHeatsinkC { get; set; }
    public double CoreToHeatsinkDeltaC { get; set; }
    public double CoreSpreadDeltaC { get; set; }
    public double EndCpuMaxC { get; set; }
    public double EndHeatsinkC { get; set; }
    public double CpuTempDropC { get; set; }
    public double HeatsinkTempDropC { get; set; }
    public int RecentWhea18Count { get; set; }
    public int RecentThrottleEventsCount { get; set; }

    public List<FanMechanicalAuditResult> FanResults { get; set; } = new();
    public List<string> Recommendations { get; set; } = new();

    public string ToFormattedTextReport()
    {
        var sb = new StringBuilder();
        sb.AppendLine("======================================================================");
        sb.AppendLine("     OBSIDIANFAN PRO — INFORME DE AUDITORÍA DE SALUD TÉRMICA          ");
        sb.AppendLine("======================================================================");
        sb.AppendLine($"Fecha y hora:      {Timestamp:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Equipo:            {MachineInfo}");
        sb.AppendLine($"Procesador:        {CpuInfo}");
        sb.AppendLine($"PUNTAJE DE SALUD:  {OverallScore} / 100");
        sb.AppendLine();
        sb.AppendLine("--- 1. DIAGNÓSTICO DE PASTA TÉRMICA ---");
        sb.AppendLine($"Estado:            {PasteVerdictTitle}");
        sb.AppendLine($"Detalle:           {PasteEvidence}");
        sb.AppendLine($"  • Carga CPU durante prueba:      {BaselineCpuLoadPct:0.0} %");
        sb.AppendLine($"  • CPU Hotspot inicial / final:   {BaselineCpuMaxC:0.0} °C -> {EndCpuMaxC:0.0} °C");
        sb.AppendLine($"  • CPU Promedio inicial:          {BaselineCpuAvgC:0.0} °C");
        if (BaselineHeatsinkC > 0)
        {
            sb.AppendLine($"  • Disipador inicial / final:     {BaselineHeatsinkC:0.0} °C -> {EndHeatsinkC:0.0} °C");
            sb.AppendLine($"  • Delta Silicio vs Disipador:    {CoreToHeatsinkDeltaC:0.0} °C");
        }
        sb.AppendLine($"  • Desbalance entre núcleos:      {CoreSpreadDeltaC:0.0} °C");
        sb.AppendLine($"  • Eventos WHEA-18 (últ. 14 d):   {RecentWhea18Count}");
        sb.AppendLine();
        sb.AppendLine("--- 2. DIAGNÓSTICO DE LIMPIEZA Y VENTILADORES ---");
        sb.AppendLine($"Estado:            {FanCleanVerdictTitle}");
        sb.AppendLine($"Detalle:           {FanCleanEvidence}");
        sb.AppendLine($"  • Caída térmica CPU al 100%:     {CpuTempDropC:0.0} °C");
        if (BaselineHeatsinkC > 0)
            sb.AppendLine($"  • Caída disipador al 100%:       {HeatsinkTempDropC:0.0} °C");
        foreach (var fr in FanResults)
            sb.AppendLine($"  • {fr.FanName}: {fr.Summary}");
        sb.AppendLine();
        sb.AppendLine("--- 3. RECOMENDACIONES TÉCNICAS ---");
        foreach (var rec in Recommendations)
            sb.AppendLine($"  * {rec}");
        return sb.ToString();
    }
}

/// <summary>
/// Performs a safe, non-destructive, physics-based 24-second hardware thermal audit
/// to evaluate CPU thermal paste condition and fan/heatsink dust obstruction.
/// </summary>
public sealed class ThermalAuditService
{
    public async Task<ThermalAuditReport> RunAuditAsync(
        SmcHardwareService hardware,
        IList<FanItem> fans,
        IList<SensorItem> sensors,
        AppPreferences prefs,
        IProgress<ThermalAuditProgress>? progress,
        CancellationToken ct)
    {
        // Snapshot user's exact fan settings so we ALWAYS restore them cleanly in finally
        var savedStates = fans.Select(f => new FanSavedState
        {
            FanIndex = f.Index,
            ControlType = f.ControlType,
            ConstantRpmValue = f.ConstantRpmValue,
            LinkedSensorKey = f.LinkedSensorKey,
            LinkedSensorName = f.LinkedSensorName,
            MinTempThreshold = f.MinTempThreshold,
            MaxTempThreshold = f.MaxTempThreshold
        }).ToList();

        using var cpuCounter = TryCreateCpuCounter();
        if (cpuCounter != null)
        {
            try { cpuCounter.NextValue(); } catch { }
        }

        var baseCpuMaxSamples = new List<double>();
        var baseCpuAvgSamples = new List<double>();
        var baseHeatsinkSamples = new List<double>();
        var baseCoreSpreadSamples = new List<double>();
        var baseCpuLoadSamples = new List<double>();

        var fanPeakRpm = new Dictionary<int, int>();
        var fanSteadySamples = new Dictionary<int, List<int>>();
        foreach (var f in fans)
        {
            fanPeakRpm[f.Index] = 0;
            fanSteadySamples[f.Index] = new List<int>();
        }

        var endCpuMaxSamples = new List<double>();
        var endHeatsinkSamples = new List<double>();

        try
        {
            // =================================================================
            // PHASE 1 (6 s): Baseline thermal & core symmetry measurement
            // =================================================================
            for (int sec = 1; sec <= 6; sec++)
            {
                ct.ThrowIfCancellationRequested();
                hardware.UpdateTelemetry(fans, sensors, prefs);

                double cpuLoad = ReadCpuLoad(cpuCounter);
                double cpuMax = ReadCpuMaxTemp(sensors);
                double cpuAvg = ReadCpuAvgTemp(sensors, cpuMax);
                double heatsink = ReadHeatsinkTemp(sensors);
                double spread = ReadCoreSpread(sensors);

                if (cpuLoad >= 0) baseCpuLoadSamples.Add(cpuLoad);
                if (cpuMax > 0) baseCpuMaxSamples.Add(cpuMax);
                if (cpuAvg > 0) baseCpuAvgSamples.Add(cpuAvg);
                if (heatsink > 0) baseHeatsinkSamples.Add(heatsink);
                if (spread >= 0) baseCoreSpreadSamples.Add(spread);

                progress?.Report(new ThermalAuditProgress
                {
                    PercentComplete = sec * 4,
                    PhaseTitle = $"Fase 1/3: Midiendo línea base térmica ({sec}/6 s)...",
                    LiveTelemetryLine = $"CPU Hotspot: {cpuMax:0.0} °C | Desbalance núcleos: {spread:0.0} °C | Carga CPU: {Math.Max(0, cpuLoad):0}%"
                });

                await Task.Delay(1000, ct);
            }

            // =================================================================
            // PHASE 2: Active Full Blast Airflow & Mechanical RPM Test
            // (If BIOS locks fan control on a work laptop, run a quick 4s tachometer check instead)
            // =================================================================
            bool anyControllable = fans.Any(x => x.CanControl);
            int phase2Seconds = anyControllable ? 16 : 4;

            foreach (var f in fans.Where(x => x.CanControl))
            {
                f.ControlType = FanControlType.ConstantRpm;
                f.ConstantRpmValue = f.UsesPercentageControl ? 100 : f.MaxRpm;
            }

            for (int sec = 1; sec <= phase2Seconds; sec++)
            {
                ct.ThrowIfCancellationRequested();
                hardware.UpdateTelemetry(fans, sensors, prefs);

                double cpuMax = ReadCpuMaxTemp(sensors);
                double heatsink = ReadHeatsinkTemp(sensors);

                foreach (var f in fans)
                {
                    if (f.CurrentRpm > fanPeakRpm[f.Index])
                        fanPeakRpm[f.Index] = f.CurrentRpm;

                    if ((anyControllable ? sec >= 7 : sec >= 2) && f.CurrentRpm > 0)
                        fanSteadySamples[f.Index].Add(f.CurrentRpm);
                }

                if (anyControllable ? sec >= 13 : sec >= 3)
                {
                    if (cpuMax > 0) endCpuMaxSamples.Add(cpuMax);
                    if (heatsink > 0) endHeatsinkSamples.Add(heatsink);
                }

                string fanLine = fans.Count > 0
                    ? string.Join(" | ", fans.Select(f =>
                        f.UsesPercentageControl ? $"{f.Name}: {f.CurrentRpm} RPM ({f.CurrentPercent}%)" : $"{f.Name}: {f.CurrentRpm}/{f.MaxRpm} RPM"))
                    : "BIOS sin control de ventiladores (solo sensores térmicos)";

                int pctDone = 24 + (int)Math.Round((double)sec / phase2Seconds * 68.0);
                progress?.Report(new ThermalAuditProgress
                {
                    PercentComplete = pctDone,
                    PhaseTitle = !anyControllable
                        ? $"Fase 2/3: Verificando sensores en modo lectura ({sec}/{phase2Seconds} s)..."
                        : (sec < 7
                            ? $"Fase 2/3: Acelerando ventiladores al 100% ({sec}/{phase2Seconds} s)..."
                            : $"Fase 2/3: Midiendo flujo de aire y estabilidad RPM ({sec}/{phase2Seconds} s)..."),
                    LiveTelemetryLine = $"CPU: {cpuMax:0.0} °C • {fanLine}"
                });

                await Task.Delay(1000, ct);
            }
        }
        finally
        {
            // ALWAYS restore exact previous user fan settings immediately
            foreach (var f in fans)
            {
                var st = savedStates.FirstOrDefault(s => s.FanIndex == f.Index);
                if (st != null)
                {
                    f.ControlType = st.ControlType;
                    f.ConstantRpmValue = st.ConstantRpmValue;
                    f.LinkedSensorKey = st.LinkedSensorKey;
                    f.LinkedSensorName = st.LinkedSensorName;
                    f.MinTempThreshold = st.MinTempThreshold;
                    f.MaxTempThreshold = st.MaxTempThreshold;
                    f.RefreshDisplay();
                }
            }
            hardware.UpdateTelemetry(fans, sensors, prefs);
        }

        // =================================================================
        // PHASE 3: Windows Event Log Cross-Check & Physics Verdict Scoring
        // =================================================================
        progress?.Report(new ThermalAuditProgress
        {
            PercentComplete = 95,
            PhaseTitle = "Fase 3/3: Analizando física térmica y registros de hardware...",
            LiveTelemetryLine = "Restaurando perfil anterior y calculando diagnóstico..."
        });

        var (wheaCount, throttleCount) = QueryRecentWindowsThermalAndWheaEvents();

        var report = BuildFinalReport(
            hardware,
            fans,
            baseCpuLoadSamples,
            baseCpuMaxSamples,
            baseCpuAvgSamples,
            baseHeatsinkSamples,
            baseCoreSpreadSamples,
            endCpuMaxSamples,
            endHeatsinkSamples,
            fanPeakRpm,
            fanSteadySamples,
            wheaCount,
            throttleCount);

        progress?.Report(new ThermalAuditProgress
        {
            PercentComplete = 100,
            PhaseTitle = "Auditoría completada.",
            LiveTelemetryLine = $"Puntaje de salud térmica: {report.OverallScore}/100"
        });

        return report;
    }

    private static ThermalAuditReport BuildFinalReport(
        SmcHardwareService hardware,
        IList<FanItem> fans,
        List<double> baseCpuLoadSamples,
        List<double> baseCpuMaxSamples,
        List<double> baseCpuAvgSamples,
        List<double> baseHeatsinkSamples,
        List<double> baseCoreSpreadSamples,
        List<double> endCpuMaxSamples,
        List<double> endHeatsinkSamples,
        Dictionary<int, int> fanPeakRpm,
        Dictionary<int, List<int>> fanSteadySamples,
        int wheaCount,
        int throttleCount)
    {
        double avgLoad = baseCpuLoadSamples.Count > 0 ? baseCpuLoadSamples.Average() : 15.0;
        double baseCpuMax = baseCpuMaxSamples.Count > 0 ? baseCpuMaxSamples.Average() : 0;
        double baseCpuAvg = baseCpuAvgSamples.Count > 0 ? baseCpuAvgSamples.Average() : baseCpuMax;
        double baseHeatsink = baseHeatsinkSamples.Count > 0 ? baseHeatsinkSamples.Average() : 0;
        // Use the MEDIAN per-second core spread: idle Intel/Apple cores wake in sub-second bursts,
        // so a single instantaneous spike must never be mistaken for degraded thermal paste.
        double coreSpread = Median(baseCoreSpreadSamples);

        double endCpuMax = endCpuMaxSamples.Count > 0 ? endCpuMaxSamples.Average() : baseCpuMax;
        double endHeatsink = endHeatsinkSamples.Count > 0 ? endHeatsinkSamples.Average() : baseHeatsink;

        double coreToHeatsink = (baseCpuMax > 0 && baseHeatsink > 0) ? Math.Max(0, baseCpuMax - baseHeatsink) : 0;
        double cpuDrop = Math.Round(baseCpuMax - endCpuMax, 1);
        double heatsinkDrop = (baseHeatsink > 0 && endHeatsink > 0) ? Math.Round(baseHeatsink - endHeatsink, 1) : 0;

        var report = new ThermalAuditReport
        {
            MachineInfo = $"{hardware.SystemManufacturer} {hardware.MachineModel}",
            CpuInfo = hardware.CpuModelName,
            BaselineCpuLoadPct = Math.Round(avgLoad, 1),
            BaselineCpuMaxC = Math.Round(baseCpuMax, 1),
            BaselineCpuAvgC = Math.Round(baseCpuAvg, 1),
            BaselineHeatsinkC = Math.Round(baseHeatsink, 1),
            CoreToHeatsinkDeltaC = Math.Round(coreToHeatsink, 1),
            CoreSpreadDeltaC = Math.Round(coreSpread, 1),
            EndCpuMaxC = Math.Round(endCpuMax, 1),
            EndHeatsinkC = Math.Round(endHeatsink, 1),
            CpuTempDropC = cpuDrop,
            HeatsinkTempDropC = heatsinkDrop,
            RecentWhea18Count = wheaCount,
            RecentThrottleEventsCount = throttleCount
        };

        int score = 100;

        // -------------------------------------------------------------
        // 1. EVALUATE THERMAL PASTE CONDITION
        // -------------------------------------------------------------
        int pasteRiskPoints = 0;
        var pasteReasons = new List<string>();

        if (avgLoad < 30.0 && baseCpuMax >= 70.0)
        {
            pasteRiskPoints += 3;
            score -= 28;
            pasteReasons.Add($"temperatura elevada en baja carga ({baseCpuMax:0.0} °C con {avgLoad:0}% de CPU)");
        }
        else if (avgLoad < 30.0 && baseCpuMax >= 59.0)
        {
            pasteRiskPoints += 1;
            score -= 12;
            pasteReasons.Add($"reposo tibio ({baseCpuMax:0.0} °C con {avgLoad:0}% de CPU)");
        }

        if (baseHeatsink > 0)
        {
            if (coreToHeatsink >= 18.0)
            {
                pasteRiskPoints += 3;
                score -= 22;
                pasteReasons.Add($"brecha alta Silicio–Disipador (Δ {coreToHeatsink:0.0} °C: el calor se estanca en el chip)");
            }
            else if (coreToHeatsink >= 11.0)
            {
                pasteRiskPoints += 1;
                score -= 10;
                pasteReasons.Add($"brecha moderada Silicio–Disipador (Δ {coreToHeatsink:0.0} °C)");
            }
        }

        if (coreSpread >= 11.0)
        {
            pasteRiskPoints += 2;
            score -= 18;
            pasteReasons.Add($"desbalance fuerte entre núcleos ({coreSpread:0.0} °C: posible pasta seca o pump-out)");
        }
        else if (coreSpread >= 7.0)
        {
            pasteRiskPoints += 1;
            score -= 8;
            pasteReasons.Add($"desbalance moderado entre núcleos ({coreSpread:0.0} °C)");
        }

        if (wheaCount > 0)
        {
            pasteRiskPoints += 2;
            score -= 15;
            pasteReasons.Add($"{wheaCount} errores de hardware CPU WHEA-18 registrados en los últimos 14 días");
        }

        if (pasteRiskPoints >= 3)
        {
            report.PasteSeverity = AuditSeverity.Urgent;
            report.PasteVerdictTitle = "CAMBIO DE PASTA RECOMENDADO";
            report.PasteEvidence = "Indicios físicos de pasta térmica degradada: " + string.Join("; ", pasteReasons) + ".";
            report.Recommendations.Add("Cambiar la pasta térmica del procesador (recomendado para laptops: Honeywell PTM7950 o Arctic MX-6; evitar pastas líquidas genéricas).");
        }
        else if (pasteRiskPoints >= 1)
        {
            report.PasteSeverity = AuditSeverity.Preventive;
            report.PasteVerdictTitle = "DESGASTE MODERADO (PREVENTIVO)";
            report.PasteEvidence = "Transferencia térmica funcional pero con desgaste inicial: " + string.Join("; ", pasteReasons) + ".";
            report.Recommendations.Add("Si el equipo tiene más de 2-3 años sin mantenimiento, planificar un repastado preventivo con Arctic MX-6 o Honeywell PTM7950.");
        }
        else
        {
            report.PasteSeverity = AuditSeverity.Healthy;
            report.PasteVerdictTitle = "PASTA TÉRMICA EN BUEN ESTADO";
            report.PasteEvidence = $"Buena transferencia térmica (CPU {baseCpuMax:0.0} °C, desbalance {coreSpread:0.0} °C" +
                                   (baseHeatsink > 0 ? $", Δ disipador {coreToHeatsink:0.0} °C)." : ").");
        }

        // -------------------------------------------------------------
        // 2. EVALUATE FAN MECHANICAL HEALTH & DUST OBSTRUCTION
        // -------------------------------------------------------------
        int fanRiskPoints = 0;
        var fanReasons = new List<string>();

        foreach (var f in fans)
        {
            int peak = fanPeakRpm[f.Index];
            var steady = fanSteadySamples[f.Index];
            int jitter = steady.Count >= 2 ? steady.Max() - steady.Min() : 0;
            double ratioPct = (!f.UsesPercentageControl && f.MaxRpm > 0) ? (double)peak / f.MaxRpm * 100.0 : 100.0;

            string fSummary;
            if (!f.CanControl)
            {
                fSummary = $"Solo lectura ({peak} RPM) — BIOS bloquea prueba al 100%";
            }
            else if (!f.UsesPercentageControl && f.MaxRpm > 0)
            {
                fSummary = $"Pico: {peak} / {f.MaxRpm} RPM ({ratioPct:0.0}%) | Variación estable: ±{jitter} RPM";
                if (ratioPct < 84.0)
                {
                    fanRiskPoints += 3;
                    score -= 22;
                    fanReasons.Add($"'{f.Name}' solo alcanzó {ratioPct:0}% de sus RPM máximas ({peak}/{f.MaxRpm}): posible obstrucción severa o desgaste de rodamiento");
                }
                else if (ratioPct < 92.0)
                {
                    fanRiskPoints += 1;
                    score -= 10;
                    fanReasons.Add($"'{f.Name}' alcanzó {ratioPct:0}% de su máximo nominal ({peak}/{f.MaxRpm}): posible polvo frenando aspas");
                }

                if (jitter > 280)
                {
                    fanRiskPoints += 2;
                    score -= 12;
                    fanReasons.Add($"'{f.Name}' presentó oscilación mecánica de {jitter} RPM al 100%");
                }
            }
            else
            {
                fSummary = peak > 0 ? $"Pico PWM 100%: {peak} RPM | Variación: ±{jitter} RPM" : "PWM 100% aplicado (sin tacómetro RPM)";
            }

            report.FanResults.Add(new FanMechanicalAuditResult
            {
                FanName = f.Name,
                RatedMaxRpm = f.MaxRpm,
                PeakObservedRpm = peak,
                SteadyJitterRpm = jitter,
                MaxRpmRatioPct = Math.Round(ratioPct, 1),
                UsesPercentage = f.UsesPercentageControl,
                CanControl = f.CanControl,
                Summary = fSummary
            });
        }

        // Check airflow cooling effectiveness when CPU was warm & under low/moderate load
        if (fans.Any(f => f.CanControl) && baseCpuMax >= 52.0 && avgLoad < 35.0)
        {
            if (cpuDrop < 2.0 && (baseHeatsink <= 0 || heatsinkDrop < 1.5))
            {
                fanRiskPoints += 2;
                score -= 16;
                fanReasons.Add($"enfriamiento muy bajo al 100% (CPU bajó solo {cpuDrop:0.0} °C): posible polvo obstruyendo las aletas de cobre");
            }
            else if (cpuDrop < 4.5 && baseCpuMax >= 60.0)
            {
                fanRiskPoints += 1;
                score -= 8;
                fanReasons.Add($"enfriamiento moderado al 100% (caída de {cpuDrop:0.0} °C)");
            }
        }

        bool anyFanControllable = fans.Any(f => f.CanControl);
        bool anyFanTelemetry = fans.Any(f => fanPeakRpm.TryGetValue(f.Index, out int pk) && pk > 0);

        if (!anyFanControllable)
        {
            // ZERO FAKE DATA: without fan control (BIOS/EC locked) no airflow test was performed.
            report.FanCleanSeverity = AuditSeverity.NotEvaluated;
            report.FanCleanVerdictTitle = "NO EVALUABLE (BIOS OEM BLOQUEADO)";
            report.FanCleanEvidence = fans.Count == 0
                ? "El BIOS/EC de este equipo no expone ventiladores ni RPM a Windows, por lo que no se pudo realizar la prueba de flujo de aire al 100%. Este apartado no afecta al puntaje."
                : (anyFanTelemetry
                    ? "Se leyeron las RPM, pero el BIOS bloquea la prueba al 100%. No se puede medir obstrucción por polvo con fiabilidad. Este apartado no afecta al puntaje."
                    : "El BIOS bloquea el control y la lectura de RPM de los ventiladores. Este apartado no afecta al puntaje.");
            report.Recommendations.Add("Ventiladores no evaluables por software en este modelo: revisa visualmente que las rejillas de ventilación no tengan polvo acumulado una vez al año.");
        }
        else if (fanRiskPoints >= 3)
        {
            report.FanCleanSeverity = AuditSeverity.Urgent;
            report.FanCleanVerdictTitle = "LIMPIEZA / REVISIÓN URGENTE";
            report.FanCleanEvidence = "Se detectaron señales de obstrucción o desgaste mecánico: " + string.Join("; ", fanReasons) + ".";
            report.Recommendations.Add("Abrir el chasis, limpiar aletas de cobre y aspas con aire comprimido (sujetando las aspas para no dañar los rodamientos) y alcohol isopropílico.");
        }
        else if (fanRiskPoints >= 1)
        {
            report.FanCleanSeverity = AuditSeverity.Preventive;
            report.FanCleanVerdictTitle = "LIMPIEZA PREVENTIVA RECOMENDADA";
            report.FanCleanEvidence = "Ventiladores operativos con indicios leves de polvo: " + string.Join("; ", fanReasons) + ".";
            report.Recommendations.Add("Realizar limpieza preventiva de ventiladores y rejillas de salida de aire aprovechando el mantenimiento térmico.");
        }
        else
        {
            report.FanCleanSeverity = AuditSeverity.Healthy;
            report.FanCleanVerdictTitle = "VENTILADORES Y FLUJO ÓPTIMOS";
            report.FanCleanEvidence = $"Los ventiladores respondieron a su velocidad nominal y enfriaron {Math.Max(0, cpuDrop):0.0} °C en 16 s.";
        }

        if (report.Recommendations.Count == 0)
        {
            report.Recommendations.Add("Sistema térmico en excelente estado. Mantén activado el Watchdog Térmico de ObsidianFan Pro.");
        }

        report.OverallScore = Math.Clamp(score, 10, 100);
        return report;
    }

    private static double Median(List<double> values)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(v => v).ToList();
        int mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }

    private static PerformanceCounter? TryCreateCpuCounter()
    {
        try { return new PerformanceCounter("Processor", "% Processor Time", "_Total", true); }
        catch { return null; }
    }

    private static double ReadCpuLoad(PerformanceCounter? counter)
    {
        if (counter == null) return -1;
        try { return Math.Clamp(counter.NextValue(), 0, 100); }
        catch { return -1; }
    }

    private static double ReadCpuMaxTemp(IList<SensorItem> sensors)
    {
        var s = sensors.FirstOrDefault(x => x.Key == "CPU_MAX")
                ?? sensors.Where(x => !x.IsSectionHeader && x.Category == "CPU").OrderByDescending(x => x.TemperatureCelsius).FirstOrDefault();
        return s?.TemperatureCelsius ?? 0;
    }

    private static double ReadCpuAvgTemp(IList<SensorItem> sensors, double fallback)
    {
        var s = sensors.FirstOrDefault(x => x.Key == "CPU_AVG");
        return s != null && s.TemperatureCelsius > 0 ? s.TemperatureCelsius : fallback;
    }

    private static double ReadHeatsinkTemp(IList<SensorItem> sensors)
    {
        var hs = sensors.Where(x => x.Key is "Th1H" or "Th2H" or "Th0H" && x.TemperatureCelsius > 5).ToList();
        if (hs.Count > 0) return hs.Average(x => x.TemperatureCelsius);

        var prox = sensors.FirstOrDefault(x => x.Key == "TC0P" && x.TemperatureCelsius > 5);
        return prox?.TemperatureCelsius ?? 0;
    }

    private static double ReadCoreSpread(IList<SensorItem> sensors)
    {
        // Individual CPU cores (TC1C..TC8C on Apple, or individual LHM CPU Core sensors)
        var cores = sensors.Where(x => !x.IsSectionHeader && x.Category == "CPU" && x.Key != "CPU_MAX" && x.Key != "CPU_AVG" &&
                                       (x.Key.StartsWith("TC") && x.Key.Length == 4 && char.IsDigit(x.Key[2]) ||
                                        x.DisplayName.Contains("Core #", StringComparison.OrdinalIgnoreCase)))
                           .Select(x => x.TemperatureCelsius)
                           .Where(t => t > 5 && t < 125)
                           .ToList();

        if (cores.Count >= 2)
            return cores.Max() - cores.Min();

        return 0;
    }

    private static (int Whea18, int Throttle) QueryRecentWindowsThermalAndWheaEvents()
    {
        int whea = 0;
        int throttle = 0;

        try
        {
            // Last 14 days = 1209600000 ms
            string wheaQuery = "*[System[Provider[@Name='Microsoft-Windows-WHEA-Logger'] and (EventID=18) and TimeCreated[timediff(@SystemTime) <= 1209600000]]]";
            using var wheaReader = new EventLogReader(new EventLogQuery("System", PathType.LogName, wheaQuery));
            while (wheaReader.ReadEvent() is { } ev)
            {
                ev.Dispose();
                whea++;
                if (whea >= 200) break;
            }
        }
        catch { }

        try
        {
            string thrQuery = "*[System[Provider[@Name='Microsoft-Windows-Kernel-Processor-Power'] and (EventID=37) and TimeCreated[timediff(@SystemTime) <= 1209600000]]]";
            using var thrReader = new EventLogReader(new EventLogQuery("System", PathType.LogName, thrQuery));
            while (thrReader.ReadEvent() is { } ev)
            {
                ev.Dispose();
                throttle++;
                if (throttle >= 50) break;
            }
        }
        catch { }

        return (whea, throttle);
    }
}
