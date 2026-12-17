using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ObsidianFan.Models;

public enum FanControlType
{
    Automatic = 0,
    ConstantRpm = 1,
    SensorBased = 2
}

public class FanItem : INotifyPropertyChanged
{
    private int _currentRpm;
    private int _currentPercent;
    private int _targetRpm;
    private FanControlType _controlType = FanControlType.Automatic;
    private int _constantRpmValue;
    private string _linkedSensorKey = "CPU_MAX";
    private string _linkedSensorName = "CPU Core (Máximo / Hotspot)";
    private double _sensorCurrentTemp;
    private double _minTempThreshold = 50.0;
    private double _maxTempThreshold = 75.0;
    private bool _isEmergencyOverrideActive;
    private bool _isHardwareConnected;
    private bool _canControl = true;
    private bool _usesPercentageControl;

    public int Index { get; set; }
    public string Name { get; set; } = string.Empty;
    public int MinRpm { get; set; } = 1800;
    public int MaxRpm { get; set; } = 5600;

    /// <summary>True on standard Windows PCs/laptops using PWM % (0-100); False on Apple SMC exact RPM.</summary>
    public bool UsesPercentageControl
    {
        get => _usesPercentageControl;
        set
        {
            if (_usesPercentageControl != value)
            {
                _usesPercentageControl = value;
                OnPropertyChanged();
                RefreshDisplay();
            }
        }
    }

