using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using ObsidianFan.Models;

namespace ObsidianFan.Services;

public enum SmcBackendMode
{
    Disconnected = 0,
    PawnIoT2Smc = 1,
    BootCampHalDriver = 2,
    PcLibreHardwareMonitor = 3
}

public class SmcKeyMetadata
{
    public string Key { get; set; } = string.Empty;
    public byte Length { get; set; }
    public string DataType { get; set; } = string.Empty;
}

/// <summary>
/// Universal dual-engine hardware controller for ObsidianFan Pro:
/// - Apple Intel Macs (2018-2020 T2): PawnIO + AppleT2Smc.bin (MMIO) + AMD ADL2 + NVMe Storage API
/// - Apple Intel Macs (2012-2017 pre-T2): BootCamp MacHALDriver (PMIO)
/// - Standard Windows Desktop PCs & Laptops: LibreHardwareMonitorLib 0.9.6 (MPL-2.0, PawnIO HVCI)
/// ZERO fake simulation. Includes Thermal Safety Watchdog, hysteresis, conflict protection, and safe Auto restore.
/// </summary>
public sealed class SmcHardwareService : IDisposable
{
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;

    private const uint IOCTL_MACHAL_READ_KEY = 0x9C402454;
    private const uint IOCTL_MACHAL_WRITE_KEY = 0x9C402458;
    private const uint IOCTL_MACHAL_GET_KEY_INFO = 0x9C402460;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern IntPtr CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        IntPtr hDevice,
        uint dwIoControlCode,
        byte[]? lpInBuffer,
        uint nInBufferSize,
        byte[]? lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    private readonly PawnIoT2SmcBackend _pawnIo = new();
    private readonly PcHardwareBackend _pcBackend = new();
    private IntPtr _halHandle = new IntPtr(-1);
    private readonly Dictionary<string, SmcKeyMetadata> _keyInfoCache = new();
    private readonly AmdGpuSensorService _amdGpuService = new();
    private readonly StorageTempService _storageService = new();
    private readonly StringBuilder _diagLog = new();

    private int _detectedFanCount;
    private int _consecutiveReadFailures;
    private bool _emergencyLatchActive;
    private bool _loggedFirstWrite;

    public SmcBackendMode BackendMode { get; private set; } = SmcBackendMode.Disconnected;
    public bool IsAppleHardware { get; private set; }
    public bool IsConnected => BackendMode != SmcBackendMode.Disconnected;
    public bool IsPawnIoInstalled => PawnIoT2SmcBackend.IsPawnIoInstalled();
    public bool NeedsPawnIoInstall => !IsPawnIoInstalled && (!IsConnected || BackendMode == SmcBackendMode.PcLibreHardwareMonitor);
    public string DisplayMachineName =>
        !string.IsNullOrWhiteSpace(SystemManufacturer) &&
        MachineModel.StartsWith(SystemManufacturer, StringComparison.OrdinalIgnoreCase)
            ? MachineModel
            : $"{SystemManufacturer} {MachineModel}".Trim();
    public bool IsReadOnlyDueToConflict { get; private set; }
    public bool IsEmergencyProtectionActive { get; private set; }
    public string EmergencyReason { get; private set; } = string.Empty;
    public double MaxCriticalTempCelsius { get; private set; }

    public string SystemManufacturer { get; private set; } = "PC";
    public string MachineModel { get; private set; } = "Windows PC";
    public string CpuModelName { get; private set; } = "CPU";
    public string StatusSummary { get; private set; } = "Sin conexión al controlador de hardware";
    public string DisconnectReason { get; private set; } = string.Empty;
    public string ProtocolName { get; private set; } = "Desconectado";
    public string DiagnosticLogPath { get; }

    private static readonly Dictionary<string, (string Name, string Category)> KnownSmcSensors = new()
    {
        ["TC1C"] = ("CPU Core 1", "CPU"),
        ["TC2C"] = ("CPU Core 2", "CPU"),
        ["TC3C"] = ("CPU Core 3", "CPU"),
        ["TC4C"] = ("CPU Core 4", "CPU"),
        ["TC5C"] = ("CPU Core 5", "CPU"),
        ["TC6C"] = ("CPU Core 6", "CPU"),
        ["TC7C"] = ("CPU Core 7", "CPU"),
        ["TC8C"] = ("CPU Core 8", "CPU"),
        ["TC0C"] = ("CPU Core 0", "CPU"),
        ["TCXC"] = ("CPU PECI", "CPU"),
        ["TC0P"] = ("CPU Proximity", "CPU"),
        ["TC0E"] = ("CPU Diode (E)", "CPU"),
        ["TC0F"] = ("CPU Diode (F)", "CPU"),
        ["TC0D"] = ("CPU Die", "CPU"),
        ["TCGC"] = ("Intel UHD Graphics (PECI)", "GPU"),
        ["TG0P"] = ("GPU Proximity", "GPU"),
        ["TG0D"] = ("GPU Diode", "GPU"),
        ["TGDD"] = ("GPU AMD Radeon Die", "GPU"),
        ["TG0E"] = ("GPU Radeon External", "GPU"),
        ["TM0P"] = ("Memory Proximity", "SMC"),
        ["Th1H"] = ("Left Heatsink Proximity", "SMC"),
        ["Th2H"] = ("Right Heatsink Proximity", "SMC"),
        ["Th0H"] = ("Main Heatsink Proximity", "SMC"),
        ["Ts0P"] = ("Palm Rest / Trackpad", "SMC"),
        ["Ts0S"] = ("Palm Rest Sensor 2", "SMC"),
        ["Ts1P"] = ("Bottom Case / Enclosure", "SMC"),
        ["TW0P"] = ("Airport Wi-Fi Proximity", "SMC"),
        ["TI0P"] = ("Thunderbolt Left Proximity", "SMC"),
        ["TI1P"] = ("Thunderbolt Right Proximity", "SMC"),
        ["TPCD"] = ("Platform Controller Hub (PCH)", "SMC"),
        ["TA0P"] = ("Ambient Air", "SMC"),
        ["Tp0P"] = ("Power Supply / VRM Proximity", "SMC"),
        ["Tp0C"] = ("CPU Power Stage VRM", "SMC"),
        ["Tp1C"] = ("GPU Power Stage VRM", "SMC"),
        ["TB0T"] = ("Battery Max", "Battery"),
        ["TB1T"] = ("Battery Sensor 1", "Battery"),
        ["TB2T"] = ("Battery Sensor 2", "Battery"),
        ["TH0A"] = ("Apple SSD Controller (SMC)", "Disk"),
        ["TH0B"] = ("Apple SSD NAND (SMC)", "Disk"),
    };

