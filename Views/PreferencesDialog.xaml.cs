using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using ObsidianFan.Models;
using ObsidianFan.Services;

namespace ObsidianFan.Views;

public partial class PreferencesDialog : Window
{
    private readonly AppPreferences _prefs;
    private readonly SmcHardwareService _smcService;
    private readonly bool _initialAutoStart;
    private readonly bool _isInitialized;

    public bool HardwareReconnected { get; private set; }

    public PreferencesDialog(
        AppPreferences prefs,
        SmcHardwareService smcService,
        IEnumerable<FanItem> fans,
        IEnumerable<SensorItem> sensors,
        IEnumerable<string> availablePresetNames)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyWindowTitleBarTheme(this);
        Loaded += (_, _) => ThemeManager.FitWindowToWorkArea(this, 0.90, 0.90);
        _prefs = prefs;
        _smcService = smcService;

        _initialAutoStart = SystemIntegrationService.IsElevatedAutoStartEnabled();
        ChkAutoStartElevated.IsChecked = _initialAutoStart;
        ChkMinimizeToTray.IsChecked = prefs.MinimizeToTrayOnClose;
        ChkFahrenheit.IsChecked = prefs.UseFahrenheit;
        ChkPreciseTemp.IsChecked = prefs.PreciseTemperature;
        ChkShowDrives.IsChecked = prefs.ShowDriveTemperatures;

        ComboPollInterval.ItemsSource = new[] { "1.0 segundos", "1.5 segundos", "2.0 segundos" };
        ComboPollInterval.SelectedIndex = prefs.PollIntervalMs switch
        {
            <= 1100 => 0,
            >= 1900 => 2,
            _ => 1
        };

        UpdateDriverStatusDisplay();

        ChkEmergencyProtection.IsChecked = prefs.EnableEmergencyProtection;
        SliderEmergencyRamp.Value = Math.Clamp(prefs.EmergencyRampTempC, 75, 94);
        SliderEmergencyFull.Value = Math.Clamp(prefs.EmergencyFullBlastTempC, 82, 100);
        UpdateEmergencyLabels();

        ChkPowerAutoSwitch.IsChecked = prefs.EnablePowerSourceAutoSwitch;
        var presetList = availablePresetNames.Where(n => n != "Personalizada").ToList();
        ComboAcPreset.ItemsSource = presetList;
        ComboBatteryPreset.ItemsSource = presetList;
        ComboAcPreset.SelectedItem = presetList.Contains(prefs.AcPowerPresetName) ? prefs.AcPowerPresetName : presetList.FirstOrDefault();
        ComboBatteryPreset.SelectedItem = presetList.Contains(prefs.BatteryPowerPresetName) ? prefs.BatteryPowerPresetName : presetList.FirstOrDefault();

        var fanOptions = fans.Select(f => $"{f.Name} (Ventilador #{f.Index + 1})").ToList();
        ComboTrayFan.ItemsSource = fanOptions;
        ComboTrayFan.SelectedIndex = prefs.TrayFanIndex >= 0 && prefs.TrayFanIndex < fanOptions.Count ? prefs.TrayFanIndex : 0;

        var sensorList = sensors.Where(s => !s.IsSectionHeader).ToList();
        ComboTraySensor.ItemsSource = sensorList;
        var selectedSensor = sensorList.FirstOrDefault(s => s.Key == prefs.TraySensorKey) ?? sensorList.FirstOrDefault();
        if (selectedSensor != null)
            ComboTraySensor.SelectedItem = selectedSensor;

