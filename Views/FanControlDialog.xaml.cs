using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using ObsidianFan.Models;

namespace ObsidianFan.Views;

public class SensorComboOption
{
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string DisplayText { get; set; } = string.Empty;
}

public partial class FanControlDialog : Window
{
    private readonly FanItem _fan;
    private readonly bool _isInitialized;

    public FanControlDialog(FanItem fan, IEnumerable<SensorItem> availableSensors)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Services.ThemeManager.ApplyWindowTitleBarTheme(this);
        Loaded += (_, _) => Services.ThemeManager.FitWindowToWorkArea(this, 0.90, 0.90);
        _fan = fan;

        Title = $"Configurar ventilador '{fan.Name}'";
        TxtFanTitle.Text = $"Ventilador: {fan.Name}";

        if (fan.UsesPercentageControl)
        {
            TxtFanLimits.Text = "Control PWM de placa/GPU: 0% – 100%";
            TxtCurrentRpmBadge.Text = fan.CurrentRpm > 0
                ? $"Actual: {fan.CurrentRpm} RPM ({fan.CurrentPercent}%)"
                : $"Actual: {fan.CurrentPercent}%";
            RadioConstant.Content = "Velocidad PWM constante (%)";
            SliderConstantRpm.Minimum = 0;
            SliderConstantRpm.Maximum = 100;
            SliderConstantRpm.TickFrequency = 5;
            int initialPct = Math.Clamp(fan.ConstantRpmValue > 0 ? fan.ConstantRpmValue : 50, 0, 100);
            SliderConstantRpm.Value = initialPct;
            TxtConstantRpmValue.Text = $"{initialPct}%";
        }
        else
        {
            TxtFanLimits.Text = $"Rango de hardware SMC: {fan.MinRpm} RPM – {fan.MaxRpm} RPM";
            TxtCurrentRpmBadge.Text = $"Actual: {fan.CurrentRpm} RPM";
            SliderConstantRpm.Minimum = fan.MinRpm;
            SliderConstantRpm.Maximum = fan.MaxRpm;
            int initialConst = Math.Clamp(fan.ConstantRpmValue > 0 ? fan.ConstantRpmValue : (fan.MinRpm + fan.MaxRpm) / 2, fan.MinRpm, fan.MaxRpm);
            SliderConstantRpm.Value = initialConst;
            TxtConstantRpmValue.Text = $"{initialConst} RPM";
        }

        var options = availableSensors
            .Where(s => !s.IsSectionHeader)
            .Select(s => new SensorComboOption
            {
                Key = s.Key,
                Name = s.DisplayName,
                DisplayText = $"{s.DisplayName}   [{s.FormattedValue}]"
            })
            .ToList();

        ComboSensors.ItemsSource = options;
        var selected = options.FirstOrDefault(o => o.Key == fan.LinkedSensorKey) ?? options.FirstOrDefault();
        if (selected != null)
            ComboSensors.SelectedItem = selected;

        SliderMinTemp.Value = Math.Clamp(fan.MinTempThreshold, 30, 90);
        SliderMaxTemp.Value = Math.Clamp(fan.MaxTempThreshold, 40, 105);
        UpdateTempLabels();

        switch (fan.ControlType)
        {
            case FanControlType.ConstantRpm:
                RadioConstant.IsChecked = true;
                break;
            case FanControlType.SensorBased:
                RadioSensor.IsChecked = true;
                break;
            default:
                RadioAuto.IsChecked = true;
                break;
        }

        _isInitialized = true;
        UpdatePanelStates();
    }

    private void OnModeRadioChanged(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized) return;
        UpdatePanelStates();
    }

    private void UpdatePanelStates()
    {
        if (PanelConstant == null || PanelSensor == null) return;
        PanelConstant.IsEnabled = RadioConstant.IsChecked == true;
        PanelConstant.Opacity = RadioConstant.IsChecked == true ? 1.0 : 0.45;

        PanelSensor.IsEnabled = RadioSensor.IsChecked == true;
        PanelSensor.Opacity = RadioSensor.IsChecked == true ? 1.0 : 0.45;
    }

    private void SliderConstantRpm_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtConstantRpmValue != null)
        {
            int val = (int)Math.Round(SliderConstantRpm.Value);
            TxtConstantRpmValue.Text = _fan.UsesPercentageControl ? $"{val}%" : $"{val} RPM";
        }
    }

    private void SliderTemp_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_isInitialized) return;
        if (SliderMaxTemp.Value <= SliderMinTemp.Value + 2)
        {
            SliderMaxTemp.Value = Math.Min(105, SliderMinTemp.Value + 5);
        }
        UpdateTempLabels();
    }

    private void UpdateTempLabels()
    {
        if (TxtMinTempVal != null)
            TxtMinTempVal.Text = $"{(int)Math.Round(SliderMinTemp.Value)}°C";
        if (TxtMaxTempVal != null)
            TxtMaxTempVal.Text = $"{(int)Math.Round(SliderMaxTemp.Value)}°C";
    }

    private void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        if (RadioConstant.IsChecked == true)
        {
            _fan.ControlType = FanControlType.ConstantRpm;
            _fan.ConstantRpmValue = (int)Math.Round(SliderConstantRpm.Value);
        }
        else if (RadioSensor.IsChecked == true)
        {
            _fan.ControlType = FanControlType.SensorBased;
            if (ComboSensors.SelectedItem is SensorComboOption opt)
            {
                _fan.LinkedSensorKey = opt.Key;
                _fan.LinkedSensorName = opt.Name;
            }
            _fan.MinTempThreshold = Math.Round(SliderMinTemp.Value);
            _fan.MaxTempThreshold = Math.Round(SliderMaxTemp.Value);
        }
        else
        {
            _fan.ControlType = FanControlType.Automatic;
        }

        _fan.RefreshDisplay();
        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
