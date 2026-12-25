using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using ObsidianFan.Models;
using ObsidianFan.Services;
using ObsidianFan.Views;
using Forms = System.Windows.Forms;

namespace ObsidianFan;

public partial class MainWindow : Window
{
    private const string PresetCore0Protection = "Protección Core 0 (Recomendado)";
    private const string PresetAuto = "Automática";
    private const string PresetFullBlast = "Máxima potencia";
    private const string PresetCustom = "Personalizada";

    private readonly SmcHardwareService _smcService;
    private readonly PreferencesService _prefsService;
    private readonly AppPreferences _prefs;
    private readonly DispatcherTimer _pollTimer;

    private Forms.NotifyIcon? _notifyIcon;
    private System.Drawing.Icon? _currentTrayIcon;
    private bool _isExplicitExit;
    private bool _cleanedUp;
    private System.Threading.EventWaitHandle? _exitSignal;
    private System.Threading.RegisteredWaitHandle? _exitWaitHandle;
    private bool _suppressPresetComboEvent;
    private bool _suppressThemeComboEvent;
    private bool _suppressZoomComboEvent;
    private bool _suppressLanguageComboEvent;
    private bool _lastEmergencyState;
    private string _activeSensorFilter = "ALL";
    private Forms.PowerLineStatus _lastPowerLineStatus;
    private readonly Queue<double> _cpuHistory = new();
    private readonly Queue<double> _gpuHistory = new();
    private const int MaxChartSamples = 60;

    public ObservableCollection<FanItem> Fans { get; } = new();
    public ObservableCollection<SensorItem> Sensors { get; } = new();

    private bool _lastKnownIsPro;
    private int _lastTrialDays = -1;

    public MainWindow()
    {
        InitializeComponent();

        _prefsService = new PreferencesService();
        _prefs = _prefsService.Load();

        string startupTheme = EditionConfig.IsPro ? _prefs.ThemeName : "Claro";
        ThemeManager.ApplyTheme(startupTheme);
        SourceInitialized += (_, _) => ThemeManager.ApplyWindowTitleBarTheme(this);
        Loaded += (_, _) =>
        {
            ThemeManager.FitWindowToWorkArea(this, 0.94, 0.92);
            UpdateResponsiveLayout();
        };

        _smcService = new SmcHardwareService();
        _lastPowerLineStatus = Forms.SystemInformation.PowerStatus.PowerLineStatus;

        Title = $"{EditionConfig.ProductName} — Dashboard Térmico Universal";
        TxtBrandTitle.Text = EditionConfig.ProductName;
        TxtBrandSubtitle.Text = _smcService.DisplayMachineName;
        PanelLiveChart.Visibility = EditionConfig.IsPro ? Visibility.Visible : Visibility.Collapsed;
        PanelCommunityProBanner.Visibility = EditionConfig.IsPaidPro ? Visibility.Collapsed : Visibility.Visible;
        _lastKnownIsPro = EditionConfig.IsPro;
        _lastTrialDays = EditionConfig.TrialDaysRemaining;
        if (!EditionConfig.IsPro)
        {
            BtnThermalAudit.Content = "✦ Auditoría Térmica (Pro)...";
        }

        InitializeLanguageSelector();
        InitializeThemeSelector();
        InitializeZoomSelector();
        InitializeHardwareCollections();
        InitializePresetSelector();
        ApplyLanguageToUi();

        // If first launch with no saved custom fan states and default protection preset selected, actually apply it!
        if (_prefs.LastFanStates.Count == 0 && _smcService.IsConnected && _prefs.ActivePresetName == PresetCore0Protection)
        {
            ApplyBuiltInPreset(PresetCore0Protection);
        }

        InitializeSystemTray();
        ApplyPreferencesToView();

        SystemEvents.PowerModeChanged += SystemEvents_PowerModeChanged;
        SystemEvents.SessionEnding += SystemEvents_SessionEnding;

        // Register named Local\ event so installer/uninstaller can request a clean shutdown
        // that restores hardware fans to Auto instead of triggering MinimizeToTrayOnClose.
        try
        {
            _exitSignal = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.ManualReset, App.ExitRequestEventName);
            _exitWaitHandle = System.Threading.ThreadPool.RegisterWaitForSingleObject(
                _exitSignal,
                (_, _) => Dispatcher.BeginInvoke(() => ExitApplication(restoreHardware: true)),
                null,
                -1,
                executeOnlyOnce: true);
        }
        catch { }

