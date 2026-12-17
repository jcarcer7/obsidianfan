using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using ObsidianFan.Models;
using ObsidianFan.Services;

namespace ObsidianFan.Views;

public partial class ThermalAuditDialog : Window
{
    private readonly SmcHardwareService _hardware;
    private readonly IList<FanItem> _fans;
    private readonly IList<SensorItem> _sensors;
    private readonly AppPreferences _prefs;
    private readonly ThermalAuditService _auditService = new();

    private CancellationTokenSource? _cts;
    private ThermalAuditReport? _lastReport;
    private bool _isRunning;

    public ThermalAuditDialog(
        SmcHardwareService hardware,
        IList<FanItem> fans,
        IList<SensorItem> sensors,
        AppPreferences prefs)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyWindowTitleBarTheme(this);
        Loaded += (_, _) => ThemeManager.FitWindowToWorkArea(this, 0.90, 0.90);

        _hardware = hardware;
        _fans = fans;
        _sensors = sensors;
        _prefs = prefs;
    }

    private async void BtnStartAudit_Click(object sender, RoutedEventArgs e)
    {
        if (!_hardware.IsConnected)
        {
            System.Windows.MessageBox.Show(this, "Se necesita conexión activa al hardware para ejecutar la auditoría térmica.",
                "Sin conexión", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_hardware.IsReadOnlyDueToConflict)
        {
            System.Windows.MessageBox.Show(this, "Cierra primero el otro controlador de ventiladores externo para realizar la prueba activa de flujo de aire.",
                "Modo solo lectura", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _isRunning = true;
        _cts = new CancellationTokenSource();

        PanelIntro.Visibility = Visibility.Collapsed;
        PanelResults.Visibility = Visibility.Collapsed;
        BadgeScore.Visibility = Visibility.Collapsed;
        BtnRetryAudit.Visibility = Visibility.Collapsed;
        BtnExportAudit.Visibility = Visibility.Collapsed;
        PanelRunning.Visibility = Visibility.Visible;
        BarAuditProgress.Value = 0;

        var progress = new Progress<ThermalAuditProgress>(p =>
        {
            BarAuditProgress.Value = p.PercentComplete;
            TxtPhaseTitle.Text = p.PhaseTitle;
            TxtLiveTelemetry.Text = p.LiveTelemetryLine;
        });

        try
        {
            _lastReport = await _auditService.RunAuditAsync(_hardware, _fans, _sensors, _prefs, progress, _cts.Token);
            RenderReport(_lastReport);
        }
        catch (OperationCanceledException)
        {
            PanelRunning.Visibility = Visibility.Collapsed;
            PanelIntro.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            PanelRunning.Visibility = Visibility.Collapsed;
            PanelIntro.Visibility = Visibility.Visible;
            System.Windows.MessageBox.Show(this, $"Error durante la auditoría: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isRunning = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void RenderReport(ThermalAuditReport r)
    {
        PanelRunning.Visibility = Visibility.Collapsed;
        PanelResults.Visibility = Visibility.Visible;
        BadgeScore.Visibility = Visibility.Visible;
        BtnRetryAudit.Visibility = Visibility.Visible;
        BtnExportAudit.Visibility = Visibility.Visible;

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

        // Paste Verdict
        ApplySeverityColors(CardPasteVerdict, TxtPasteVerdictTitle, r.PasteSeverity);
        TxtPasteVerdictTitle.Text = r.PasteVerdictTitle;
        TxtPasteEvidence.Text = r.PasteEvidence;
        TxtPasteMetrics.Text =
            $"• Carga CPU base: {r.BaselineCpuLoadPct:0.0}%\n" +
            $"• CPU Hotspot: {r.BaselineCpuMaxC:0.0} °C → {r.EndCpuMaxC:0.0} °C\n" +
            $"• Desbalance entre núcleos: {r.CoreSpreadDeltaC:0.0} °C\n" +
            (r.BaselineHeatsinkC > 0 ? $"• Δ Silicio vs Disipador: {r.CoreToHeatsinkDeltaC:0.0} °C\n" : "") +
            $"• Alertas CPU WHEA-18 (14 días): {r.RecentWhea18Count}";

        // Fan Verdict
        ApplySeverityColors(CardFanVerdict, TxtFanVerdictTitle, r.FanCleanSeverity);
        TxtFanVerdictTitle.Text = r.FanCleanVerdictTitle;
        TxtFanEvidence.Text = r.FanCleanEvidence;
        string fanLines = string.Join("\n", r.FanResults.Select(f => $"• {f.FanName}: {f.Summary}"));
        TxtFanMetrics.Text = r.FanCleanSeverity == AuditSeverity.NotEvaluated
            ? (string.IsNullOrEmpty(fanLines) ? "• Prueba de flujo al 100%: no realizada (BIOS bloquea)" : fanLines)
            : $"• Enfriamiento CPU al 100%: -{Math.Max(0, r.CpuTempDropC):0.0} °C\n" +
              (r.BaselineHeatsinkC > 0 ? $"• Enfriamiento disipador: -{Math.Max(0, r.HeatsinkTempDropC):0.0} °C\n" : "") +
              fanLines;

        // Recommendations
        TxtRecommendations.Text = string.Join("\n\n", r.Recommendations.Select((rec, idx) => $"{idx + 1}. {rec}"));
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
                title.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248));
                card.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(14, 116, 144));
                break;
            default:
                title.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(52, 211, 153));
                card.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(16, 185, 129));
                break;
        }
    }

    private void BtnCancelAudit_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    private void BtnExportAudit_Click(object sender, RoutedEventArgs e)
    {
        if (_lastReport == null) return;

        string path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            $"ObsidianFanPro_AuditoriaTermica_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
        try
        {
            File.WriteAllText(path, _lastReport.ToFormattedTextReport());
            System.Windows.MessageBox.Show(this, $"Informe de Auditoría Térmica guardado en:\n{path}",
                "Informe exportado", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, $"No se pudo guardar el informe: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning) _cts?.Cancel();
        Close();
    }

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        if (_isRunning) _cts?.Cancel();
    }
}
