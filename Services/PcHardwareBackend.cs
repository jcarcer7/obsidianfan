using System;
using System.Collections.Generic;
using System.Linq;
using LibreHardwareMonitor.Hardware;
using ObsidianFan.Models;

namespace ObsidianFan.Services;

/// <summary>
/// Universal hardware monitoring & PWM fan control backend for standard Windows PCs & laptops
/// powered by open-source LibreHardwareMonitorLib (MPL-2.0) with HVCI-compatible PawnIO support.
/// </summary>
public sealed class PcHardwareBackend : IDisposable
{
    private sealed class UpdateVisitor : IVisitor
    {
        public void VisitComputer(IComputer computer) => computer.Traverse(this);

        public void VisitHardware(IHardware hardware)
        {
            hardware.Update();
            foreach (var sub in hardware.SubHardware)
                sub.Accept(this);
        }

        public void VisitSensor(ISensor sensor) { }
        public void VisitParameter(IParameter parameter) { }
    }

    private sealed class PcFanBinding
    {
        public int Index { get; init; }
        public string Name { get; init; } = string.Empty;
        public ISensor? ControlSensor { get; init; }
        public ISensor? RpmSensor { get; init; }
        public bool CanControl => ControlSensor?.Control != null;
    }

    private Computer? _computer;
    private readonly UpdateVisitor _visitor = new();
    private readonly List<PcFanBinding> _fanBindings = new();
    private readonly Dictionary<string, ISensor> _tempSensors = new(StringComparer.Ordinal);
    private bool _isOpen;

    public bool IsOpen => _isOpen;
    public int DetectedFanCount => _fanBindings.Count;
    public int ControllableFanCount => _fanBindings.Count(f => f.CanControl);
    public string HardwareSummary { get; private set; } = string.Empty;