    public SmcHardwareService()
    {
        string folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ObsidianFan");
        Directory.CreateDirectory(folder);
        DiagnosticLogPath = Path.Combine(folder, "hardware_diagnostic.log");

        DetectMachineInfo();
        ConnectToHardware();
    }

    private void DetectMachineInfo()
    {
        try
        {
            using var biosKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            string? mfg = biosKey?.GetValue("SystemManufacturer")?.ToString();
            if (!string.IsNullOrWhiteSpace(mfg))
                SystemManufacturer = mfg.Trim();

            string? prod = biosKey?.GetValue("SystemProductName")?.ToString();
            if (!string.IsNullOrWhiteSpace(prod))
                MachineModel = prod.Trim();

            using var cpuKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            string? cpuName = cpuKey?.GetValue("ProcessorNameString")?.ToString();
            if (!string.IsNullOrWhiteSpace(cpuName))
                CpuModelName = cpuName.Trim();
        }
        catch { }

        IsAppleHardware =
            SystemManufacturer.Contains("Apple", StringComparison.OrdinalIgnoreCase) ||
            MachineModel.StartsWith("Mac", StringComparison.OrdinalIgnoreCase) ||
            MachineModel.StartsWith("iMac", StringComparison.OrdinalIgnoreCase);
    }

    private void LogDiag(string line) =>
        _diagLog.AppendLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {line}");

    private void FlushDiagLog()
    {
        try { File.WriteAllText(DiagnosticLogPath, _diagLog.ToString(), Encoding.UTF8); } catch { }
    }

