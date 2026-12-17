using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace ObsidianFan.Services;

/// <summary>
/// Direct hardware backend for Apple T2 Macs (2018-2020 Intel Macs, including MacBookPro16,1)
/// using the official digitally signed, HVCI-compatible open-source PawnIO driver and AppleT2Smc.bin module.
/// 100% open-source standalone hardware module.
/// </summary>
public sealed class PawnIoT2SmcBackend : IDisposable
{
    private const ulong SMC_READ_CMD = 0x10;
    private const ulong SMC_GET_INDEX_CMD = 0x12;
    private const ulong SMC_GET_TYPE_CMD = 0x13;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int PawnIoOpenDelegate(out IntPtr handle);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int PawnIoLoadDelegate(IntPtr handle, byte[] blob, UIntPtr size);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int PawnIoExecuteDelegate(
        IntPtr handle,
        [MarshalAs(UnmanagedType.LPStr)] string name,
        ulong[] input,
        UIntPtr inSize,
        [Out] ulong[]? output,
        UIntPtr outSize,
        out UIntPtr returnSize);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int PawnIoCloseDelegate(IntPtr handle);

    private IntPtr _dllHandle = IntPtr.Zero;
    private IntPtr _pawnHandle = IntPtr.Zero;

    private PawnIoOpenDelegate? _open;
    private PawnIoLoadDelegate? _load;
    private PawnIoExecuteDelegate? _execute;
    private PawnIoCloseDelegate? _close;

    public bool IsConnected => _pawnHandle != IntPtr.Zero;
    public string LastError { get; private set; } = string.Empty;

    public static string GetModuleBinPath() =>
        Path.Combine(AppContext.BaseDirectory, "Drivers", "Modules", "AppleT2Smc.bin");

    public static string GetInstallerPath() =>
        Path.Combine(AppContext.BaseDirectory, "Drivers", "PawnIO_setup.exe");

    public static string? FindPawnIoLibPath()
    {
        // Security (Anti DLL-Hijacking): ONLY load PawnIOLib.dll from Admin-protected Program Files,
        // NEVER from AppContext.BaseDirectory (which may be user-writable in Portable mode).
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string officialPath = Path.Combine(programFiles, "PawnIO", "PawnIOLib.dll");
        if (File.Exists(officialPath))
            return officialPath;

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
            string? installLoc = key?.GetValue("InstallLocation")?.ToString();
            if (!string.IsNullOrWhiteSpace(installLoc))
            {
                string fullLoc = Path.GetFullPath(installLoc.Trim('"'));
                if (fullLoc.StartsWith(programFiles, StringComparison.OrdinalIgnoreCase))
                {
                    string dll = Path.Combine(fullLoc, "PawnIOLib.dll");
                    if (File.Exists(dll))
                        return dll;
                }
            }
        }
        catch { }