    public bool TryOpen(Action<string>? log = null)
    {
        Close();

        try
        {
            _computer = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = true,
                IsMotherboardEnabled = true,
                IsControllerEnabled = true,
                IsStorageEnabled = true,
                IsBatteryEnabled = true
            };

            _computer.Open();
            _computer.Accept(_visitor);
            _isOpen = true;

            DiscoverHardware(log);
            log?.Invoke($"PcHardwareBackend opened: {_tempSensors.Count} temp sensors, {_fanBindings.Count} fans ({ControllableFanCount} controllable)");
            return _tempSensors.Count > 0 || _fanBindings.Count > 0;
        }
        catch (Exception ex)
        {
            log?.Invoke($"PcHardwareBackend TryOpen failed: {ex.Message}");
            Close();
            return false;
        }
    }

    private void DiscoverHardware(Action<string>? log)
    {
        _fanBindings.Clear();
        _tempSensors.Clear();

        if (_computer == null) return;

        var hardwareNames = new List<string>();
        int fanIdx = 0;

        foreach (var hw in _computer.Hardware)
        {
            if (hw.HardwareType is HardwareType.Motherboard or HardwareType.Cpu or HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel)
                hardwareNames.Add(hw.Name);

            CollectFromHardware(hw, ref fanIdx, log);
        }

        HardwareSummary = hardwareNames.Count > 0
            ? string.Join(" / ", hardwareNames.Take(2))
            : "PC Windows";
    }

    private void CollectFromHardware(IHardware hw, ref int fanIdx, Action<string>? log)
    {
        // Collect real live temperature sensors (skip static NVMe SMART threshold/limit constants)
        foreach (var sensor in hw.Sensors.Where(s => s.SensorType == SensorType.Temperature))
        {
            if (IsStaticThresholdSensor(sensor.Name))
            {
                log?.Invoke($"LHM Skipped static threshold [{hw.Name}] {sensor.Name}: {sensor.Value:0.0} C");
                continue;
            }

            // Skip LHM's own aggregate duplicates (ObsidianFan computes CPU_MAX / CPU_AVG itself)
            if (hw.HardwareType == HardwareType.Cpu &&
                (string.Equals(sensor.Name, "Core Max", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(sensor.Name, "Core Average", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (sensor.Value.HasValue && sensor.Value.Value >= 5f && sensor.Value.Value <= 125f)
            {
                string key = $"LHM_{sensor.Identifier}";
                if (!_tempSensors.ContainsKey(key))
                {
                    _tempSensors[key] = sensor;
                    log?.Invoke($"LHM Temp [{hw.Name}] {sensor.Name}: {sensor.Value.Value:0.0} C");
                }
            }
        }

        // Collect fans and pair Control sensors with RPM tachometer sensors on the same controller/hardware
        var controls = hw.Sensors.Where(s => s.SensorType == SensorType.Control).ToList();
        var rpms = hw.Sensors.Where(s => s.SensorType == SensorType.Fan).ToList();
        var usedRpms = new HashSet<ISensor>();

        foreach (var ctrl in controls)
        {
            // Match by index or similar name (e.g. "Fan #1" <-> "Fan Control #1" or GPU Fan)
            var matchedRpm = rpms.FirstOrDefault(r => !usedRpms.Contains(r) && r.Index == ctrl.Index)
                             ?? rpms.FirstOrDefault(r => !usedRpms.Contains(r));
            if (matchedRpm != null)
                usedRpms.Add(matchedRpm);

            string fanName = BuildFriendlyFanName(hw, ctrl.Name, fanIdx);
            _fanBindings.Add(new PcFanBinding
            {
                Index = fanIdx++,
                Name = fanName,
                ControlSensor = ctrl,
                RpmSensor = matchedRpm
            });
            log?.Invoke($"LHM Controllable Fan [{fanName}]: Control={ctrl.Name} ({ctrl.Value:0}%), RPM={matchedRpm?.Value:0}");
        }

        // Add any remaining read-only RPM tachometer fans (honest display on locked-EC laptops)
        foreach (var rpm in rpms.Where(r => !usedRpms.Contains(r) && r.Value.HasValue && r.Value.Value > 0))
        {
            string fanName = BuildFriendlyFanName(hw, rpm.Name, fanIdx);
            _fanBindings.Add(new PcFanBinding
            {
                Index = fanIdx++,
                Name = fanName,
                ControlSensor = null,
                RpmSensor = rpm
            });
            log?.Invoke($"LHM Read-Only Fan [{fanName}]: RPM={rpm.Value:0}");
        }

        foreach (var sub in hw.SubHardware)
        {
            CollectFromHardware(sub, ref fanIdx, log);
        }
    }

    private static bool IsStaticThresholdSensor(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;

        return name.Contains("Warning Temperature", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Critical Temperature", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Temperature Limit", StringComparison.OrdinalIgnoreCase)
            || name.Contains("TjMax", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Distance to", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Threshold", StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildFriendlyFanName(IHardware hw, string sensorName, int index)
    {
        if (hw.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel)
            return $"GPU {sensorName}";
        if (!string.IsNullOrWhiteSpace(sensorName))
            return sensorName;
        return $"Ventilador #{index + 1}";
    }

    public List<FanItem> CreateFanItems()
    {
        var list = new List<FanItem>();
        foreach (var b in _fanBindings)
        {
            int curRpm = b.RpmSensor?.Value.HasValue == true ? (int)Math.Round(b.RpmSensor.Value.Value) : 0;
            int curPct = b.ControlSensor?.Value.HasValue == true ? (int)Math.Round(b.ControlSensor.Value.Value) : 0;

            list.Add(new FanItem
            {
                Index = b.Index,
                Name = b.Name,
                UsesPercentageControl = true,
                CanControl = b.CanControl,
                IsHardwareConnected = true,
                MinRpm = 0,
                MaxRpm = 100,
                CurrentRpm = curRpm,
                CurrentPercent = curPct,
                TargetRpm = curPct,
                ConstantRpmValue = Math.Clamp(curPct > 0 ? curPct : 50, 20, 100),
                LinkedSensorKey = "CPU_MAX",
                LinkedSensorName = "CPU Core (Máximo / Hotspot)",
                MinTempThreshold = 50,
                MaxTempThreshold = 80
            });
        }
        return list;
    }

    public List<SensorItem> CreateSensorItems(bool includeDrives)
    {
        var items = new List<SensorItem>();
        var cpuItems = new List<SensorItem>();
        var otherItems = new List<SensorItem>();

        foreach (var kv in _tempSensors)
        {
            var s = kv.Value;
            string cat = MapCategory(s.Hardware.HardwareType);
            if (cat == "Disk" && !includeDrives)
                continue;

            var item = new SensorItem
            {
                Key = kv.Key,
                DisplayName = $"{s.Hardware.Name} — {s.Name}",
                Category = cat,
                Source = "LibreHardwareMonitor",
                TemperatureCelsius = Math.Round(s.Value ?? 0, 1)
            };

            if (cat == "CPU")
                cpuItems.Add(item);
            else
                otherItems.Add(item);
        }

        if (cpuItems.Count > 0)
        {
            items.Add(new SensorItem
            {
                Key = "CPU_MAX",
                DisplayName = "CPU Core (Máximo / Hotspot)",
                Category = "CPU",
                Source = "LHM (Compuesto)",
                TemperatureCelsius = Math.Round(cpuItems.Max(x => x.TemperatureCelsius), 1)
            });

            items.Add(new SensorItem
            {
                Key = "CPU_AVG",
                DisplayName = "CPU Core (Promedio)",
                Category = "CPU",
                Source = "LHM (Compuesto)",
                TemperatureCelsius = Math.Round(AverageOfCores(cpuItems), 1)
            });

            items.AddRange(cpuItems);
        }

        items.AddRange(otherItems);
        return items;
    }

    /// <summary>Average of individual "Core #N" sensors only (excludes Package / CCD aggregates).</summary>
    public static double AverageOfCores(IEnumerable<SensorItem> cpuItems)
    {
        var list = cpuItems.ToList();
        var cores = list.Where(x => x.DisplayName.Contains("Core #", StringComparison.OrdinalIgnoreCase)).ToList();
        var source = cores.Count > 0 ? cores : list;
        return source.Count > 0 ? source.Average(x => x.TemperatureCelsius) : 0;
    }

    private static string MapCategory(HardwareType type) => type switch
    {
        HardwareType.Cpu => "CPU",
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => "GPU",
        HardwareType.Storage => "Disk",
        HardwareType.Battery => "Battery",
        _ => "SMC"
    };

    public void RefreshAllHardware()
    {
        if (!_isOpen || _computer == null) return;
        try
        {
            _computer.Accept(_visitor);
        }
        catch { }
    }

    public bool TryGetSensorTemp(string key, out double tempC)
    {
        tempC = 0;
        if (_tempSensors.TryGetValue(key, out var s) && s.Value.HasValue && s.Value.Value >= 5f && s.Value.Value <= 125f)
        {
            tempC = s.Value.Value;
            return true;
        }
        return false;
    }

    public void ReadFanLiveMetrics(int fanIndex, out int rpm, out int percent)
    {
        rpm = 0;
        percent = 0;
        var b = _fanBindings.FirstOrDefault(f => f.Index == fanIndex);
        if (b == null) return;

        if (b.RpmSensor?.Value.HasValue == true)
            rpm = (int)Math.Round(b.RpmSensor.Value.Value);
        if (b.ControlSensor?.Value.HasValue == true)
            percent = (int)Math.Round(b.ControlSensor.Value.Value);
    }

    public void ApplyFanControl(int fanIndex, int targetPercent, bool forceManual)
    {
        var b = _fanBindings.FirstOrDefault(f => f.Index == fanIndex);
        if (b?.ControlSensor?.Control == null) return;

        try
        {
            if (!forceManual)
                b.ControlSensor.Control.SetDefault();
            else
                b.ControlSensor.Control.SetSoftware(Math.Clamp(targetPercent, 0, 100));
        }
        catch { }
    }

    public void SafeRestoreAllToAuto()
    {
        foreach (var b in _fanBindings)
        {
            try
            {
                b.ControlSensor?.Control?.SetDefault();
            }
            catch { }
        }
    }

    public void Close()
    {
        if (_isOpen)
        {
            SafeRestoreAllToAuto();
            try { _computer?.Close(); } catch { }
            _isOpen = false;
        }
        _computer = null;
        _fanBindings.Clear();
        _tempSensors.Clear();
    }

    public void Dispose() => Close();
}