    public bool ConnectToHardware()
    {
        CloseBackends();
        _keyInfoCache.Clear();
        _diagLog.Clear();
        _detectedFanCount = 0;
        _consecutiveReadFailures = 0;
        _loggedFirstWrite = false;

        bool isAdmin = SystemIntegrationService.IsRunningAsAdministrator();
        LogDiag($"ObsidianFan Pro Connect | Mfg={SystemManufacturer} | Model={MachineModel} | IsApple={IsAppleHardware} | IsAdmin={isAdmin}");
        LogDiag($"CPU={CpuModelName} | PawnIO={PawnIoT2SmcBackend.IsPawnIoInstalled()} | AMD ADL2={_amdGpuService.IsAvailable}");

        // ============================================================
        // ROUTE A: APPLE INTEL MAC (T2 MMIO via PawnIO -> BootCamp HAL)
        // ============================================================
        if (IsAppleHardware)
        {
            if (_pawnIo.TryConnect(LogDiag))
            {
                BackendMode = SmcBackendMode.PawnIoT2Smc;
                ProtocolName = "PawnIO T2 MMIO";

                if (TryReadFanCountFromDriver(out int fans) && fans > 0)
                {
                    _detectedFanCount = fans;
                    DisconnectReason = string.Empty;
                    StatusSummary = $"Hardware SMC real conectado (PawnIO Apple T2) — {fans} ventiladores";
                    LogDiag($"SUCCESS: Apple T2 connected via PawnIO AppleT2Smc.bin, FNum={fans}");
                    FlushDiagLog();
                    return true;
                }

                LogDiag("PawnIO loaded AppleT2Smc.bin, but FNum read failed.");
                _pawnIo.Close();
            }

            // Fallback: BootCamp MacHALDriver for pre-T2 Macs (2012-2017)
            IntPtr hMacHal = CreateFile(@"\\.\MacHALDriver", GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            int errHal = Marshal.GetLastWin32Error();
            LogDiag($"CreateFile(\\\\.\\MacHALDriver) -> handle={hMacHal}, Win32Err={errHal}");

            if (hMacHal != new IntPtr(-1) && hMacHal != IntPtr.Zero)
            {
                _halHandle = hMacHal;
                BackendMode = SmcBackendMode.BootCampHalDriver;

                if (TryReadFanCountFromDriver(out int fans) && fans > 0)
                {
                    _detectedFanCount = fans;
                    ProtocolName = "BootCamp HAL";
                    DisconnectReason = string.Empty;
                    StatusSummary = $"Hardware SMC real conectado (BootCamp HAL) — {fans} ventiladores";
                    LogDiag($"SUCCESS: Pre-T2 Apple Mac connected via MacHALDriver, FNum={fans}");
                    FlushDiagLog();
                    return true;
                }

                CloseBackends();
            }
        }
        // ============================================================
        // ROUTE B: STANDARD WINDOWS DESKTOP PC & LAPTOP (LibreHardwareMonitorLib)
        // ============================================================
        else
        {
            if (_pcBackend.TryOpen(LogDiag))
            {
                BackendMode = SmcBackendMode.PcLibreHardwareMonitor;
                _detectedFanCount = _pcBackend.DetectedFanCount;
                ProtocolName = "PC Hardware (LHM)";
                DisconnectReason = string.Empty;

                if (!IsPawnIoInstalled && _pcBackend.DetectedFanCount == 0)
                {
                    StatusSummary = "Falta controlador firmado PawnIO — Instala PawnIO (1 clic) para leer CPU, placa y ventiladores";
                }
                else if (_pcBackend.ControllableFanCount > 0)
                {
                    StatusSummary = $"PC Windows conectado ({_pcBackend.ControllableFanCount} ventiladores controlables)";
                }
                else if (_pcBackend.DetectedFanCount > 0)
                {
                    StatusSummary = $"PC Windows en modo monitorización ({_pcBackend.DetectedFanCount} sensores RPM — BIOS bloquea escritura)";
                }
                else
                {
                    StatusSummary = "PC Windows en modo monitorización térmica (BIOS OEM no expone ventiladores PWM)";
                }

                LogDiag($"SUCCESS: Windows PC connected via LibreHardwareMonitorLib ({StatusSummary})");
                FlushDiagLog();
                return true;
            }
        }

        // ============================================================
        // HONEST DISCONNECTED STATE (ZERO FAKE SIMULATION)
        // ============================================================
        BackendMode = SmcBackendMode.Disconnected;
        ProtocolName = "Sin conexión";

        if (!isAdmin)
        {
            DisconnectReason = "Se requieren permisos de Administrador para leer y controlar el hardware térmico.";
            StatusSummary = "⚠️ SIN ACCESO AL HARDWARE — Ejecuta como Administrador";
        }
        else if (IsAppleHardware && !PawnIoT2SmcBackend.IsPawnIoInstalled())
        {
            DisconnectReason = "Instala el controlador oficial firmado PawnIO (compatible con HVCI Windows 11) desde pawnio.eu para controlar tu Mac con chip Apple T2.";
            StatusSummary = "⚠️ INSTALA PAWNIO OFICIAL (1 CLIC) PARA CONECTAR AL CHIP T2";
        }
        else
        {
            DisconnectReason = IsAppleHardware
                ? $"No se pudo establecer comunicación con el SMC de Apple ({_pawnIo.LastError})."
                : "No se detectaron sensores compatibles en este equipo. Asegúrate de instalar PawnIO oficial y ejecutar como Administrador.";
            StatusSummary = "⚠️ SIN CONEXIÓN AL HARDWARE";
        }

        LogDiag($"DISCONNECTED: {DisconnectReason}");
        FlushDiagLog();
        return false;
    }

    private bool TryReadFanCountFromDriver(out int count)
    {
        count = 0;
        if (TryReadRawKey("FNum", out byte[] data, out string dt) && data.Length >= 1)
        {
            count = data[0];
            LogDiag($"FNum read: type='{dt}' bytes=[{BitConverter.ToString(data)}] => count={count}");
            return count > 0 && count <= 10;
        }
        return false;
    }

    private bool TryGetKeyMetadata(string key, out SmcKeyMetadata meta)
    {
        if (_keyInfoCache.TryGetValue(key, out meta!))
            return true;

        meta = new SmcKeyMetadata { Key = key, Length = 4, DataType = "flt " };

        if (BackendMode == SmcBackendMode.PawnIoT2Smc)
        {
            if (_pawnIo.TryGetKeyInfo(key, out var pMeta))
            {
                meta = pMeta;
                _keyInfoCache[key] = meta;
                return true;
            }
            return false;
        }

        if (BackendMode == SmcBackendMode.BootCampHalDriver && _halHandle != new IntPtr(-1) && _halHandle != IntPtr.Zero)
        {
            byte[] inBuf = new byte[5];
            Encoding.ASCII.GetBytes(key.PadRight(4).Substring(0, 4), 0, 4, inBuf, 0);
            byte[] outBuf = new byte[12];
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (DeviceIoControl(_halHandle, IOCTL_MACHAL_GET_KEY_INFO, inBuf, 5, outBuf, 12, out uint ret, IntPtr.Zero) && ret == 12)
                {
                    if (outBuf[0] == inBuf[0] && outBuf[1] == inBuf[1] && outBuf[2] == inBuf[2])
                        continue;

                    byte len = outBuf[0];
                    if (len > 0 && len <= 32)
                    {
                        string type = new string(new[] { (char)outBuf[7], (char)outBuf[6], (char)outBuf[5], (char)outBuf[4] });
                        meta = new SmcKeyMetadata { Key = key, Length = len, DataType = type };
                        _keyInfoCache[key] = meta;
                        return true;
                    }
                }
            }
        }

        return false;
    }