    public bool CanControl
    {
        get => _canControl;
        set
        {
            if (_canControl != value)
            {
                _canControl = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsControllable));
                OnPropertyChanged(nameof(ControlDescriptionText));
            }
        }
    }

    public bool IsControllable => IsHardwareConnected && CanControl;

    public int CurrentPercent
    {
        get => _currentPercent;
        set
        {
            if (_currentPercent != value)
            {
                _currentPercent = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(RpmSummaryText));
                OnPropertyChanged(nameof(LoadPercentage));
            }
        }
    }

    /// <summary>Smoothed temperature used internally for anti-oscillation hysteresis.</summary>
    internal double SmoothedControlTemp { get; set; } = double.NaN;

    public int CurrentRpm
    {
        get => _currentRpm;
        set
        {
            if (_currentRpm != value)
            {
                _currentRpm = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(RpmSummaryText));
                OnPropertyChanged(nameof(LoadPercentage));
            }
        }
    }

    public int TargetRpm
    {
        get => _targetRpm;
        set
        {
            if (_targetRpm != value)
            {
                _targetRpm = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(TargetRpmLabel));
            }
        }
    }

    public bool IsHardwareConnected
    {
        get => _isHardwareConnected;
        set
        {
            if (_isHardwareConnected != value)
            {
                _isHardwareConnected = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsControllable));
                OnPropertyChanged(nameof(RpmSummaryText));
                OnPropertyChanged(nameof(TargetRpmLabel));
            }
        }
    }

    public bool IsEmergencyOverrideActive
    {
        get => _isEmergencyOverrideActive;
        set
        {
            if (_isEmergencyOverrideActive != value)
            {
                _isEmergencyOverrideActive = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ControlDescriptionText));
            }
        }
    }

    public FanControlType ControlType
    {
        get => _controlType;
        set
        {
            if (_controlType != value)
            {
                _controlType = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ControlDescriptionText));
                OnPropertyChanged(nameof(IsCustomMode));
                OnPropertyChanged(nameof(TargetRpmLabel));
            }
        }
    }

    public int ConstantRpmValue
    {
        get => _constantRpmValue;
        set
        {
            if (_constantRpmValue != value)
            {
                _constantRpmValue = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ControlDescriptionText));
            }
        }
    }

    public string LinkedSensorKey
    {
        get => _linkedSensorKey;
        set
        {
            if (_linkedSensorKey != value)
            {
                _linkedSensorKey = value;
                SmoothedControlTemp = double.NaN;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ControlDescriptionText));
            }
        }
    }

    public string LinkedSensorName
    {
        get => _linkedSensorName;
        set
        {
            if (_linkedSensorName != value)
            {
                _linkedSensorName = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ControlDescriptionText));
            }
        }
    }

    public double SensorCurrentTemp
    {
        get => _sensorCurrentTemp;
        set
        {
            if (Math.Abs(_sensorCurrentTemp - value) > 0.05)
            {
                _sensorCurrentTemp = value;
                OnPropertyChanged();
            }
        }
    }

    public double MinTempThreshold
    {
        get => _minTempThreshold;
        set
        {
            if (Math.Abs(_minTempThreshold - value) > 0.05)
            {
                _minTempThreshold = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ControlDescriptionText));
            }
        }
    }

    public double MaxTempThreshold
    {
        get => _maxTempThreshold;
        set
        {
            if (Math.Abs(_maxTempThreshold - value) > 0.05)
            {
                _maxTempThreshold = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ControlDescriptionText));
            }
        }
    }

    public string RpmSummaryText
    {
        get
        {
            if (!IsHardwareConnected)
                return "Sin conexión hardware";
            if (UsesPercentageControl)
                return CurrentRpm > 0 ? $"{CurrentRpm} RPM ({CurrentPercent}%)" : $"PWM: {CurrentPercent}%";
            return $"{MinRpm} / {CurrentRpm} / {MaxRpm}";
        }
    }

    public string TargetRpmLabel
    {
        get
        {
            if (!IsHardwareConnected)
                return "Desconectado";
            if (!CanControl)
                return "Solo lectura (BIOS)";
            if (ControlType == FanControlType.Automatic && !IsEmergencyOverrideActive)
                return "Controlado por sistema";
            return UsesPercentageControl ? $"Objetivo: {TargetRpm}%" : $"Objetivo: {TargetRpm} RPM";
        }
    }

    public double LoadPercentage
    {
        get
        {
            if (!IsHardwareConnected) return 0;
            if (UsesPercentageControl) return Math.Clamp(CurrentPercent, 0, 100);
            if (MaxRpm <= MinRpm) return 0;
            double pct = (double)(CurrentRpm - MinRpm) / (MaxRpm - MinRpm) * 100.0;
            return Math.Clamp(pct, 0, 100);
        }
    }

    public bool IsCustomMode => ControlType != FanControlType.Automatic;

    public string ControlDescriptionText
    {
        get
        {
            if (!CanControl && IsHardwareConnected)
                return "Solo monitorización (BIOS bloquea control manual)";

            if (IsEmergencyOverrideActive)
                return UsesPercentageControl
                    ? $"⚠️ PROTECCIÓN TÉRMICA ACTIVA ({TargetRpm}%)"
                    : $"⚠️ PROTECCIÓN TÉRMICA ACTIVA ({TargetRpm} RPM)";

            return ControlType switch
            {
                FanControlType.Automatic => "Automática (controlado por el sistema)",
                FanControlType.ConstantRpm => UsesPercentageControl
                    ? $"PWM constante ({ConstantRpmValue}%)"
                    : $"RPM constante ({ConstantRpmValue} RPM)",
                FanControlType.SensorBased => $"Sensor: {LinkedSensorName} ({MinTempThreshold:0}°C – {MaxTempThreshold:0}°C)",
                _ => "Automática"
            };
        }
    }

    public void RefreshDisplay()
    {
        OnPropertyChanged(nameof(RpmSummaryText));
        OnPropertyChanged(nameof(TargetRpmLabel));
        OnPropertyChanged(nameof(ControlDescriptionText));
        OnPropertyChanged(nameof(LoadPercentage));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class SensorItem : INotifyPropertyChanged
{
    private double _temperatureCelsius;
    private bool _useFahrenheit;
    private bool _usePreciseTemp;

    public string Key { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Category { get; set; } = "SMC"; // SMC, CPU, GPU, Disk, Battery, Header
    public string Source { get; set; } = "SMC";   // SMC, AMD ADL, NVMe SMART, Virtual
    public bool IsSectionHeader { get; set; }

    public double TemperatureCelsius
    {
        get => _temperatureCelsius;
        set
        {
            if (Math.Abs(_temperatureCelsius - value) > 0.01)
            {
                _temperatureCelsius = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(FormattedValue));
                OnPropertyChanged(nameof(HeatLevel));
            }
        }
    }

    public bool UseFahrenheit
    {
        get => _useFahrenheit;
        set
        {
            if (_useFahrenheit != value)
            {
                _useFahrenheit = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(FormattedValue));
            }
        }
    }

    public bool UsePreciseTemp
    {
        get => _usePreciseTemp;
        set
        {
            if (_usePreciseTemp != value)
            {
                _usePreciseTemp = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(FormattedValue));
            }
        }
    }

    public string FormattedValue
    {
        get
        {
            if (IsSectionHeader) return string.Empty;
            double val = UseFahrenheit ? (_temperatureCelsius * 9.0 / 5.0 + 32.0) : _temperatureCelsius;
            string unit = UseFahrenheit ? "°F" : "°C";
            return UsePreciseTemp ? $"{val:0.0} {unit}" : $"{Math.Round(val):0} {unit}";
        }
    }

    // 0 = Normal (<65C), 1 = Warm (65-80C), 2 = Hot (>=80C)
    public int HeatLevel
    {
        get
        {
            if (IsSectionHeader) return 0;
            if (_temperatureCelsius >= 80.0) return 2;
            if (_temperatureCelsius >= 65.0) return 1;
            return 0;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class FanPresetConfig
{
    public string Name { get; set; } = string.Empty;
    public bool IsBuiltIn { get; set; }
    public List<FanSavedState> FanStates { get; set; } = new();
}

public class FanSavedState
{
    public int FanIndex { get; set; }
    public FanControlType ControlType { get; set; }
    public int ConstantRpmValue { get; set; }
    public string LinkedSensorKey { get; set; } = "CPU_MAX";
    public string LinkedSensorName { get; set; } = "CPU Core (Máximo / Hotspot)";
    public double MinTempThreshold { get; set; } = 50.0;
    public double MaxTempThreshold { get; set; } = 75.0;
}

public class AppPreferences
{
    public bool UseFahrenheit { get; set; } = false;
    public bool PreciseTemperature { get; set; } = false;
    public bool ShowDriveTemperatures { get; set; } = true;
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public string ThemeName { get; set; } = "Negro Profundo";
    public int UiScalePercent { get; set; } = 100; // 100, 115, 130
    public string LanguageCode { get; set; } = "auto"; // auto, es, en, pt, de, it, fr, ja, zh, hi
    public int TrayFanIndex { get; set; } = 0;
    public string TraySensorKey { get; set; } = "CPU_MAX";
    public string ActivePresetName { get; set; } = "Protección Core 0 (Recomendado)";
    public int PollIntervalMs { get; set; } = 1500;

    // Thermal Safety Watchdog (Failsafe Protection)
    public bool EnableEmergencyProtection { get; set; } = true;
    public double EmergencyRampTempC { get; set; } = 88.0;
    public double EmergencyFullBlastTempC { get; set; } = 94.0;

    // Power Source Auto-Switch (Pro feature: AC vs Battery)
    public bool EnablePowerSourceAutoSwitch { get; set; } = false;
    public string AcPowerPresetName { get; set; } = "Protección Core 0 (Recomendado)";
    public string BatteryPowerPresetName { get; set; } = "Automática";

    public List<FanPresetConfig> CustomPresets { get; set; } = new();
    public List<FanSavedState> LastFanStates { get; set; } = new();
}