        _isInitialized = true;
    }

    private void UpdateDriverStatusDisplay()
    {
        bool isAdmin = SystemIntegrationService.IsRunningAsAdministrator();
        bool hasPawnIo = PawnIoT2SmcBackend.IsPawnIoInstalled();
        string drvText = hasPawnIo ? "PawnIO oficial activo ✓" : "PawnIO no instalado";
        TxtDriverStatus.Text = $"Estado: {_smcService.StatusSummary}\nPrivilegios: {(isAdmin ? "Administrador ✓" : "Usuario estándar")} | Driver: {drvText}";
        BtnInstallPawnIo.IsEnabled = isAdmin && !hasPawnIo;
    }

    private void SliderEmergency_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_isInitialized) return;
        if (SliderEmergencyFull.Value <= SliderEmergencyRamp.Value + 2)
            SliderEmergencyFull.Value = Math.Min(100, SliderEmergencyRamp.Value + 4);
        UpdateEmergencyLabels();
    }

    private void UpdateEmergencyLabels()
    {
        if (TxtEmergencyRamp != null) TxtEmergencyRamp.Text = $"{(int)Math.Round(SliderEmergencyRamp.Value)}°C";
        if (TxtEmergencyFull != null) TxtEmergencyFull.Text = $"{(int)Math.Round(SliderEmergencyFull.Value)}°C";
    }

    private void BtnReconnectSmc_Click(object sender, RoutedEventArgs e)
    {
        if (!SystemIntegrationService.IsRunningAsAdministrator())
        {
            var r = System.Windows.MessageBox.Show(
                this,
                "La aplicación no tiene permisos de Administrador. ¿Deseas reiniciarla ahora como Administrador?",
                "Permisos requeridos",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (r == MessageBoxResult.Yes && SystemIntegrationService.RestartAsAdministrator(out _))
                System.Windows.Application.Current.Shutdown();
            return;
        }

        bool ok = _smcService.ConnectToHardware();
        HardwareReconnected = ok;
        UpdateDriverStatusDisplay();
        System.Windows.MessageBox.Show(
            this,
            ok ? $"Conectado correctamente al hardware real:\n{_smcService.StatusSummary}" : _smcService.DisconnectReason,
            "Conexión de Hardware",
            MessageBoxButton.OK,
            ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void BtnInstallPawnIo_Click(object sender, RoutedEventArgs e)
    {
        bool ok = SystemIntegrationService.InstallPawnIoDriver(out string msg);
        if (ok)
            HardwareReconnected = _smcService.ConnectToHardware();
        UpdateDriverStatusDisplay();
        System.Windows.MessageBox.Show(this, msg, "Driver PawnIO oficial", MessageBoxButton.OK,
            ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        bool wantAutoStart = ChkAutoStartElevated.IsChecked == true;
        if (wantAutoStart != _initialAutoStart)
        {
            if (!SystemIntegrationService.SetElevatedAutoStart(wantAutoStart, out string autoMsg))
            {
                System.Windows.MessageBox.Show(this, autoMsg, "Inicio automático", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        _prefs.MinimizeToTrayOnClose = ChkMinimizeToTray.IsChecked == true;
        _prefs.UseFahrenheit = ChkFahrenheit.IsChecked == true;
        _prefs.PreciseTemperature = ChkPreciseTemp.IsChecked == true;
        _prefs.ShowDriveTemperatures = ChkShowDrives.IsChecked == true;
        _prefs.PollIntervalMs = ComboPollInterval.SelectedIndex switch
        {
            0 => 1000,
            2 => 2000,
            _ => 1500
        };

        _prefs.EnableEmergencyProtection = ChkEmergencyProtection.IsChecked == true;
        _prefs.EmergencyRampTempC = Math.Round(SliderEmergencyRamp.Value);
        _prefs.EmergencyFullBlastTempC = Math.Round(SliderEmergencyFull.Value);

        _prefs.EnablePowerSourceAutoSwitch = ChkPowerAutoSwitch.IsChecked == true;
        if (ComboAcPreset.SelectedItem is string acName)
            _prefs.AcPowerPresetName = acName;
        if (ComboBatteryPreset.SelectedItem is string batName)
            _prefs.BatteryPowerPresetName = batName;

        _prefs.TrayFanIndex = ComboTrayFan.SelectedIndex >= 0 ? ComboTrayFan.SelectedIndex : 0;
        if (ComboTraySensor.SelectedItem is SensorItem s)
            _prefs.TraySensorKey = s.Key;

        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