        _pollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(Math.Clamp(_prefs.PollIntervalMs, 1000, 5000))
        };
        _pollTimer.Tick += PollTimer_Tick;

        RunTelemetryCycle();
        _pollTimer.Start();

        string[] args = Environment.GetCommandLineArgs();
        if (args.Any(a => a.Equals("/minimized", StringComparison.OrdinalIgnoreCase) || a.Equals("--minimized", StringComparison.OrdinalIgnoreCase)))
        {
            WindowState = WindowState.Minimized;
            Loaded += (_, _) => Hide();
        }

        // One-time friendly prompt when the 14-day Pro trial has ended (never blocks the app).
        Loaded += (_, _) => Dispatcher.BeginInvoke(new Action(ShowTrialEndedPromptIfNeeded), DispatcherPriority.ApplicationIdle);
    }

    public void SafeEmergencyHardwareRestore()
    {
        try { _smcService.SafeRestoreHardwareAutoOnShutdown(Fans); } catch { }
    }

    private void InitializeHardwareCollections()
    {
        Fans.Clear();
        foreach (var fan in _smcService.InitializeFans())
        {
            var saved = _prefs.LastFanStates.FirstOrDefault(s => s.FanIndex == fan.Index);
            if (saved != null && fan.IsHardwareConnected && fan.CanControl)
            {
                fan.ControlType = saved.ControlType;
                fan.ConstantRpmValue = saved.ConstantRpmValue > 0 ? saved.ConstantRpmValue : fan.ConstantRpmValue;
                fan.LinkedSensorKey = saved.LinkedSensorKey;
                fan.LinkedSensorName = saved.LinkedSensorName;
                fan.MinTempThreshold = saved.MinTempThreshold;
                fan.MaxTempThreshold = saved.MaxTempThreshold;
            }
            Fans.Add(fan);
        }

        ReloadSensorsList();

        ItemsFans.ItemsSource = Fans;
        ListSensors.ItemsSource = Sensors;
        ApplySensorCategoryFilter();
        UpdateHardwareStatusBanners();
    }

    private void ReloadSensorsList()
    {
        Sensors.Clear();
        foreach (var sensor in _smcService.InitializeSensors(_prefs.ShowDriveTemperatures))
        {
            sensor.UseFahrenheit = _prefs.UseFahrenheit;
            sensor.UsePreciseTemp = _prefs.PreciseTemperature;
            Sensors.Add(sensor);
        }
        ApplySensorCategoryFilter();
    }

    private void BtnSensorFilter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string tag)
        {
            _activeSensorFilter = tag;
            UpdateFilterButtonStyles();
            ApplySensorCategoryFilter();
        }
    }

    private void UpdateFilterButtonStyles()
    {
        var primary = (Style)FindResource("PrimaryButtonStyle");
        var normal = (Style)FindResource("ObsidianButtonStyle");

        BtnFilterAll.Style = _activeSensorFilter == "ALL" ? primary : normal;
        BtnFilterCpu.Style = _activeSensorFilter == "CPU" ? primary : normal;
        BtnFilterGpu.Style = _activeSensorFilter == "GPU" ? primary : normal;
        BtnFilterSys.Style = _activeSensorFilter == "SYS" ? primary : normal;
    }

    private void ApplySensorCategoryFilter()
    {
        var view = CollectionViewSource.GetDefaultView(Sensors);
        if (view == null) return;

        view.Filter = obj =>
        {
            if (obj is not SensorItem s) return false;
            if (_activeSensorFilter == "ALL") return true;
            if (s.IsSectionHeader) return false;

            return _activeSensorFilter switch
            {
                "CPU" => s.Category == "CPU",
                "GPU" => s.Category == "GPU",
                "SYS" => s.Category is "SMC" or "Disk" or "Battery",
                _ => true
            };
        };
        view.Refresh();
    }

    private void InitializeLanguageSelector()
    {
        _suppressLanguageComboEvent = true;
        LocalizationService.SetLanguage(_prefs.LanguageCode);
        ComboLanguage.ItemsSource = LocalizationService.AvailableLanguages;
        ComboLanguage.SelectedItem = LocalizationService.AvailableLanguages
            .FirstOrDefault(l => l.Code == LocalizationService.CurrentLanguage)
            ?? LocalizationService.AvailableLanguages[0];
        _suppressLanguageComboEvent = false;
    }

    private void ComboLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressLanguageComboEvent || ComboLanguage.SelectedItem is not LanguageOption chosen)
            return;

        _prefs.LanguageCode = chosen.Code;
        LocalizationService.SetLanguage(chosen.Code);
        ApplyLanguageToUi();
        UpdateDashboardKpiCards();
        RebuildTrayContextMenu();
        _prefsService.Save(_prefs);
    }

    private void ApplyLanguageToUi()
    {
        Title = $"{EditionConfig.ProductName} — {LocalizationService.T("win_title_suffix")}";
        LblProfile.Text = LocalizationService.T("lbl_profile");
        BtnSavePreset.Content = LocalizationService.T("btn_save");
        BtnDeletePreset.Content = LocalizationService.T("btn_delete");
        BtnResetAuto.Content = LocalizationService.T("btn_auto");

        LblKpiCpu.Text = LocalizationService.T("kpi_cpu");
        LblKpiGpu.Text = LocalizationService.T("kpi_gpu");
        LblKpiFan.Text = LocalizationService.T("kpi_fan");
        LblKpiWatchdog.Text = LocalizationService.T("kpi_watchdog");

        LblFansHeader.Text = LocalizationService.T("hdr_fans");
        LblSensorsHeader.Text = LocalizationService.T("hdr_sensors");
        BtnFilterAll.Content = LocalizationService.T("flt_all");
        BtnFilterCpu.Content = LocalizationService.T("flt_cpu");
        BtnFilterGpu.Content = LocalizationService.T("flt_gpu");
        BtnFilterSys.Content = LocalizationService.T("flt_sys");

        LblChartTitle.Text = LocalizationService.T("chart_title");
        BtnFullBlastAll.Content = LocalizationService.T("btn_fullblast");
        BtnTray.Content = LocalizationService.T("btn_tray");
        BtnPrefs.Content = LocalizationService.T("btn_prefs");
        BtnThermalAudit.Content = EditionConfig.IsPro
            ? LocalizationService.T("btn_audit_pro")
            : LocalizationService.T("btn_audit_locked");
        BtnSystemAudit.Content = EditionConfig.IsPro
            ? LocalizationService.T("btn_sys_audit_pro")
            : LocalizationService.T("btn_sys_audit_locked");
        BtnDiagReport.Content = LocalizationService.T("btn_diag");
        BtnAbout.Content = LocalizationService.T("btn_about");

        ApplyTrialBanner();
        BtnEmptyRunAudit.Content = LocalizationService.T("btn_run_audit");
    }

    /// <summary>Bottom-left banner: trial countdown while the 14-day Pro trial is active, otherwise the Community upsell.</summary>
    private void ApplyTrialBanner()
    {
        PanelCommunityProBanner.Visibility = EditionConfig.IsPaidPro ? Visibility.Collapsed : Visibility.Visible;
        if (EditionConfig.IsPaidPro) return;

        if (EditionConfig.IsTrial)
        {
            BtnActivateProBanner.Content = LocalizationService.T("btn_activate_buy");
            TxtComBannerTitle.Text = string.Format(LocalizationService.T("banner_trial_title"), EditionConfig.TrialDaysRemaining);
            TxtComBannerTitle.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "AccentBlueBrush");
            TxtComBannerDesc.Text = LocalizationService.T("banner_trial_desc");
        }
        else
        {
            BtnActivateProBanner.Content = LocalizationService.T("btn_activate_pro");
            TxtComBannerTitle.Text = LocalizationService.T("banner_com_title");
            TxtComBannerTitle.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "TextPrimaryBrush");
            TxtComBannerDesc.Text = LocalizationService.T("banner_com_desc");
        }
    }

    private void ShowTrialEndedPromptIfNeeded()
    {
        if (EditionConfig.IsPaidPro || !IsVisible || WindowState == WindowState.Minimized) return;
        if (!LicenseService.ShouldShowTrialEndedPrompt) return;

        LicenseService.MarkTrialEndedPromptShown();
        var dlg = new TrialEndedDialog { Owner = this };
        dlg.ShowDialog();

        switch (dlg.Choice)
        {
            case TrialEndedChoice.Buy:
                EditionConfig.OpenProUpgradePage();
                OpenLicenseDialog();
                break;
            case TrialEndedChoice.EnterKey:
                OpenLicenseDialog();
                break;
        }
    }

    /// <summary>Detects (every telemetry tick) when the trial ends mid-session or the day counter changes.</summary>
    private void CheckEditionTransition()
    {
        bool nowPro = EditionConfig.IsPro;
        if (nowPro != _lastKnownIsPro)
        {
            _lastKnownIsPro = nowPro;
            _lastTrialDays = EditionConfig.TrialDaysRemaining;
            ApplyEditionStateToUi();
            ShowTrialEndedPromptIfNeeded();
            return;
        }

        int days = EditionConfig.TrialDaysRemaining;
        if (days != _lastTrialDays)
        {
            _lastTrialDays = days;
            ApplyTrialBanner();
        }
    }

    private void InitializeThemeSelector()
    {
        _suppressThemeComboEvent = true;
        if (EditionConfig.IsPro)
        {
            ComboTheme.ItemsSource = ThemeManager.AvailableThemes;
            ComboTheme.SelectedItem = ThemeManager.CurrentTheme;
        }
        else
        {
            ComboTheme.ItemsSource = ThemeManager.AvailableThemes
                .Select(t => t == ThemeManager.ThemeLight ? t : $"{t} (Pro)")
                .ToArray();
            ComboTheme.SelectedItem = ThemeManager.ThemeLight;
        }
        _suppressThemeComboEvent = false;
    }

    private void InitializeZoomSelector()
    {
        _suppressZoomComboEvent = true;
        var zoomOptions = new[] { "100%", "115%", "130%" };
        ComboZoom.ItemsSource = zoomOptions;
        int savedScale = _prefs.UiScalePercent is 115 or 130 ? _prefs.UiScalePercent : 100;
        ComboZoom.SelectedItem = $"{savedScale}%";
        ApplyUiScale(savedScale);
        _suppressZoomComboEvent = false;
    }

    private void ComboZoom_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressZoomComboEvent || ComboZoom.SelectedItem is not string chosen)
            return;

        int pct = chosen switch
        {
            "130%" => 130,
            "115%" => 115,
            _ => 100
        };
        _prefs.UiScalePercent = pct;
        ApplyUiScale(pct);
        _prefsService.Save(_prefs);
    }

    private void ApplyUiScale(int percent)
    {
        double factor = Math.Clamp(percent, 100, 140) / 100.0;
        RootUiScale.ScaleX = factor;
        RootUiScale.ScaleY = factor;
        UpdateResponsiveLayout();
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateResponsiveLayout();

    private void UpdateResponsiveLayout()
    {
        if (GridKpiCards == null) return;
        double scale = RootUiScale.ScaleX > 0 ? RootUiScale.ScaleX : 1.0;
        double effectiveWidth = ActualWidth / scale;

        // Automatically switch 4 KPI cards from 4-column row to clean 2x2 grid on smaller laptops or high Zoom
        GridKpiCards.Columns = effectiveWidth < 860 ? 2 : 4;
    }

    private void ComboTheme_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressThemeComboEvent || ComboTheme.SelectedItem is not string chosenTheme)
            return;

        if (!EditionConfig.IsPro && chosenTheme != "Claro")
        {
            _suppressThemeComboEvent = true;
            ComboTheme.SelectedItem = "Claro";
            _suppressThemeComboEvent = false;
            ShowProFeatureNotice("5 Temas Oscuros OLED (Negro Profundo, Obsidiana Oro, Esmeralda, Azul Cobalto y Medianoche)");
            return;
        }

        _prefs.ThemeName = chosenTheme;
        ThemeManager.ApplyTheme(chosenTheme);
        UpdateHardwareStatusBanners();
        _prefsService.Save(_prefs);
    }

    private void UpdateHardwareStatusBanners()
    {
        bool connected = _smcService.IsConnected;
        bool conflict = _smcService.IsReadOnlyDueToConflict;
        bool emergency = _smcService.IsEmergencyProtectionActive;
        bool dark = ThemeManager.IsDarkTheme;

        int controllable = Fans.Count(f => f.IsControllable);
        bool needsPawnIoOnPc = connected && !_smcService.IsAppleHardware && _smcService.NeedsPawnIoInstall;

        TxtFanCountBadge.Text = connected
            ? $"{Fans.Count} detectados ({controllable} controlables)"
            : "Sin acceso a hardware";

        TxtFooterDriver.Text = _smcService.StatusSummary;
        bool canControlAnyFan = connected && !conflict && controllable > 0;
        BtnFullBlastAll.IsEnabled = canControlAnyFan;
        BtnResetAuto.IsEnabled = canControlAnyFan;
        ComboPresets.IsEnabled = canControlAnyFan;
        BtnSavePreset.IsEnabled = canControlAnyFan;
        if (!canControlAnyFan)
            BtnDeletePreset.IsEnabled = false;

        // Show clear tooltip even on disabled controls so users always know WHY fan profiles are locked
        System.Windows.Controls.ToolTipService.SetShowOnDisabled(ComboPresets, true);
        System.Windows.Controls.ToolTipService.SetShowOnDisabled(BtnSavePreset, true);
        System.Windows.Controls.ToolTipService.SetShowOnDisabled(BtnResetAuto, true);
        System.Windows.Controls.ToolTipService.SetShowOnDisabled(BtnFullBlastAll, true);

        string? lockReason = null;
        if (!canControlAnyFan)
        {
            if (conflict)
                lockReason = "Bloqueado: hay otro controlador de ventiladores activo en el sistema (modo solo lectura para evitar conflictos).";
            else if (needsPawnIoOnPc)
                lockReason = "Deshabilitado: instala el controlador firmado PawnIO para habilitar la lectura y control de hardware.";
            else if (!connected)
                lockReason = "Deshabilitado: sin conexión activa al controlador de hardware.";
            else
                lockReason = $"Deshabilitado: el BIOS / controlador EC de {_smcService.DisplayMachineName} bloquea el control manual de ventiladores (modo solo monitoreo honesto).";
        }

        ComboPresets.ToolTip = lockReason ?? "Selecciona un perfil de ventilación (Protección Core 0, Automática, Máxima potencia o personalizado)";
        BtnSavePreset.ToolTip = lockReason ?? "Guardar la configuración actual de ventiladores como perfil personalizado";
        BtnResetAuto.ToolTip = lockReason ?? "Devolver todos los ventiladores al control automático del sistema";
        BtnFullBlastAll.ToolTip = lockReason ?? "Acelerar todos los ventiladores controlables al 100%";

        // Show informative EmptyFansPanel instead of a giant blank box when 0 fans exist
        if (Fans.Count == 0)
        {
            EmptyFansPanel.Visibility = Visibility.Visible;
            if (_smcService.NeedsPawnIoInstall)
            {
                TxtEmptyFansTitle.Text = "Controlador firmado PawnIO no instalado";
                TxtEmptyFansDesc.Text = "Windows 11 (HVCI) bloquea la lectura de temperaturas del CPU, placa base y ventiladores sin el driver oficial PawnIO. Instálalo en 1 clic para desbloquear todos los sensores reales de este equipo.";
                BtnEmptyInstallPawnIo.Visibility = Visibility.Visible;
                BtnEmptyRunAudit.Visibility = Visibility.Collapsed;
            }
            else
            {
                TxtEmptyFansTitle.Text = "Modo Monitorización Térmica Activo";
                TxtEmptyFansDesc.Text = $"El BIOS / controlador EC de {_smcService.DisplayMachineName} no expone control PWM externo para sus ventiladores. ObsidianFan Pro supervisa tus temperaturas reales y puedes ejecutar la Auditoría Térmica.";
                BtnEmptyInstallPawnIo.Visibility = Visibility.Collapsed;
                BtnEmptyRunAudit.Visibility = Visibility.Visible;
            }
        }
        else
        {
            EmptyFansPanel.Visibility = Visibility.Collapsed;
        }

        BannerMissingPawnIo.Visibility = needsPawnIoOnPc ? Visibility.Visible : Visibility.Collapsed;

        if (!connected)
        {
            BadgeHardwareStatus.Background = new SolidColorBrush(dark ? System.Windows.Media.Color.FromRgb(69, 10, 10) : System.Windows.Media.Color.FromRgb(254, 242, 242));
            BadgeHardwareStatus.BorderBrush = new SolidColorBrush(dark ? System.Windows.Media.Color.FromRgb(220, 38, 38) : System.Windows.Media.Color.FromRgb(252, 165, 165));
            DotStatus.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(248, 113, 113));
            TxtHeaderModel.Foreground = new SolidColorBrush(dark ? System.Windows.Media.Color.FromRgb(254, 226, 226) : System.Windows.Media.Color.FromRgb(153, 27, 27));
            TxtHeaderModel.Text = "Sin conexión";

            BannerDisconnected.Visibility = Visibility.Visible;
            TxtDisconnectReason.Text = _smcService.DisconnectReason;
            bool isAdmin = SystemIntegrationService.IsRunningAsAdministrator();
            BtnRestartAdmin.Visibility = isAdmin ? Visibility.Collapsed : Visibility.Visible;
            BtnInstallPawnIo.Visibility = (isAdmin && _smcService.NeedsPawnIoInstall) ? Visibility.Visible : Visibility.Collapsed;
        }
        else if (conflict || needsPawnIoOnPc)
        {
            BadgeHardwareStatus.Background = new SolidColorBrush(dark ? System.Windows.Media.Color.FromRgb(66, 32, 6) : System.Windows.Media.Color.FromRgb(255, 251, 235));
            BadgeHardwareStatus.BorderBrush = new SolidColorBrush(dark ? System.Windows.Media.Color.FromRgb(217, 119, 6) : System.Windows.Media.Color.FromRgb(252, 211, 77));
            DotStatus.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(251, 191, 36));
            TxtHeaderModel.Foreground = new SolidColorBrush(dark ? System.Windows.Media.Color.FromRgb(254, 243, 199) : System.Windows.Media.Color.FromRgb(146, 64, 14));
            TxtHeaderModel.Text = conflict ? "Solo lectura" : "Falta PawnIO";

            BannerDisconnected.Visibility = Visibility.Collapsed;
        }
        else
        {
            BadgeHardwareStatus.Background = new SolidColorBrush(dark ? System.Windows.Media.Color.FromRgb(6, 78, 59) : System.Windows.Media.Color.FromRgb(236, 253, 245));
            BadgeHardwareStatus.BorderBrush = new SolidColorBrush(dark ? System.Windows.Media.Color.FromRgb(16, 185, 129) : System.Windows.Media.Color.FromRgb(110, 231, 183));
            DotStatus.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(52, 211, 153));
            TxtHeaderModel.Foreground = new SolidColorBrush(dark ? System.Windows.Media.Color.FromRgb(236, 253, 245) : System.Windows.Media.Color.FromRgb(6, 95, 70));
            TxtHeaderModel.Text = _smcService.ProtocolName;

            BannerDisconnected.Visibility = Visibility.Collapsed;
        }

        BannerConflict.Visibility = (connected && conflict) ? Visibility.Visible : Visibility.Collapsed;

        if (emergency)
        {
            BannerEmergency.Visibility = Visibility.Visible;
            TxtEmergencyMessage.Text = $"▲ {_smcService.EmergencyReason}";
        }
        else
        {
            BannerEmergency.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateDashboardKpiCards()
    {
        // KPI 1: CPU Hotspot & Average
        var cpuMax = Sensors.FirstOrDefault(s => s.Key == "CPU_MAX")
                     ?? Sensors.FirstOrDefault(s => s.Category == "CPU");
        var cpuAvg = Sensors.FirstOrDefault(s => s.Key == "CPU_AVG");

        if (cpuMax != null)
        {
            TxtKpiCpuVal.Text = cpuMax.FormattedValue;
            TxtKpiCpuSub.Text = cpuAvg != null ? $"Promedio núcleos: {cpuAvg.FormattedValue}" : cpuMax.DisplayName;
            BarKpiCpu.Value = Math.Clamp(cpuMax.TemperatureCelsius, 25, 100);
            BarKpiCpu.Foreground = GetHeatBrush(cpuMax.TemperatureCelsius);
        }
        else
        {
            TxtKpiCpuVal.Text = "-- °C";
            TxtKpiCpuSub.Text = _smcService.NeedsPawnIoInstall ? "Requiere driver PawnIO" : "Sin sensor CPU";
            BarKpiCpu.Value = 25;
        }

        // KPI 2: GPU Active
        var gpuSensor = Sensors.FirstOrDefault(s => s.Key == "AMD_GPU_EDGE")
                        ?? Sensors.FirstOrDefault(s => s.Key == "TGDD")
                        ?? Sensors.FirstOrDefault(s => s.Category == "GPU");
        if (gpuSensor != null)
        {
            TxtKpiGpuVal.Text = gpuSensor.FormattedValue;
            TxtKpiGpuSub.Text = gpuSensor.DisplayName;
            BarKpiGpu.Value = Math.Clamp(gpuSensor.TemperatureCelsius, 25, 100);
            BarKpiGpu.Foreground = GetHeatBrush(gpuSensor.TemperatureCelsius);
        }
        else
        {
            bool integratedIntel = _smcService.IsConnected && !_smcService.IsAppleHardware &&
                                   _smcService.CpuModelName.Contains("Intel", StringComparison.OrdinalIgnoreCase) &&
                                   cpuMax != null;
            if (integratedIntel)
            {
                TxtKpiGpuVal.Text = $"{cpuMax!.FormattedValue}";
                TxtKpiGpuSub.Text = "GPU Intel integrada (comparte temp. del CPU)";
                BarKpiGpu.Value = Math.Clamp(cpuMax.TemperatureCelsius, 25, 100);
                BarKpiGpu.Foreground = GetHeatBrush(cpuMax.TemperatureCelsius);
            }
            else
            {
                TxtKpiGpuVal.Text = "-- °C";
                TxtKpiGpuSub.Text = _smcService.NeedsPawnIoInstall ? "Requiere driver PawnIO" : "GPU integrada / sin sensor";
                BarKpiGpu.Value = 25;
            }
        }

        // KPI 3: Peak Fan Speed (show both fans clearly when dual-fan Mac/PC)
        var activeFans = Fans.Where(f => f.IsHardwareConnected).ToList();
        if (activeFans.Count > 0)
        {
            var peakFan = activeFans.OrderByDescending(f => f.CurrentRpm).ThenByDescending(f => f.LoadPercentage).First();
            if (activeFans.Count == 2 && !peakFan.UsesPercentageControl)
            {
                TxtKpiFanVal.Text = $"{activeFans[0].CurrentRpm} / {activeFans[1].CurrentRpm}";
                TxtKpiFanSub.Text = $"RPM (Izq / Der) • Carga máx: {activeFans.Max(f => f.LoadPercentage):0}%";
            }
            else
            {
                TxtKpiFanVal.Text = peakFan.UsesPercentageControl
                    ? (peakFan.CurrentRpm > 0 ? $"{peakFan.CurrentRpm} RPM" : $"{peakFan.CurrentPercent}%")
                    : $"{peakFan.CurrentRpm} RPM";
                TxtKpiFanSub.Text = $"{activeFans.Count} físicos • Carga máx: {activeFans.Max(f => f.LoadPercentage):0}%";
            }
            BarKpiFan.Value = activeFans.Max(f => f.LoadPercentage);
        }
        else
        {
            TxtKpiFanVal.Text = "--";
            TxtKpiFanSub.Text = !_smcService.IsConnected
                ? "Sin conexión hardware"
                : (_smcService.NeedsPawnIoInstall ? "Instala PawnIO para detectar" : "BIOS OEM bloquea PWM");
            BarKpiFan.Value = 0;
        }

        // KPI 4: Watchdog Thermal Shield (Honest status — never claim PROTEGIDO without active fan control)
        int controllableCount = Fans.Count(f => f.IsControllable);
        if (!_smcService.IsConnected)
        {
            TxtKpiWatchdogVal.Text = LocalizationService.T("wd_offline");
            TxtKpiWatchdogVal.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(248, 113, 113));
            TxtKpiWatchdogSub.Text = "Admin / Driver";
            BarKpiWatchdog.Value = 100;
            BarKpiWatchdog.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(239, 68, 68));
        }
        else if (_smcService.NeedsPawnIoInstall && !_smcService.IsAppleHardware)
        {
            TxtKpiWatchdogVal.Text = LocalizationService.T("wd_pawnio");
            TxtKpiWatchdogVal.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(251, 191, 36));
            TxtKpiWatchdogSub.Text = "PawnIO (HVCI)";
            BarKpiWatchdog.Value = 50;
            BarKpiWatchdog.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(251, 191, 36));
        }
        else if (controllableCount == 0)
        {
            TxtKpiWatchdogVal.Text = LocalizationService.T("wd_monitor");
            TxtKpiWatchdogVal.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248));
            TxtKpiWatchdogSub.Text = "BIOS / EC";
            BarKpiWatchdog.Value = 100;
            BarKpiWatchdog.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248));
        }
        else if (_smcService.IsEmergencyProtectionActive)
        {
            TxtKpiWatchdogVal.Text = LocalizationService.T("wd_emergency");
            TxtKpiWatchdogVal.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(248, 113, 113));
            TxtKpiWatchdogSub.Text = $"{_smcService.MaxCriticalTempCelsius:0.0} °C";
            BarKpiWatchdog.Value = 100;
            BarKpiWatchdog.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(239, 68, 68));
        }
        else if (_prefs.EnableEmergencyProtection)
        {
            TxtKpiWatchdogVal.Text = LocalizationService.T("wd_protected");
            TxtKpiWatchdogVal.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(52, 211, 153));
            TxtKpiWatchdogSub.Text = $"Failsafe: {_prefs.EmergencyRampTempC:0}°C / {_prefs.EmergencyFullBlastTempC:0}°C";
            BarKpiWatchdog.Value = 100;
            BarKpiWatchdog.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(34, 197, 94));
        }
        else
        {
            TxtKpiWatchdogVal.Text = LocalizationService.T("wd_disabled");
            TxtKpiWatchdogVal.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(251, 191, 36));
            TxtKpiWatchdogSub.Text = "Failsafe OFF";
            BarKpiWatchdog.Value = 40;
            BarKpiWatchdog.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(251, 191, 36));
        }
    }

    private static readonly SolidColorBrush BrushHeatHot = CreateFrozenBrush(248, 113, 113);
    private static readonly SolidColorBrush BrushHeatWarm = CreateFrozenBrush(251, 146, 60);
    private static readonly SolidColorBrush BrushHeatMid = CreateFrozenBrush(250, 204, 21);
    private static readonly SolidColorBrush BrushHeatCool = CreateFrozenBrush(52, 211, 153);

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush GetHeatBrush(double tempC)
    {
        if (tempC >= 80.0) return BrushHeatHot;
        if (tempC >= 67.0) return BrushHeatWarm;
        if (tempC >= 55.0) return BrushHeatMid;
        return BrushHeatCool;
    }

    private List<string> GetAllPresetNames()
    {
        var items = new List<string>
        {
            PresetCore0Protection,
            PresetAuto,
            PresetFullBlast,
            PresetCustom
        };

        foreach (var cp in _prefs.CustomPresets)
        {
            if (!items.Contains(cp.Name))
                items.Add(cp.Name);
        }
        return items;
    }

    private void InitializePresetSelector()
    {
        _suppressPresetComboEvent = true;
        var items = GetAllPresetNames();
        ComboPresets.ItemsSource = items;
        ComboPresets.SelectedItem = items.Contains(_prefs.ActivePresetName) ? _prefs.ActivePresetName : PresetAuto;
        UpdateDeletePresetButtonState();
        _suppressPresetComboEvent = false;
    }

    private void UpdateDeletePresetButtonState()
    {
        string? sel = ComboPresets.SelectedItem as string;
        BtnDeletePreset.IsEnabled = !string.IsNullOrEmpty(sel) && _prefs.CustomPresets.Any(p => p.Name == sel);
    }

    private void InitializeSystemTray()
    {
        _notifyIcon = new Forms.NotifyIcon
        {
            Visible = true,
            Text = $"ObsidianFan Pro — {_smcService.MachineModel}"
        };

        _notifyIcon.DoubleClick += (_, _) => ShowMainWindowFromTray();
        RebuildTrayContextMenu();
        UpdateTrayIconVisual();
    }

    private void RebuildTrayContextMenu()
    {
        if (_notifyIcon == null) return;

        var menu = new Forms.ContextMenuStrip();

        var itemShow = new Forms.ToolStripMenuItem($"{LocalizationService.T("tray_show")} {EditionConfig.ProductName}")
        {
            Font = new System.Drawing.Font("Segoe UI", 9f, System.Drawing.FontStyle.Bold)
        };
        itemShow.Click += (_, _) => ShowMainWindowFromTray();
        menu.Items.Add(itemShow);
        menu.Items.Add(new Forms.ToolStripSeparator());

        var itemPresetsHeader = new Forms.ToolStripMenuItem("Perfiles de protección:") { Enabled = false };
        menu.Items.Add(itemPresetsHeader);

        var itemCore0 = new Forms.ToolStripMenuItem($"  {PresetCore0Protection}");
        itemCore0.Click += (_, _) => ApplyBuiltInPreset(PresetCore0Protection);
        menu.Items.Add(itemCore0);

        var itemAuto = new Forms.ToolStripMenuItem("  Automática (controlado por el sistema)");
        itemAuto.Click += (_, _) => ApplyBuiltInPreset(PresetAuto);
        menu.Items.Add(itemAuto);

        var itemMax = new Forms.ToolStripMenuItem("  Máxima potencia (Full Blast 100%)");
        itemMax.Click += (_, _) => ApplyBuiltInPreset(PresetFullBlast);
        menu.Items.Add(itemMax);

        foreach (var cp in _prefs.CustomPresets)
        {
            var presetCopy = cp;
            var itemCustom = new Forms.ToolStripMenuItem($"  {presetCopy.Name}");
            itemCustom.Click += (_, _) => ApplyCustomPreset(presetCopy);
            menu.Items.Add(itemCustom);
        }

        menu.Items.Add(new Forms.ToolStripSeparator());

        var itemExit = new Forms.ToolStripMenuItem(LocalizationService.T("tray_exit"));
        itemExit.Click += (_, _) => ExitApplication();
        menu.Items.Add(itemExit);

        var oldMenu = _notifyIcon.ContextMenuStrip;
        _notifyIcon.ContextMenuStrip = menu;
        oldMenu?.Dispose();
    }

    private void UpdateTrayIconVisual()
    {
        if (_notifyIcon == null) return;

        var fan = Fans.ElementAtOrDefault(_prefs.TrayFanIndex) ?? Fans.FirstOrDefault();
        var sensor = Sensors.FirstOrDefault(s => !s.IsSectionHeader && s.Key == _prefs.TraySensorKey)
                     ?? Sensors.FirstOrDefault(s => !s.IsSectionHeader && s.Key == "CPU_MAX")
                     ?? Sensors.FirstOrDefault(s => !s.IsSectionHeader && s.Key == "TC0P")
                     ?? Sensors.FirstOrDefault(s => !s.IsSectionHeader);

        int? rpm = (fan != null && fan.IsHardwareConnected) ? fan.CurrentRpm : null;
        double? temp = sensor?.TemperatureCelsius;

        var newIcon = TrayIconHelper.CreateDynamicTrayIcon(
            rpm,
            temp,
            _prefs.UseFahrenheit,
            _smcService.IsConnected,
            _smcService.IsEmergencyProtectionActive);

        var oldIcon = _currentTrayIcon;
        _currentTrayIcon = newIcon;
        _notifyIcon.Icon = newIcon;
        oldIcon?.Dispose();

        string tooltip;
        if (!_smcService.IsConnected)
        {
            tooltip = sensor != null ? $"SIN HARDWARE (Admin)\n{sensor.FormattedValue}" : "SIN CONEXIÓN HARDWARE";
        }
        else if (_smcService.IsEmergencyProtectionActive)
        {
            tooltip = $"EMERGENCIA {_smcService.MaxCriticalTempCelsius:0}°C\nVentiladores al 100%";
        }
        else
        {
            string fanLine = Fans.Count >= 2
                ? (Fans[0].UsesPercentageControl
                    ? $"F1:{Fans[0].CurrentPercent}% F2:{Fans[1].CurrentPercent}%"
                    : $"L:{Fans[0].CurrentRpm} R:{Fans[1].CurrentRpm} RPM")
                : (fan != null ? fan.RpmSummaryText : "");
            string tempLine = sensor != null ? $"{sensor.FormattedValue}" : "";
            tooltip = $"ObsidianFan Pro\n{fanLine}\n{tempLine}";
        }

        if (tooltip.Length >= 63)
            tooltip = tooltip.Substring(0, 62);
        _notifyIcon.Text = tooltip;
    }

    private void PollTimer_Tick(object? sender, EventArgs e)
    {
        RunTelemetryCycle();
        CheckEditionTransition();
    }

    private void RunTelemetryCycle()
    {
        _smcService.UpdateTelemetry(Fans, Sensors, _prefs);
        UpdateHardwareStatusBanners();
        UpdateDashboardKpiCards();
        UpdateLiveThermalChart();
        UpdateTrayIconVisual();

        if (_smcService.IsEmergencyProtectionActive && !_lastEmergencyState && _notifyIcon != null)
        {
            _notifyIcon.ShowBalloonTip(5000, "ObsidianFan Pro — Emergencia Térmica", _smcService.EmergencyReason, Forms.ToolTipIcon.Warning);
        }
        _lastEmergencyState = _smcService.IsEmergencyProtectionActive;

        TxtQuickStatus.Text = _smcService.IsConnected
            ? $"Motor activo: {_smcService.ProtocolName} • Actualización: {_prefs.PollIntervalMs / 1000.0:0.0} s"
            : "Esperando acceso a hardware (Ejecutar como Administrador)";
    }

    private void SystemEvents_PowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (e.Mode == PowerModes.Resume)
            {
                _smcService.ConnectToHardware();
                InitializeHardwareCollections();
                RunTelemetryCycle();
            }
            else if (e.Mode == PowerModes.StatusChange && _prefs.EnablePowerSourceAutoSwitch)
            {
                var currentStatus = Forms.SystemInformation.PowerStatus.PowerLineStatus;
                if (currentStatus != _lastPowerLineStatus)
                {
                    _lastPowerLineStatus = currentStatus;
                    string targetPreset = currentStatus == Forms.PowerLineStatus.Online
                        ? _prefs.AcPowerPresetName
                        : _prefs.BatteryPowerPresetName;
                    ApplyPresetByName(targetPreset);
                }
            }
        });
    }

    private void SystemEvents_SessionEnding(object sender, SessionEndingEventArgs e)
    {
        SafeEmergencyHardwareRestore();
        SaveCurrentStateToPreferences();
    }

    private void ApplyPreferencesToView()
    {
        TxtSensorUnitBadge.Text = _prefs.UseFahrenheit ? "°F" : "°C";
        foreach (var s in Sensors)
        {
            s.UseFahrenheit = _prefs.UseFahrenheit;
            s.UsePreciseTemp = _prefs.PreciseTemperature;
        }
        if (_pollTimer != null)
            _pollTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(_prefs.PollIntervalMs, 1000, 5000));
        UpdateTrayIconVisual();
    }

    private void SaveCurrentStateToPreferences()
    {
        if (!_smcService.IsConnected) return;

        _prefs.LastFanStates.Clear();
        foreach (var f in Fans)
        {
            _prefs.LastFanStates.Add(new FanSavedState
            {
                FanIndex = f.Index,
                ControlType = f.ControlType,
                ConstantRpmValue = f.ConstantRpmValue,
                LinkedSensorKey = f.LinkedSensorKey,
                LinkedSensorName = f.LinkedSensorName,
                MinTempThreshold = f.MinTempThreshold,
                MaxTempThreshold = f.MaxTempThreshold
            });
        }
        _prefsService.Save(_prefs);
    }

    private async void BtnInstallPawnIo_Click(object sender, RoutedEventArgs e)
    {
        SetPawnIoInstallButtonsState(false, "Instalando PawnIO...");

        var result = await System.Threading.Tasks.Task.Run(() =>
        {
            bool installed = SystemIntegrationService.InstallPawnIoDriver(out string message);
            return (installed, message);
        });

        if (result.installed)
        {
            _smcService.ConnectToHardware();
            InitializeHardwareCollections();
            InitializePresetSelector();
            RunTelemetryCycle();
        }

        SetPawnIoInstallButtonsState(true, "Instalar PawnIO oficial (1 clic)");

        System.Windows.MessageBox.Show(this, result.message, "Driver PawnIO oficial", MessageBoxButton.OK,
            result.installed ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void SetPawnIoInstallButtonsState(bool enabled, string text)
    {
        BtnInstallPawnIo.IsEnabled = enabled;
        BtnInstallPawnIo.Content = text;
        BtnInstallPawnIoBanner.IsEnabled = enabled;
        BtnInstallPawnIoBanner.Content = text;
        BtnEmptyInstallPawnIo.IsEnabled = enabled;
        BtnEmptyInstallPawnIo.Content = text;
    }

    private void BtnRescanHardware_Click(object sender, RoutedEventArgs e)
    {
        _smcService.ConnectToHardware();
        InitializeHardwareCollections();
        InitializePresetSelector();
        RunTelemetryCycle();
    }

    private void BtnRestartAdmin_Click(object sender, RoutedEventArgs e)
    {
        if (SystemIntegrationService.RestartAsAdministrator(out string err))
            ExitApplication(restoreHardware: false);
        else
            System.Windows.MessageBox.Show(this, $"No se pudo reiniciar como Administrador:\n{err}", "Permisos", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void BtnCloseCompeting_Click(object sender, RoutedEventArgs e)
    {
        bool ok = SystemIntegrationService.TryCloseCompetingFanControllers(out string msg);
        RunTelemetryCycle();
        System.Windows.MessageBox.Show(this, msg, "Transferencia de control", MessageBoxButton.OK,
            ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void BtnCustomizeFan_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is FanItem fan)
            OpenFanControlDialog(fan);
    }

    private void OpenFanControlDialog(FanItem fan)
    {
        if (!fan.IsControllable) return;
        var dlg = new FanControlDialog(fan, Sensors) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            RunTelemetryCycle();
            SyncPresetDropdownAfterManualEdit();
            SaveCurrentStateToPreferences();
        }
    }

    private void BtnFanQuickAuto_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is FanItem fan && fan.IsControllable)
        {
            fan.ControlType = FanControlType.Automatic;
            fan.RefreshDisplay();
            RunTelemetryCycle();
            SyncPresetDropdownAfterManualEdit();
            SaveCurrentStateToPreferences();
        }
    }

    private void BtnFanQuickMax_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is FanItem fan && fan.IsControllable)
        {
            fan.ControlType = FanControlType.ConstantRpm;
            fan.ConstantRpmValue = fan.UsesPercentageControl ? 100 : fan.MaxRpm;
            fan.RefreshDisplay();
            RunTelemetryCycle();
            SyncPresetDropdownAfterManualEdit();
            SaveCurrentStateToPreferences();
        }
    }

    private void SyncPresetDropdownAfterManualEdit()
    {
        _suppressPresetComboEvent = true;
        if (Fans.All(f => f.ControlType == FanControlType.Automatic))
        {
            ComboPresets.SelectedItem = PresetAuto;
            _prefs.ActivePresetName = PresetAuto;
        }
        else if (Fans.All(f => f.ControlType == FanControlType.ConstantRpm && f.ConstantRpmValue >= (f.UsesPercentageControl ? 100 : f.MaxRpm)))
        {
            ComboPresets.SelectedItem = PresetFullBlast;
            _prefs.ActivePresetName = PresetFullBlast;
        }
        else
        {
            ComboPresets.SelectedItem = PresetCustom;
            _prefs.ActivePresetName = PresetCustom;
        }
        UpdateDeletePresetButtonState();
        _suppressPresetComboEvent = false;
    }

    private void ComboPresets_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressPresetComboEvent || ComboPresets.SelectedItem is not string selected)
            return;

        ApplyPresetByName(selected);
        UpdateDeletePresetButtonState();
    }

    private void ApplyPresetByName(string presetName)
    {
        if (presetName == PresetAuto || presetName == PresetFullBlast || presetName == PresetCore0Protection)
            ApplyBuiltInPreset(presetName);
        else
        {
            var custom = _prefs.CustomPresets.FirstOrDefault(p => p.Name == presetName);
            if (custom != null) ApplyCustomPreset(custom);
        }
    }

    private void ApplyBuiltInPreset(string presetName)
    {
        if (presetName == PresetAuto)
        {
            _smcService.ResetAllFansToAuto(Fans);
        }
        else if (presetName == PresetFullBlast)
        {
            foreach (var fan in Fans.Where(f => f.CanControl))
            {
                fan.ControlType = FanControlType.ConstantRpm;
                fan.ConstantRpmValue = fan.UsesPercentageControl ? 100 : fan.MaxRpm;
                fan.RefreshDisplay();
            }
        }
        else if (presetName == PresetCore0Protection)
        {
            var cpuHotSensor = Sensors.FirstOrDefault(s => s.Key == "CPU_MAX")
                               ?? Sensors.FirstOrDefault(s => s.Key == "TC0P")
                               ?? Sensors.FirstOrDefault(s => s.Category == "CPU");
            var gpuSensor = Sensors.FirstOrDefault(s => s.Key == "AMD_GPU_EDGE")
                            ?? Sensors.FirstOrDefault(s => s.Key == "TG0P")
                            ?? Sensors.FirstOrDefault(s => s.Category == "GPU")
                            ?? cpuHotSensor;

            for (int i = 0; i < Fans.Count; i++)
            {
                var fan = Fans[i];
                if (!fan.CanControl) continue;
                var targetSensor = (i == 0 ? cpuHotSensor : gpuSensor) ?? cpuHotSensor;
                fan.ControlType = FanControlType.SensorBased;
                if (targetSensor != null)
                {
                    fan.LinkedSensorKey = targetSensor.Key;
                    fan.LinkedSensorName = targetSensor.DisplayName;
                }
                fan.MinTempThreshold = i == 0 ? 50 : 55;
                fan.MaxTempThreshold = i == 0 ? 75 : 80;
                fan.RefreshDisplay();
            }
        }

        _prefs.ActivePresetName = presetName;
        _suppressPresetComboEvent = true;
        ComboPresets.SelectedItem = presetName;
        UpdateDeletePresetButtonState();
        _suppressPresetComboEvent = false;

        RunTelemetryCycle();
        SaveCurrentStateToPreferences();
    }

    private void ApplyCustomPreset(FanPresetConfig preset)
    {
        foreach (var fan in Fans.Where(f => f.CanControl))
        {
            var st = preset.FanStates.FirstOrDefault(s => s.FanIndex == fan.Index);
            if (st != null)
            {
                fan.ControlType = st.ControlType;
                fan.ConstantRpmValue = st.ConstantRpmValue;
                fan.LinkedSensorKey = st.LinkedSensorKey;
                fan.LinkedSensorName = st.LinkedSensorName;
                fan.MinTempThreshold = st.MinTempThreshold;
                fan.MaxTempThreshold = st.MaxTempThreshold;
                fan.RefreshDisplay();
            }
        }

        _prefs.ActivePresetName = preset.Name;
        _suppressPresetComboEvent = true;
        ComboPresets.SelectedItem = preset.Name;
        UpdateDeletePresetButtonState();
        _suppressPresetComboEvent = false;

        RunTelemetryCycle();
        SaveCurrentStateToPreferences();
    }

    private void BtnSavePreset_Click(object sender, RoutedEventArgs e)
    {
        if (!EditionConfig.IsPro)
        {
            ShowProFeatureNotice("Perfiles personalizados ilimitados");
            return;
        }

        var nameDlg = new PresetNameDialog($"Mi Perfil {_prefs.CustomPresets.Count + 1}") { Owner = this };
        if (nameDlg.ShowDialog() != true) return;

        string chosenName = nameDlg.PresetName;
        if (chosenName is PresetAuto or PresetFullBlast or PresetCustom or PresetCore0Protection)
        {
            System.Windows.MessageBox.Show(this, "Ese nombre está reservado para un perfil del sistema.", "Nombre reservado", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _prefs.CustomPresets.RemoveAll(p => p.Name.Equals(chosenName, StringComparison.OrdinalIgnoreCase));

        var newPreset = new FanPresetConfig
        {
            Name = chosenName,
            IsBuiltIn = false,
            FanStates = Fans.Select(f => new FanSavedState
            {
                FanIndex = f.Index,
                ControlType = f.ControlType,
                ConstantRpmValue = f.ConstantRpmValue,
                LinkedSensorKey = f.LinkedSensorKey,
                LinkedSensorName = f.LinkedSensorName,
                MinTempThreshold = f.MinTempThreshold,
                MaxTempThreshold = f.MaxTempThreshold
            }).ToList()
        };

        _prefs.CustomPresets.Add(newPreset);
        _prefs.ActivePresetName = newPreset.Name;
        SaveCurrentStateToPreferences();
        InitializePresetSelector();
        RebuildTrayContextMenu();
    }

    private void BtnDeletePreset_Click(object sender, RoutedEventArgs e)
    {
        if (ComboPresets.SelectedItem is not string selected) return;
        var custom = _prefs.CustomPresets.FirstOrDefault(p => p.Name == selected);
        if (custom == null) return;

        if (System.Windows.MessageBox.Show(this, $"¿Eliminar el perfil '{custom.Name}'?", "Eliminar perfil", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _prefs.CustomPresets.Remove(custom);
        _prefs.ActivePresetName = PresetCustom;
        _prefsService.Save(_prefs);
        InitializePresetSelector();
        RebuildTrayContextMenu();
    }

    private void BtnResetAuto_Click(object sender, RoutedEventArgs e) => ApplyBuiltInPreset(PresetAuto);
    private void BtnFullBlastAll_Click(object sender, RoutedEventArgs e) => ApplyBuiltInPreset(PresetFullBlast);

    private void ListSensors_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ListSensors.SelectedItem is SensorItem sensor && !sensor.IsSectionHeader)
        {
            var fan = Fans.FirstOrDefault(f => f.IsControllable);
            if (fan != null)
            {
                fan.LinkedSensorKey = sensor.Key;
                fan.LinkedSensorName = sensor.DisplayName;
                fan.ControlType = FanControlType.SensorBased;
                OpenFanControlDialog(fan);
            }
        }
    }

    private void BtnMinimize_Click(object sender, RoutedEventArgs e) => Hide();

    private void BtnPreferences_Click(object sender, RoutedEventArgs e)
    {
        bool prevDrives = _prefs.ShowDriveTemperatures;
        var dlg = new PreferencesDialog(_prefs, _smcService, Fans, Sensors, GetAllPresetNames()) { Owner = this };

        if (dlg.ShowDialog() == true)
        {
            if (dlg.HardwareReconnected)
                InitializeHardwareCollections();
            else if (prevDrives != _prefs.ShowDriveTemperatures)
                ReloadSensorsList();

            ApplyPreferencesToView();
            RunTelemetryCycle();
            _prefsService.Save(_prefs);
        }
    }

    private void BtnThermalAudit_Click(object sender, RoutedEventArgs e)
    {
        if (!EditionConfig.IsPro)
        {
            ShowProFeatureNotice("Auditoría de Salud Térmica (Pasta y Polvo)");
            return;
        }

        _pollTimer.Stop();
        try
        {
            var dlg = new ThermalAuditDialog(_smcService, Fans, Sensors, _prefs) { Owner = this };
            dlg.ShowDialog();
        }
        finally
        {
            RunTelemetryCycle();
            _pollTimer.Start();
        }
    }

    private void BtnSystemAudit_Click(object sender, RoutedEventArgs e)
    {
        if (!EditionConfig.IsPro)
        {
            ShowProFeatureNotice("Auditoría Integral de Discos (SMART) y Hardware");
            return;
        }

        var dlg = new SystemHealthAuditDialog { Owner = this };
        dlg.ShowDialog();
    }

    private void BtnOpenProUpgrade_Click(object sender, RoutedEventArgs e) => OpenLicenseDialog();

    private void OpenLicenseDialog()
    {
        var dlg = new LicenseDialog { Owner = this };
        if (dlg.ShowDialog() == true && dlg.LicenseStateChanged)
        {
            ApplyEditionStateToUi();
        }
    }

    private void ApplyEditionStateToUi()
    {
        Title = $"{EditionConfig.ProductName} — Dashboard Térmico Universal";
        TxtBrandTitle.Text = EditionConfig.ProductName;
        PanelLiveChart.Visibility = EditionConfig.IsPro ? Visibility.Visible : Visibility.Collapsed;
        ApplyTrialBanner();
        BtnThermalAudit.Content = EditionConfig.IsPro
            ? LocalizationService.T("btn_audit_pro")
            : LocalizationService.T("btn_audit_locked");
        BtnSystemAudit.Content = EditionConfig.IsPro
            ? LocalizationService.T("btn_sys_audit_pro")
            : LocalizationService.T("btn_sys_audit_locked");

        string targetTheme = EditionConfig.IsPro ? _prefs.ThemeName : "Claro";
        ThemeManager.ApplyTheme(targetTheme);
        InitializeThemeSelector();
        UpdateHardwareStatusBanners();
        RenderThermalChart();
    }

    private void ShowProFeatureNotice(string featureName)
    {
        string trialNote = EditionConfig.IsPaidPro ? string.Empty : "Tu prueba Pro gratuita de 14 días ya terminó.\n\n";
        var res = System.Windows.MessageBox.Show(
            this,
            trialNote +
            $"\"{featureName}\" está incluido en ObsidianFan Pro ($5 USD pago único, sin suscripciones).\n\n" +
            "¿Tienes una clave de licencia de Gumroad o deseas activarla ahora?",
            "Activar ObsidianFan Pro",
            MessageBoxButton.YesNo,
            MessageBoxImage.Information);

        if (res == MessageBoxResult.Yes)
            OpenLicenseDialog();
    }

    private void CanvasThermalChart_SizeChanged(object sender, SizeChangedEventArgs e) => RenderThermalChart();

    private void UpdateLiveThermalChart()
    {
        if (!EditionConfig.IsPro) return;

        var cpuMax = Sensors.FirstOrDefault(s => s.Key == "CPU_MAX")
                     ?? Sensors.FirstOrDefault(s => !s.IsSectionHeader && s.Category == "CPU");
        var gpu = Sensors.FirstOrDefault(s => s.Key == "AMD_GPU_EDGE")
                  ?? Sensors.FirstOrDefault(s => s.Key == "TGDD")
                  ?? Sensors.FirstOrDefault(s => !s.IsSectionHeader && s.Category == "GPU");

        if (cpuMax != null && cpuMax.TemperatureCelsius > 5)
        {
            _cpuHistory.Enqueue(cpuMax.TemperatureCelsius);
            while (_cpuHistory.Count > MaxChartSamples) _cpuHistory.Dequeue();
            TxtChartCpuLegend.Text = $"CPU {cpuMax.TemperatureCelsius:0}°C (Máx {_cpuHistory.Max():0}°)";
        }

        if (gpu != null && gpu.TemperatureCelsius > 5)
        {
            _gpuHistory.Enqueue(gpu.TemperatureCelsius);
            while (_gpuHistory.Count > MaxChartSamples) _gpuHistory.Dequeue();
            TxtChartGpuLegend.Text = $"GPU {gpu.TemperatureCelsius:0}°C";
        }
        else
        {
            TxtChartGpuLegend.Text = "GPU --";
        }

        RenderThermalChart();
    }

    private void RenderThermalChart()
    {
        if (!EditionConfig.IsPro || CanvasThermalChart == null) return;
        double w = CanvasThermalChart.ActualWidth;
        double h = CanvasThermalChart.ActualHeight;
        if (w < 20 || h < 20) return;

        CanvasThermalChart.Children.Clear();

        const double minT = 25.0;
        const double maxT = 100.0;

        // Horizontal reference grid lines (40, 60, 80 C)
        var gridBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(45, 148, 163, 184));
        var labelBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(140, 148, 163, 184));
        foreach (double refTemp in new[] { 40.0, 60.0, 80.0 })
        {
            double y = h - ((refTemp - minT) / (maxT - minT)) * h;
            CanvasThermalChart.Children.Add(new System.Windows.Shapes.Line
            {
                X1 = 0, Y1 = y, X2 = w, Y2 = y,
                Stroke = gridBrush,
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 3, 3 }
            });
            var lbl = new TextBlock { Text = $"{refTemp:0}°", FontSize = 9, Foreground = labelBrush };
            Canvas.SetLeft(lbl, 4);
            Canvas.SetTop(lbl, Math.Max(0, y - 12));
            CanvasThermalChart.Children.Add(lbl);
        }

        DrawSeries(_gpuHistory, w, h, minT, maxT, System.Windows.Media.Color.FromRgb(56, 189, 248));
        double latestCpu = _cpuHistory.Count > 0 ? _cpuHistory.Last() : 50;
        var cpuColor = latestCpu >= 80
            ? System.Windows.Media.Color.FromRgb(248, 113, 113)
            : (latestCpu >= 67 ? System.Windows.Media.Color.FromRgb(251, 146, 60) : System.Windows.Media.Color.FromRgb(52, 211, 153));
        DrawSeries(_cpuHistory, w, h, minT, maxT, cpuColor);
    }

    private void DrawSeries(Queue<double> samples, double w, double h, double minT, double maxT, System.Windows.Media.Color color)
    {
        if (samples.Count < 2) return;
        var arr = samples.ToArray();
        var pts = new PointCollection();
        double step = w / Math.Max(1, MaxChartSamples - 1);
        double startX = w - (arr.Length - 1) * step;

        for (int i = 0; i < arr.Length; i++)
        {
            double clamped = Math.Clamp(arr[i], minT, maxT);
            double x = startX + i * step;
            double y = h - ((clamped - minT) / (maxT - minT)) * h;
            pts.Add(new System.Windows.Point(x, y));
        }

        CanvasThermalChart.Children.Add(new System.Windows.Shapes.Polyline
        {
            Points = pts,
            Stroke = new SolidColorBrush(color),
            StrokeThickness = 2.0,
            StrokeLineJoin = PenLineJoin.Round
        });
    }

    private void BtnExportReport_Click(object sender, RoutedEventArgs e)
    {
        string report = _smcService.GenerateTechnicalReport(Fans, Sensors);
        string path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            $"ObsidianFanPro_Diagnostico_{DateTime.Now:yyyyMMdd_HHmmss}.txt");

        try
        {
            File.WriteAllText(path, report);
            System.Windows.MessageBox.Show(this, $"Diagnóstico de hardware guardado en:\n{path}", "Diagnóstico exportado", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, $"Error al guardar: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnAbout_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new AboutDialog(_smcService) { Owner = this };
        dlg.ShowDialog();
    }

    private void ShowMainWindowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        if (!_isExplicitExit && _prefs.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        CleanupBeforeExit(restoreHardware: true);
    }

    private void ExitApplication(bool restoreHardware = true)
    {
        _isExplicitExit = true;
        CleanupBeforeExit(restoreHardware);
        System.Windows.Application.Current.Shutdown();
    }

    private void CleanupBeforeExit(bool restoreHardware)
    {
        if (_cleanedUp) return;
        _cleanedUp = true;

        try { _exitWaitHandle?.Unregister(null); } catch { }
        _exitWaitHandle = null;
        try { _exitSignal?.Dispose(); } catch { }
        _exitSignal = null;

        SystemEvents.PowerModeChanged -= SystemEvents_PowerModeChanged;
        SystemEvents.SessionEnding -= SystemEvents_SessionEnding;

        _pollTimer.Stop();
        SaveCurrentStateToPreferences();

        if (restoreHardware)
            SafeEmergencyHardwareRestore();

        if (_notifyIcon != null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _notifyIcon = null;
        }

        _currentTrayIcon?.Dispose();
        _smcService.Dispose();
    }
}