    public bool TryReadRawKey(string key, out byte[] data, out string dataType)
    {
        data = Array.Empty<byte>();
        dataType = "flt ";

        if (BackendMode is not (SmcBackendMode.PawnIoT2Smc or SmcBackendMode.BootCampHalDriver))
            return false;

        if (!TryGetKeyMetadata(key, out var meta))
        {
            meta = key switch
            {
                "FNum" or "F0Md" or "F1Md" => new SmcKeyMetadata { Key = key, Length = 1, DataType = "ui8 " },
                "FS! " => new SmcKeyMetadata { Key = key, Length = 2, DataType = "ui16" },
                "#KEY" => new SmcKeyMetadata { Key = key, Length = 4, DataType = "ui32" },
                _ => new SmcKeyMetadata { Key = key, Length = 4, DataType = "flt " }
            };
        }

        if (meta.Length == 0 || meta.Length > 32)
            return false;

        dataType = meta.DataType;

        if (BackendMode == SmcBackendMode.PawnIoT2Smc)
            return _pawnIo.TryReadKey(key, meta.Length, out data);

        if (BackendMode == SmcBackendMode.BootCampHalDriver && _halHandle != new IntPtr(-1) && _halHandle != IntPtr.Zero)
        {
            byte[] outBuf = new byte[meta.Length];
            byte[] inBuf = new byte[5];
            Encoding.ASCII.GetBytes(key.PadRight(4).Substring(0, 4), 0, 4, inBuf, 0);
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (DeviceIoControl(_halHandle, IOCTL_MACHAL_READ_KEY, inBuf, 5, outBuf, meta.Length, out uint ret, IntPtr.Zero) && ret == meta.Length)
                {
                    data = outBuf;
                    return true;
                }
            }
        }

