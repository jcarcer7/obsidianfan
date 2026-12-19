using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using ObsidianFan.Services;

namespace ObsidianFan.Views;

public partial class SystemHealthAuditDialog : Window
{
    private readonly SystemHealthAuditService _auditService = new();
    private CancellationTokenSource? _cts;
    private SystemHealthAuditReport? _lastReport;
    private bool _isRunning;

    public SystemHealthAuditDialog()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyWindowTitleBarTheme(this);
        Loaded += async (_, _) =>
        {
            ThemeManager.FitWindowToWorkArea(this, 0.92, 0.92);
            await RunAuditAsync();
        };
    }

    private async void BtnRescan_Click(object sender, RoutedEventArgs e)
    {
        await RunAuditAsync();
    }

    private async System.Threading.Tasks.Task RunAuditAsync()
    {
        if (_isRunning) return;
        _isRunning = true;
        _cts = new CancellationTokenSource();

        PanelResults.Visibility = Visibility.Collapsed;
        BadgeScore.Visibility = Visibility.Collapsed;
        BtnRescan.Visibility = Visibility.Collapsed;
        BtnExport.Visibility = Visibility.Collapsed;
        PanelRunning.Visibility = Visibility.Visible;
        BarProgress.Value = 5;

        var progress = new Progress<SystemHealthAuditProgress>(p =>
        {
            BarProgress.Value = p.PercentComplete;
            TxtPhaseTitle.Text = p.PhaseTitle;
            TxtLiveDetail.Text = p.DetailLine;
        });

        try
        {
            _lastReport = await _auditService.RunAuditAsync(progress, _cts.Token);
            RenderReport(_lastReport);
        }
        catch (OperationCanceledException)
        {
            // Closing window
        }
        catch (Exception ex)
        {
            PanelRunning.Visibility = Visibility.Collapsed;
            System.Windows.MessageBox.Show(this, $"Error durante la auditoría integral: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isRunning = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void RenderReport(SystemHealthAuditReport r)
    {
        PanelRunning.Visibility = Visibility.Collapsed;
        PanelResults.Visibility = Visibility.Visible;
        BadgeScore.Visibility = Visibility.Visible;
        BtnRescan.Visibility = Visibility.Visible;
        BtnExport.Visibility = Visibility.Visible;

        TxtOverallScore.Text = $"{r.OverallScore}/100";
        if (r.OverallScore >= 80)
        {
            BadgeScore.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(6, 78, 59));
            BadgeScore.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(16, 185, 129));
        }
        else if (r.OverallScore >= 55)
        {
            BadgeScore.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(66, 32, 6));
            BadgeScore.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(245, 158, 11));
        }
        else
        {
            BadgeScore.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(127, 29, 29));
            BadgeScore.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(239, 68, 68));
        }

        string uptimeStr = r.SystemUptime.HasValue ? $" | Encendido: {(int)r.SystemUptime.Value.TotalHours}h {r.SystemUptime.Value.Minutes}m" : "";
        TxtMachineSummary.Text = $"Equipo: {r.MachineModel} | CPU: {r.CpuName} ({r.CpuCores}C/{r.CpuLogicalProcessors}T) | SO: {r.OsCaption}{uptimeStr}";

        // 1. Storage & Volumes
        ApplySeverityColors(CardStorage, TxtStorageTitle, r.StorageSeverity);
        TxtStorageTitle.Text = r.StorageVerdictTitle;
        TxtStorageSummary.Text = r.StorageSummary;

        var diskSb = new StringBuilder();
        foreach (var d in r.Disks)
        {
            string life = d.RemainingLifePercent.HasValue ? $"Vida {d.RemainingLifePercent}%" : "Desgaste N/D";
            string temp = d.TemperatureC.HasValue ? $"{d.TemperatureC:0}°C" : "N/D";
            string poh = d.PowerOnHours.HasValue ? $"{d.PowerOnHours:N0}h" : "N/D";
            diskSb.AppendLine($"• [{d.BusType} {d.MediaType}] {d.Model} ({d.SizeGb:0} GB)");
            diskSb.AppendLine($"  {d.HealthStatusText} | {life} | {temp} | {poh}");
        }
        if (r.Volumes.Count > 0)
        {
            diskSb.AppendLine("Particiones:");
            foreach (var v in r.Volumes)
                diskSb.AppendLine($"  {v.Name} {v.FreeGb:0.0}/{v.TotalGb:0.0} GB libres ({v.UsedPercent:0}% usado)");
        }
        TxtStorageDetails.Text = diskSb.ToString().TrimEnd();

        // 2. Stability
        ApplySeverityColors(CardStability, TxtStabilityTitle, r.Stability.Severity);
        TxtStabilityTitle.Text = r.Stability.VerdictTitle;
        TxtStabilitySummary.Text = r.Stability.Summary;
        TxtStabilityDetails.Text =
            $"• Errores CPU/HW WHEA (18/19/47): {r.Stability.WheaHardwareErrors}\n" +
            $"• Apagones bruscos Kernel-Power 41: {r.Stability.KernelPower41Count}\n" +
            $"• Pantallazos azules (BugCheck 1001): {r.Stability.BsodBugCheckCount}\n" +
            $"• Errores de disco E/S (disk/nvme): {r.Stability.DiskIoErrors}";

        // 3. Battery
        ApplySeverityColors(CardBattery, TxtBatteryTitle, r.Battery.Severity);
        TxtBatteryTitle.Text = r.Battery.VerdictTitle;
        TxtBatterySummary.Text = r.Battery.Summary;
        if (r.Battery.HasBattery)
        {
            var batSb = new StringBuilder();
            if (r.Battery.ChargePercent.HasValue) batSb.AppendLine($"• Carga actual: {r.Battery.ChargePercent}%");
            if (r.Battery.DesignedCapacityMwh.HasValue && r.Battery.FullChargedCapacityMwh.HasValue)
                batSb.AppendLine($"• Capacidad: {r.Battery.FullChargedCapacityMwh} / {r.Battery.DesignedCapacityMwh} mWh");
            if (r.Battery.CycleCount.HasValue && r.Battery.CycleCount.Value > 0)
                batSb.AppendLine($"• Ciclos de carga: {r.Battery.CycleCount}");
            TxtBatteryDetails.Text = batSb.ToString().TrimEnd();
        }
        else
        {
            TxtBatteryDetails.Text = "• Equipo alimentado directamente por corriente alterna (AC).";
        }

        // 4. RAM & Power
        ApplySeverityColors(CardRamPower, TxtRamTitle, r.Memory.Severity);
        TxtRamTitle.Text = r.Memory.TotalRamGb > 0
            ? $"{r.Memory.TotalRamGb:0.0} GB RAM ({r.Memory.UsedPercent:0}% en uso)"
            : "Memoria RAM";
        string mods = r.Memory.ModuleSummaries.Count > 0 ? string.Join(" + ", r.Memory.ModuleSummaries) : "Módulos no expuestos";
        TxtRamDetails.Text = $"• Libre ahora: {r.Memory.FreeRamGb:0.0} GB\n• Módulos ({r.Memory.ModuleCount}): {mods}";

        string acStr = (r.PowerProfile.ProcThrottleMinAc.HasValue || r.PowerProfile.ProcThrottleMaxAc.HasValue)
            ? $"{r.PowerProfile.ProcThrottleMinAc?.ToString() ?? "N/D"}% / {r.PowerProfile.ProcThrottleMaxAc?.ToString() ?? "N/D"}%"
            : "N/D";
        string dcStr = (r.PowerProfile.ProcThrottleMinDc.HasValue || r.PowerProfile.ProcThrottleMaxDc.HasValue)
            ? $"{r.PowerProfile.ProcThrottleMinDc?.ToString() ?? "N/D"}% / {r.PowerProfile.ProcThrottleMaxDc?.ToString() ?? "N/D"}%"
            : "N/D";
        TxtPowerDetails.Text =
            $"• Plan de energía: {r.PowerProfile.ActivePlanName}\n" +
            $"• CPU AC (Mín / Máx): {acStr}\n" +
            $"• CPU Batería (Mín / Máx): {dcStr}";

        // 5. Motherboard & BIOS
        var bp = r.BoardAndPsu;
        ApplySeverityColors(CardMotherboard, TxtBoardTitle, bp.BoardSeverity);
        TxtBoardTitle.Text = bp.BoardVerdictTitle;
        TxtBoardSummary.Text = bp.BoardSummary;
        var boardSb = new StringBuilder();
        string boardName = $"{bp.BoardManufacturer} {bp.BoardProduct}".Trim();
        if (!string.IsNullOrEmpty(boardName)) boardSb.AppendLine($"• Placa: {boardName}");
        string biosAge = bp.BiosReleaseDate.HasValue ? $"{bp.BiosReleaseDate:yyyy-MM-dd} · {bp.BiosAgeYears:0.0} años" : "N/D";
        boardSb.AppendLine($"• BIOS: {bp.BiosVersion} ({biosAge})");
        boardSb.AppendLine($"• Errores PCIe/Bus WHEA-17 (30 d): {bp.Whea17PcieBusErrors}");
        if (bp.VbatVolts.HasValue) boardSb.AppendLine($"• Pila CMOS (VBAT): {bp.VbatVolts:0.00} V");
        if (bp.MaxBoardTempC.HasValue) boardSb.AppendLine($"• Temp. placa/VRM: {bp.MaxBoardTempC:0.0} °C ({bp.MaxBoardTempSensorName})");
        TxtBoardDetails.Text = boardSb.ToString().TrimEnd();

        // 6. Power Supply / ATX Voltages
        ApplySeverityColors(CardPsu, TxtPsuTitle, bp.PsuSeverity);
        TxtPsuTitle.Text = bp.PsuVerdictTitle;
        TxtPsuSummary.Text = bp.PsuSummary;
        var psuSb = new StringBuilder();
        if (bp.AtxRails.Count > 0)
        {
            foreach (var rail in bp.AtxRails)
            {
                string status = rail.OutOfSpec ? "[FUERA DE NORMA]" : "[OK]";
                psuSb.AppendLine($"• {rail.Name,-5}: {rail.Volts:0.000} V {status}");
            }
        }
        else if (bp.BatteryVoltageV.HasValue)
        {
            psuSb.AppendLine($"• Voltaje DC batería: {bp.BatteryVoltageV:0.00} V");
            if (bp.BatteryChargeRateMw.HasValue) psuSb.AppendLine($"• Tasa carga: {bp.BatteryChargeRateMw / 1000.0:0.0} W");
            if (bp.BatteryDischargeRateMw.HasValue) psuSb.AppendLine($"• Tasa descarga: {bp.BatteryDischargeRateMw / 1000.0:0.0} W");
        }
        else
        {
            psuSb.AppendLine("• Sensores ATX (+12V/+5V/+3.3V): no expuestos por BIOS OEM");
            psuSb.AppendLine($"• Correlación Kernel-Power 41 sin BSOD: {(bp.SuspectedPowerDropPattern ? "ALERTA" : "Sin cortes")}");
        }
        TxtPsuDetails.Text = psuSb.ToString().TrimEnd();

        // 7. Recommendations
        TxtRecommendations.Text = string.Join("\n\n", r.Recommendations.Select((rec, i) => $"{i + 1}. {rec}"));
    }

    private static void ApplySeverityColors(System.Windows.Controls.Border card, System.Windows.Controls.TextBlock title, AuditSeverity sev)
    {
        switch (sev)
        {
            case AuditSeverity.Urgent:
                title.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(248, 113, 113));
                card.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(220, 38, 38));
                break;
            case AuditSeverity.Preventive:
                title.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(251, 191, 36));
                card.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(217, 119, 6));
                break;
            case AuditSeverity.NotEvaluated:
                title.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184));
                card.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(100, 116, 139));
                break;
            default:
                title.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(52, 211, 153));
                card.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(16, 185, 129));
                break;
        }
    }

    private void BtnExport_Click(object sender, RoutedEventArgs e)
    {
        if (_lastReport == null) return;

        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Exportar Informe de Auditoría Integral de Hardware y Discos",
            FileName = $"ObsidianFan_Auditoria_Hardware_{DateTime.Now:yyyyMMdd_HHmm}.txt",
            Filter = "Archivo de texto (*.txt)|*.txt"
        };

        if (dlg.ShowDialog(this) == true)
        {
            try
            {
                File.WriteAllText(dlg.FileName, _lastReport.ToFormattedTextReport(), Encoding.UTF8);
                System.Windows.MessageBox.Show(this, $"Informe guardado correctamente en:\n{dlg.FileName}",
                    "Informe exportado", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(this, $"No se pudo guardar el informe: {ex.Message}",
                    "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        _cts?.Cancel();
    }
}