        return null;
    }

    public static bool IsPawnIoInstalled() => FindPawnIoLibPath() != null;

    public bool TryConnect(Action<string>? log = null)
    {
        Close();
        LastError = string.Empty;

        string? dllPath = FindPawnIoLibPath();
        if (dllPath == null)
        {
            LastError = "PawnIO no está instalado en este equipo (PawnIOLib.dll no encontrado).";
            log?.Invoke($"PawnIO: {LastError}");
            return false;
        }

        string modulePath = GetModuleBinPath();
        if (!File.Exists(modulePath))
        {
            LastError = $"Falta el módulo firmado AppleT2Smc.bin en: {modulePath}";
            log?.Invoke($"PawnIO: {LastError}");
            return false;
        }

        try
        {
            if (!NativeLibrary.TryLoad(dllPath, out _dllHandle))
            {
                LastError = $"No se pudo cargar {dllPath} (Win32Err={Marshal.GetLastWin32Error()}).";
                log?.Invoke($"PawnIO: {LastError}");
                return false;
            }

            _open = Marshal.GetDelegateForFunctionPointer<PawnIoOpenDelegate>(NativeLibrary.GetExport(_dllHandle, "pawnio_open"));
            _load = Marshal.GetDelegateForFunctionPointer<PawnIoLoadDelegate>(NativeLibrary.GetExport(_dllHandle, "pawnio_load"));
            _execute = Marshal.GetDelegateForFunctionPointer<PawnIoExecuteDelegate>(NativeLibrary.GetExport(_dllHandle, "pawnio_execute"));
            _close = Marshal.GetDelegateForFunctionPointer<PawnIoCloseDelegate>(NativeLibrary.GetExport(_dllHandle, "pawnio_close"));

            int hrOpen = _open(out _pawnHandle);
            log?.Invoke($"PawnIO: pawnio_open -> HR=0x{hrOpen:X8}, handle={_pawnHandle}");
            if (hrOpen < 0 || _pawnHandle == IntPtr.Zero)
            {
                LastError = $"pawnio_open falló (HR=0x{hrOpen:X8}). Verifica permisos de Administrador.";
                Close();
                return false;
            }

            byte[] blob = File.ReadAllBytes(modulePath);
            int hrLoad = _load(_pawnHandle, blob, (UIntPtr)blob.Length);
            log?.Invoke($"PawnIO: pawnio_load(AppleT2Smc.bin, {blob.Length} bytes) -> HR=0x{hrLoad:X8}");
            if (hrLoad < 0)
            {
                LastError = $"pawnio_load(AppleT2Smc.bin) falló (HR=0x{hrLoad:X8}).";
                Close();
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            LastError = $"Excepción al iniciar PawnIO: {ex.Message}";
            log?.Invoke($"PawnIO: {LastError}");
            Close();
            return false;
        }
    }

    public bool TryGetKeyInfo(string key, out SmcKeyMetadata meta)
    {
        meta = new SmcKeyMetadata { Key = key, Length = 4, DataType = "flt " };
        if (!IsConnected || _execute == null)
            return false;

        ulong[] inBuf = { SMC_GET_TYPE_CMD, PackKeyLE(key), 6UL };
        ulong[] outBuf = new ulong[32];

        int hr = _execute(_pawnHandle, "ioctl_smc_read", inBuf, (UIntPtr)3, outBuf, (UIntPtr)32, out _);
        if (hr < 0)
            return false;

        byte len = (byte)(outBuf[0] & 0xFF);
        if (len == 0 || len > 32)
            return false;

        char c1 = (char)(outBuf[1] & 0xFF);
        char c2 = (char)(outBuf[2] & 0xFF);
        char c3 = (char)(outBuf[3] & 0xFF);
        char c4 = (char)(outBuf[4] & 0xFF);

        string fwd = new string(new[] { c1, c2, c3, c4 });
        string rev = new string(new[] { c4, c3, c2, c1 });
        string resolvedType = IsKnownSmcType(fwd) ? fwd : (IsKnownSmcType(rev) ? rev : fwd);

        meta = new SmcKeyMetadata
        {
            Key = key,
            Length = len,
            DataType = resolvedType
        };
        return true;
    }

    public bool TryReadKey(string key, byte expectedLen, out byte[] data)
    {
        data = Array.Empty<byte>();
        if (!IsConnected || _execute == null || expectedLen == 0 || expectedLen > 32)
            return false;

        ulong[] inBuf = { SMC_READ_CMD, PackKeyLE(key), expectedLen };
        ulong[] outBuf = new ulong[32];

        int hr = _execute(_pawnHandle, "ioctl_smc_read", inBuf, (UIntPtr)3, outBuf, (UIntPtr)32, out _);
        if (hr < 0)
            return false;

        data = new byte[expectedLen];
        for (int i = 0; i < expectedLen; i++)
            data[i] = (byte)(outBuf[i] & 0xFF);

        return true;
    }

    public bool TryGetKeyByIndex(uint index, out string keyName)
    {
        keyName = string.Empty;
        if (!IsConnected || _execute == null)
            return false;

        // Big-endian index or little-endian index check
        uint beIndex = ((index & 0xFF) << 24) | ((index & 0xFF00) << 8) | ((index & 0xFF0000) >> 8) | ((index & 0xFF000000) >> 24);
        ulong[] inBuf = { SMC_GET_INDEX_CMD, beIndex, 4UL };
        ulong[] outBuf = new ulong[32];

        int hr = _execute(_pawnHandle, "ioctl_smc_read", inBuf, (UIntPtr)3, outBuf, (UIntPtr)32, out _);
        if (hr < 0)
            return false;

        byte[] bytes = { (byte)outBuf[0], (byte)outBuf[1], (byte)outBuf[2], (byte)outBuf[3] };
        keyName = Encoding.ASCII.GetString(bytes);
        return true;
    }

    public bool TryWriteKey(string key, byte[] payload, out int hresult)
    {
        hresult = -1;
        if (!IsConnected || _execute == null || payload.Length == 0 || payload.Length > 32)
            return false;

        ulong[] inBuf = new ulong[34];
        inBuf[0] = PackKeyLE(key);
        inBuf[1] = (ulong)payload.Length;
        for (int i = 0; i < payload.Length; i++)
            inBuf[2 + i] = payload[i];

        hresult = _execute(_pawnHandle, "ioctl_smc_write", inBuf, (UIntPtr)34, null, UIntPtr.Zero, out _);
        return hresult >= 0;
    }

    private static ulong PackKeyLE(string key)
    {
        string k = key.PadRight(4).Substring(0, 4);
        return (uint)((byte)k[0] | ((byte)k[1] << 8) | ((byte)k[2] << 16) | ((byte)k[3] << 24));
    }

    private static bool IsKnownSmcType(string t)
    {
        string s = t.Trim();
        return s is "flt" or "sp78" or "fpe2" or "ui8" or "ui16" or "ui32" or "si8" or "si16" or "flag" or "ch8*" or "hex_";
    }

    public void Close()
    {
        if (_pawnHandle != IntPtr.Zero && _close != null)
        {
            try { _close(_pawnHandle); } catch { }
            _pawnHandle = IntPtr.Zero;
        }

        if (_dllHandle != IntPtr.Zero)
        {
            try { NativeLibrary.Free(_dllHandle); } catch { }
            _dllHandle = IntPtr.Zero;
        }
    }

    public void Dispose() => Close();
}