        return false;
    }

    public bool TryWriteRawKey(string key, byte[] payload)
    {
        if (payload.Length == 0 || payload.Length > 32)
            return false;

        if (BackendMode == SmcBackendMode.PawnIoT2Smc)
        {
            bool ok = _pawnIo.TryWriteKey(key, payload, out int hr);
            if (!_loggedFirstWrite)
            {
                _loggedFirstWrite = true;
                LogDiag($"First PawnIO SMC Write: key='{key}' bytes=[{BitConverter.ToString(payload)}] -> ok={ok}, HR=0x{hr:X8}");
                FlushDiagLog();
            }
            return ok;
        }

        if (BackendMode == SmcBackendMode.BootCampHalDriver && _halHandle != new IntPtr(-1) && _halHandle != IntPtr.Zero)
        {
            byte[] keyBytes = Encoding.ASCII.GetBytes(key.PadRight(4).Substring(0, 4));
            byte[] halBuf = new byte[5 + payload.Length];
            Array.Copy(keyBytes, 0, halBuf, 0, 4);
            halBuf[4] = 0;
            Array.Copy(payload, 0, halBuf, 5, payload.Length);
            return DeviceIoControl(_halHandle, IOCTL_MACHAL_WRITE_KEY, halBuf, (uint)halBuf.Length, null, 0, out _, IntPtr.Zero);
        }

        return false;
    }

    public static double DecodeSmcValue(byte[] data, string dataType)
    {
        if (data == null || data.Length == 0)
            return double.NaN;

        string type = dataType.Trim();

        if (type == "flt" && data.Length == 4)
        {
            float val = BitConverter.ToSingle(data, 0);
            if (float.IsNaN(val) || float.IsInfinity(val) || val < -50 || val > 15000)
            {
                byte[] rev = { data[3], data[2], data[1], data[0] };
                val = BitConverter.ToSingle(rev, 0);
            }
            return val;
        }

        if (type == "sp78" && data.Length >= 2)
            return ((short)((data[0] << 8) | data[1])) / 256.0;

        if (type == "fpe2" && data.Length >= 2)
            return ((ushort)((data[0] << 8) | data[1])) / 4.0;

        if (type == "ui8" && data.Length >= 1)
            return data[0];

        if (type == "ui16" && data.Length >= 2)
            return (data[0] << 8) | data[1];

        if (type == "ui32" && data.Length >= 4)
            return (uint)((data[0] << 24) | (data[1] << 16) | (data[2] << 8) | data[3]);

        if (data.Length == 4)
            return BitConverter.ToSingle(data, 0);
        if (data.Length == 2)
            return ((data[0] << 8) | data[1]) / 4.0;

        return data[0];
    }

    public static byte[] EncodeSmcFanRpm(int rpm, string dataType, int length)
    {
        if (dataType.Trim() == "flt" || length == 4)
            return BitConverter.GetBytes((float)rpm);

        ushort raw = (ushort)Math.Clamp(rpm * 4, 0, ushort.MaxValue);
        return new byte[] { (byte)((raw >> 8) & 0xFF), (byte)(raw & 0xFF) };
    }

    public List<FanItem> InitializeFans()
    {
        if (BackendMode == SmcBackendMode.PcLibreHardwareMonitor)
        {
            var pcFans = _pcBackend.CreateFanItems();
            FlushDiagLog();
            return pcFans;
        }

        var fans = new List<FanItem>();

        if (IsConnected && _detectedFanCount > 0)
        {
            string[] modelNames = GetFanNamesForModel(MachineModel, _detectedFanCount);
            for (int i = 0; i < _detectedFanCount; i++)
            {
                int minRpm = ReadFanMetric(i, "Mn", 1800);
                int maxRpm = ReadFanMetric(i, "Mx", 5600);
                int curRpm = ReadFanMetric(i, "Ac", minRpm);

                LogDiag($"Apple Fan[{i}] '{modelNames[i]}': Min={minRpm}, Actual={curRpm}, Max={maxRpm}");

                fans.Add(new FanItem
                {
                    Index = i,
                    Name = modelNames[i],
                    MinRpm = minRpm,
                    MaxRpm = maxRpm,
                    CurrentRpm = curRpm,
                    TargetRpm = curRpm,
                    UsesPercentageControl = false,
                    CanControl = true,
                    IsHardwareConnected = true,
                    ConstantRpmValue = (minRpm + maxRpm) / 2,
                    LinkedSensorKey = i == 0 ? "CPU_MAX" : "AMD_GPU_EDGE",
                    LinkedSensorName = i == 0 ? "CPU Core (Máximo / Hotspot)" : "GPU",
                    MinTempThreshold = i == 0 ? 50 : 55,
                    MaxTempThreshold = i == 0 ? 75 : 80
                });
            }
            FlushDiagLog();
            return fans;
        }

        // Disconnected placeholder
        string[] names = IsAppleHardware ? GetFanNamesForModel(MachineModel, 2) : new[] { "Ventilador del sistema" };
        for (int i = 0; i < names.Length; i++)
        {
            fans.Add(new FanItem
            {
                Index = i,
                Name = names[i],
                IsHardwareConnected = false,
                CanControl = false,
                ControlType = FanControlType.Automatic
            });
        }
        return fans;
    }

    private int ReadFanMetric(int fanIndex, string suffix, int fallback)
    {
        string key = $"F{fanIndex}{suffix}";
        if (TryReadRawKey(key, out byte[] data, out string type))
        {
            double val = DecodeSmcValue(data, type);
            if (!double.IsNaN(val) && val >= 0 && val <= 12000)
                return (int)Math.Round(val);
        }
        return fallback;
    }

    private static string[] GetFanNamesForModel(string model, int fanCount)
    {
        if (model.StartsWith("MacBookPro15,1") || model.StartsWith("MacBookPro15,2") ||
            model.StartsWith("MacBookPro15,3") || model.StartsWith("MacBookPro16,1") ||
            model.StartsWith("MacBookPro16,2") || model.StartsWith("MacBookPro16,4") ||
            model.StartsWith("MacBookPro18") || model.StartsWith("iMac21"))
        {
            return fanCount >= 2 ? new[] { "Left side", "Right side" } : new[] { "Left side" };
        }

        if (model.StartsWith("MacBookAir") || model.StartsWith("Macmini"))
            return new[] { "Exhaust" };

        if (model.StartsWith("MacPro"))
            return new[] { "Exhaust", "Intake 1", "Intake 2", "Intake 3" };

        if (fanCount == 2)
            return new[] { "Left side", "Right side" };

        var names = new string[Math.Max(1, fanCount)];
        for (int i = 0; i < names.Length; i++)
            names[i] = $"Fan {i + 1}";
        return names;
    }

    public List<SensorItem> InitializeSensors(bool includeDrives)
    {
        if (BackendMode == SmcBackendMode.PcLibreHardwareMonitor)
        {
            var pcSensors = _pcBackend.CreateSensorItems(includeDrives);
            FlushDiagLog();
            return pcSensors;
        }

        var sensors = new List<SensorItem>();
        var discoveredKeys = new HashSet<string>(StringComparer.Ordinal);

        // 1. Real Apple SMC Sensors
        if (IsConnected)
        {
            var realCpuSensors = new List<SensorItem>();
            var otherSmcSensors = new List<SensorItem>();

            foreach (var kv in KnownSmcSensors)
            {
                if (kv.Value.Category == "Disk" && !includeDrives)
                    continue;

                if (TryReadRawKey(kv.Key, out byte[] raw, out string type))
                {
                    double temp = DecodeSmcValue(raw, type);
                    if (!double.IsNaN(temp) && temp >= 5.0 && temp <= 125.0)
                    {
                        var item = new SensorItem
                        {
                            Key = kv.Key,
                            DisplayName = kv.Value.Name,
                            Category = kv.Value.Category,
                            Source = "SMC",
                            TemperatureCelsius = Math.Round(temp, 1)
                        };

                        discoveredKeys.Add(kv.Key);
                        if (kv.Value.Category == "CPU")
                            realCpuSensors.Add(item);
                        else
                            otherSmcSensors.Add(item);

                        LogDiag($"SMC Sensor [{kv.Key}] ({kv.Value.Name}): {temp:0.0} C (type='{type}')");
                    }
                }
            }

            if (realCpuSensors.Count > 0)
            {
                sensors.Add(new SensorItem
                {
                    Key = "CPU_MAX",
                    DisplayName = "CPU Core (Máximo / Hotspot)",
                    Category = "CPU",
                    Source = "SMC (Compuesto)",
                    TemperatureCelsius = Math.Round(realCpuSensors.Max(s => s.TemperatureCelsius), 1)
                });

                sensors.Add(new SensorItem
                {
                    Key = "CPU_AVG",
                    DisplayName = "CPU Core (Promedio)",
                    Category = "CPU",
                    Source = "SMC (Compuesto)",
                    TemperatureCelsius = Math.Round(realCpuSensors.Average(s => s.TemperatureCelsius), 1)
                });

                sensors.AddRange(realCpuSensors);
            }

            sensors.AddRange(otherSmcSensors);
        }

        // 2. Real AMD Radeon GPU Sensors via ADL2
        if (_amdGpuService.TryReadTemperatures(out double? edgeC, out double? hotspotC))
        {
            sensors.Add(new SensorItem
            {
                Key = "SEP_AMD",
                DisplayName = "GPU AMD Radeon (ADL Directo):",
                Category = "Header",
                Source = "AMD ADL",
                IsSectionHeader = true
            });

            if (edgeC.HasValue)
            {
                sensors.Add(new SensorItem
                {
                    Key = "AMD_GPU_EDGE",
                    DisplayName = "AMD Radeon GPU (Edge)",
                    Category = "GPU",
                    Source = "AMD ADL",
                    TemperatureCelsius = Math.Round(edgeC.Value, 1)
                });
            }

            if (hotspotC.HasValue)
            {
                sensors.Add(new SensorItem
                {
                    Key = "AMD_GPU_HOTSPOT",
                    DisplayName = "AMD Radeon GPU (Hotspot)",
                    Category = "GPU",
                    Source = "AMD ADL",
                    TemperatureCelsius = Math.Round(hotspotC.Value, 1)
                });
            }
        }

        // 3. Real NVMe / SATA Drive Temperatures via Windows Storage API
        if (includeDrives)
        {
            var drives = _storageService.ReadAllDrives();
            if (drives.Count > 0)
            {
                sensors.Add(new SensorItem
                {
                    Key = "SEP_DRIVES",
                    DisplayName = "Unidades de Disco (NVMe / SMART):",
                    Category = "Header",
                    Source = "Windows Storage",
                    IsSectionHeader = true
                });

                foreach (var d in drives)
                {
                    sensors.Add(new SensorItem
                    {
                        Key = d.Key,
                        DisplayName = d.DisplayName,
                        Category = "Disk",
                        Source = "NVMe SMART",
                        TemperatureCelsius = Math.Round(d.TemperatureCelsius, 1)
                    });
                }
            }
        }

        FlushDiagLog();
        return sensors;
    }

    public void UpdateTelemetry(IList<FanItem> fans, IList<SensorItem> sensors, AppPreferences prefs)
    {
        IsReadOnlyDueToConflict = IsAppleHardware && SystemIntegrationService.IsCompetingFanControllerRunning();

        if (BackendMode == SmcBackendMode.PcLibreHardwareMonitor)
        {
            _pcBackend.RefreshAllHardware();
        }

        double cpuSum = 0;
        double cpuMax = 0;
        int cpuCount = 0;
        double pcCoreSum = 0;
        int pcCoreCount = 0;
        double maxCriticalTemp = 0;

        SensorItem? cpuMaxSensor = null;
        SensorItem? cpuAvgSensor = null;

        double? amdEdge = null;
        double? amdHotspot = null;
        if (BackendMode != SmcBackendMode.PcLibreHardwareMonitor)
        {
            _amdGpuService.TryReadTemperatures(out amdEdge, out amdHotspot);
        }

        foreach (var sensor in sensors)
        {
            if (sensor.IsSectionHeader) continue;

            if (sensor.Key == "CPU_MAX") { cpuMaxSensor = sensor; continue; }
            if (sensor.Key == "CPU_AVG") { cpuAvgSensor = sensor; continue; }

            if (BackendMode == SmcBackendMode.PcLibreHardwareMonitor)
            {
                if (_pcBackend.TryGetSensorTemp(sensor.Key, out double pcTemp))
                {
                    sensor.TemperatureCelsius = Math.Round(pcTemp, 1);
                    if (sensor.Category == "CPU")
                    {
                        cpuSum += pcTemp;
                        cpuCount++;
                        if (sensor.DisplayName.Contains("Core #", StringComparison.OrdinalIgnoreCase))
                        {
                            pcCoreSum += pcTemp;
                            pcCoreCount++;
                        }
                        if (pcTemp > cpuMax) cpuMax = pcTemp;
                        if (pcTemp > maxCriticalTemp) maxCriticalTemp = pcTemp;
                    }
                    else if (sensor.Category == "GPU" && pcTemp > maxCriticalTemp)
                    {
                        maxCriticalTemp = pcTemp;
                    }
                }
                continue;
            }

            if (sensor.Key == "AMD_GPU_EDGE" && amdEdge.HasValue)
            {
                sensor.TemperatureCelsius = Math.Round(amdEdge.Value, 1);
                if (amdEdge.Value > maxCriticalTemp) maxCriticalTemp = amdEdge.Value;
                continue;
            }

            if (sensor.Key == "AMD_GPU_HOTSPOT" && amdHotspot.HasValue)
            {
                sensor.TemperatureCelsius = Math.Round(amdHotspot.Value, 1);
                if (amdHotspot.Value > maxCriticalTemp) maxCriticalTemp = amdHotspot.Value;
                continue;
            }

            if (sensor.Key.StartsWith("DISK_") && int.TryParse(sensor.Key.Substring(5), out int diskIdx))
            {
                if (_storageService.TryReadDriveTemperature(diskIdx, out var reading) && reading != null)
                    sensor.TemperatureCelsius = Math.Round(reading.TemperatureCelsius, 1);
                continue;
            }

            if (IsConnected && sensor.Source == "SMC" && TryReadRawKey(sensor.Key, out byte[] raw, out string type))
            {
                double val = DecodeSmcValue(raw, type);
                if (!double.IsNaN(val) && val >= 5.0 && val <= 125.0)
                {
                    sensor.TemperatureCelsius = Math.Round(val, 1);
                    if (sensor.Category == "CPU")
                    {
                        cpuSum += val;
                        cpuCount++;
                        if (val > cpuMax) cpuMax = val;
                        if (val > maxCriticalTemp) maxCriticalTemp = val;
                    }
                    else if (sensor.Category == "GPU" && val > maxCriticalTemp)
                    {
                        maxCriticalTemp = val;
                    }
                }
            }
        }

        if (cpuCount > 0)
        {
            if (cpuMaxSensor != null) cpuMaxSensor.TemperatureCelsius = Math.Round(cpuMax, 1);
            if (cpuAvgSensor != null)
                cpuAvgSensor.TemperatureCelsius = pcCoreCount > 0
                    ? Math.Round(pcCoreSum / pcCoreCount, 1)
                    : Math.Round(cpuSum / cpuCount, 1);
        }

        MaxCriticalTempCelsius = Math.Round(maxCriticalTemp, 1);

        // Thermal Safety Watchdog (applies universally to BOTH Apple Macs and Windows PCs!)
        double rampTemp = Math.Clamp(prefs.EmergencyRampTempC, 75.0, 96.0);
        double fullBlastTemp = Math.Clamp(prefs.EmergencyFullBlastTempC, rampTemp + 2.0, 100.0);
        double releaseTemp = rampTemp - 6.0;

        if (prefs.EnableEmergencyProtection && maxCriticalTemp > 0)
        {
            if (maxCriticalTemp >= rampTemp)
                _emergencyLatchActive = true;
            else if (maxCriticalTemp <= releaseTemp)
                _emergencyLatchActive = false;
        }
        else
        {
            _emergencyLatchActive = false;
        }

        IsEmergencyProtectionActive = _emergencyLatchActive;
        EmergencyReason = _emergencyLatchActive
            ? (maxCriticalTemp >= fullBlastTemp
                ? $"EMERGENCIA TÉRMICA ({maxCriticalTemp:0.0} °C ≥ {fullBlastTemp:0} °C): Ventiladores forzados al 100%"
                : $"PROTECCIÓN TÉRMICA ({maxCriticalTemp:0.0} °C ≥ {rampTemp:0} °C): Aceleración de seguridad activa")
            : string.Empty;

        if (!IsConnected)
        {
            foreach (var fan in fans)
            {
                fan.IsHardwareConnected = false;
                fan.IsEmergencyOverrideActive = false;
            }
            return;
        }

        bool anyFanReadOk = false;

        foreach (var fan in fans)
        {
            fan.IsHardwareConnected = true;

            var linkedSensor = sensors.FirstOrDefault(s => !s.IsSectionHeader && s.Key == fan.LinkedSensorKey)
                               ?? sensors.FirstOrDefault(s => !s.IsSectionHeader && s.Key == "CPU_MAX")
                               ?? sensors.FirstOrDefault(s => !s.IsSectionHeader && s.Key == "TC0P")
                               ?? sensors.FirstOrDefault(s => !s.IsSectionHeader);

            if (linkedSensor != null)
            {
                fan.SensorCurrentTemp = linkedSensor.TemperatureCelsius;
                fan.LinkedSensorName = linkedSensor.DisplayName;
            }

            int minLimit = fan.UsesPercentageControl ? 20 : fan.MinRpm;
            int maxLimit = fan.UsesPercentageControl ? 100 : fan.MaxRpm;
            int desiredTarget = minLimit;
            bool forceManualWrite = false;

            if (fan.CanControl)
            {
                if (fan.ControlType == FanControlType.ConstantRpm)
                {
                    desiredTarget = Math.Clamp(fan.ConstantRpmValue, fan.UsesPercentageControl ? 0 : fan.MinRpm, maxLimit);
                    forceManualWrite = true;
                }
                else if (fan.ControlType == FanControlType.SensorBased)
                {
                    double rawTemp = fan.SensorCurrentTemp;

                    if (double.IsNaN(fan.SmoothedControlTemp))
                        fan.SmoothedControlTemp = rawTemp;
                    else if (rawTemp >= fan.SmoothedControlTemp)
                        fan.SmoothedControlTemp = (fan.SmoothedControlTemp * 0.25) + (rawTemp * 0.75);
                    else if (fan.SmoothedControlTemp - rawTemp >= 1.5)
                        fan.SmoothedControlTemp = (fan.SmoothedControlTemp * 0.70) + (rawTemp * 0.30);

                    double temp = fan.SmoothedControlTemp;
                    if (temp <= fan.MinTempThreshold)
                        desiredTarget = minLimit;
                    else if (temp >= fan.MaxTempThreshold || fan.MaxTempThreshold <= fan.MinTempThreshold)
                        desiredTarget = maxLimit;
                    else
                    {
                        double ratio = (temp - fan.MinTempThreshold) / (fan.MaxTempThreshold - fan.MinTempThreshold);
                        desiredTarget = (int)Math.Round(minLimit + ratio * (maxLimit - minLimit));
                    }

                    desiredTarget = Math.Clamp(desiredTarget, minLimit, maxLimit);
                    forceManualWrite = true;
                }

                bool fanEmergencyOverride = false;
                if (_emergencyLatchActive)
                {
                    int safetyTarget;
                    if (maxCriticalTemp >= fullBlastTemp)
                    {
                        safetyTarget = maxLimit;
                    }
                    else
                    {
                        double ratio = Math.Clamp((maxCriticalTemp - releaseTemp) / Math.Max(1.0, fullBlastTemp - releaseTemp), 0.55, 1.0);
                        safetyTarget = (int)Math.Round(minLimit + ratio * (maxLimit - minLimit));
                    }

                    if (!forceManualWrite || safetyTarget > desiredTarget)
                    {
                        desiredTarget = Math.Clamp(safetyTarget, minLimit, maxLimit);
                        forceManualWrite = true;
                        fanEmergencyOverride = true;
                    }
                }

                fan.IsEmergencyOverrideActive = fanEmergencyOverride;
                fan.TargetRpm = desiredTarget;
            }
            else
            {
                fan.IsEmergencyOverrideActive = false;
            }

            if (BackendMode == SmcBackendMode.PcLibreHardwareMonitor)
            {
                if (fan.CanControl)
                    _pcBackend.ApplyFanControl(fan.Index, desiredTarget, forceManualWrite);

                _pcBackend.ReadFanLiveMetrics(fan.Index, out int rpm, out int pct);
                fan.CurrentRpm = rpm;
                fan.CurrentPercent = pct;
                anyFanReadOk = true;
            }
            else
            {
                if (!IsReadOnlyDueToConflict && fan.CanControl)
                    ApplyFanControlToSmc(fan, desiredTarget, forceManualWrite);

                int actual = ReadFanMetric(fan.Index, "Ac", -1);
                if (actual >= 0)
                {
                    fan.CurrentRpm = actual;
                    anyFanReadOk = true;
                }
            }
        }

        if (BackendMode != SmcBackendMode.PcLibreHardwareMonitor)
        {
            if (anyFanReadOk)
                _consecutiveReadFailures = 0;
            else if (++_consecutiveReadFailures >= 4)
                ConnectToHardware();
        }
    }

    private void ApplyFanControlToSmc(FanItem fan, int targetRpm, bool forceManual)
    {
        try
        {
            string modeKey = $"F{fan.Index}Md";
            string targetKey = $"F{fan.Index}Tg";

            if (!forceManual)
            {
                if (TryGetKeyMetadata(modeKey, out _))
                    TryWriteRawKey(modeKey, new byte[] { 0x00 });
                else
                    TryWriteRawKey("FS! ", new byte[] { 0x00, 0x00 });
            }
            else
            {
                if (TryGetKeyMetadata(modeKey, out _))
                    TryWriteRawKey(modeKey, new byte[] { 0x01 });
                else
                {
                    ushort mask = (ushort)(1 << fan.Index);
                    TryWriteRawKey("FS! ", new byte[] { (byte)((mask >> 8) & 0xFF), (byte)(mask & 0xFF) });
                }

                TryGetKeyMetadata(targetKey, out var tgMeta);
                byte[] rpmBytes = EncodeSmcFanRpm(targetRpm, tgMeta?.DataType ?? "flt ", tgMeta?.Length ?? 4);
                TryWriteRawKey(targetKey, rpmBytes);
            }
        }
        catch { }
    }

    public void ResetAllFansToAuto(IEnumerable<FanItem> fans)
    {
        foreach (var fan in fans)
        {
            fan.ControlType = FanControlType.Automatic;
            fan.IsEmergencyOverrideActive = false;
            if (!IsConnected || !fan.CanControl) continue;

            if (BackendMode == SmcBackendMode.PcLibreHardwareMonitor)
                _pcBackend.ApplyFanControl(fan.Index, 0, forceManual: false);
            else if (!IsReadOnlyDueToConflict)
                ApplyFanControlToSmc(fan, fan.MinRpm, forceManual: false);
        }
    }

    public void SafeRestoreHardwareAutoOnShutdown(IEnumerable<FanItem> fans)
    {
        if (!IsConnected) return;

        if (BackendMode == SmcBackendMode.PcLibreHardwareMonitor)
        {
            _pcBackend.SafeRestoreAllToAuto();
            return;
        }

        if (IsReadOnlyDueToConflict) return;
        foreach (var fan in fans)
            ApplyFanControlToSmc(fan, fan.MinRpm, forceManual: false);
    }

    public string GenerateTechnicalReport(IEnumerable<FanItem> fans, IEnumerable<SensorItem> sensors)
    {
        var sb = new StringBuilder();
        sb.AppendLine("==========================================================");
        sb.AppendLine("       OBSIDIANFAN PRO — REPORTE TÉCNICO DE HARDWARE      ");
        sb.AppendLine("==========================================================");
        sb.AppendLine($"Fecha/Hora:        {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Fabricante/Modelo: {SystemManufacturer} — {MachineModel}");
        sb.AppendLine($"Plataforma Apple:  {IsAppleHardware}");
        sb.AppendLine($"Procesador:        {CpuModelName}");
        sb.AppendLine($"Privilegios Admin: {SystemIntegrationService.IsRunningAsAdministrator()}");
        sb.AppendLine($"Motor Activo:      {BackendMode} ({ProtocolName})");
        sb.AppendLine($"PawnIO instalado:  {PawnIoT2SmcBackend.IsPawnIoInstalled()}");
        sb.AppendLine($"Conflicto ext.:     {IsReadOnlyDueToConflict}");
        sb.AppendLine($"Temp Crítica Máx:  {MaxCriticalTempCelsius:0.0} °C");
        sb.AppendLine($"Protección Emerg.: {IsEmergencyProtectionActive} {EmergencyReason}");
        if (!string.IsNullOrWhiteSpace(DisconnectReason))
            sb.AppendLine($"Motivo desconex.:  {DisconnectReason}");
        sb.AppendLine();
        sb.AppendLine("--- VENTILADORES DETECTADOS ---");
        foreach (var f in fans)
            sb.AppendLine($"Fan #{f.Index} ({f.Name}): Conectado={f.IsHardwareConnected} | Controlable={f.CanControl} | Resumen={f.RpmSummaryText} | Modo={f.ControlDescriptionText}");
        sb.AppendLine();
        sb.AppendLine("--- SENSORES REALES DETECTADOS ---");
        foreach (var s in sensors.Where(x => !x.IsSectionHeader))
            sb.AppendLine($"[{s.Key,-18}] ({s.Source,-20}) {s.DisplayName,-38} : {s.TemperatureCelsius:0.0} °C");
        sb.AppendLine();
        sb.AppendLine("--- LOG DIAGNÓSTICO ---");
        sb.Append(_diagLog);
        return sb.ToString();
    }

    private void CloseBackends()
    {
        _pawnIo.Close();
        _pcBackend.Close();
        if (_halHandle != new IntPtr(-1) && _halHandle != IntPtr.Zero)
        {
            CloseHandle(_halHandle);
            _halHandle = new IntPtr(-1);
        }
    }

    public void Dispose()
    {
        CloseBackends();
        _pawnIo.Dispose();
        _pcBackend.Dispose();
        _amdGpuService.Dispose();
    }
}
