using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace ObsidianFan.Services;

/// <summary>
/// Reads real AMD Radeon GPU temperatures directly via AMD Display Library (atiadlxx.dll).
/// Verified on MacBookPro16,1 (AMD Radeon Pro 5500M / Navi 14) using ADL2 PMLogData.
/// </summary>
public sealed class AmdGpuSensorService : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr ADL_MAIN_MALLOC_CALLBACK(int size);

    [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int ADL2_Main_Control_Create(ADL_MAIN_MALLOC_CALLBACK callback, int enumConnectedAdapters, out IntPtr context);

    [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int ADL2_Main_Control_Destroy(IntPtr context);

    [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int ADL2_Adapter_NumberOfAdapters_Get(IntPtr context, out int numAdapters);

    [StructLayout(LayoutKind.Sequential)]
    private struct ADLSingleSensorData
    {
        public int Supported;
        public int Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ADLPMLogDataOutput
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
        public ADLSingleSensorData[] Sensors;
    }

    [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int ADL2_New_QueryPMLogData_Get(IntPtr context, int adapterIndex, ref ADLPMLogDataOutput pmLogDataOutput);

    // ADL_PMLOG_SENSORS indices (AMD ADL SDK)
    private const int ADL_PMLOG_TEMPERATURE_EDGE = 8;
    private const int ADL_PMLOG_TEMPERATURE_HOTSPOT = 27;

    private readonly ADL_MAIN_MALLOC_CALLBACK _allocCallback;
    private readonly List<IntPtr> _allocations = new();
    private IntPtr _context = IntPtr.Zero;
    private int _activeAdapterIndex = -1;
    private bool _disposed;

    public bool IsAvailable => _context != IntPtr.Zero && _activeAdapterIndex >= 0;

    public AmdGpuSensorService()
    {
        _allocCallback = size =>
        {
            IntPtr ptr = Marshal.AllocHGlobal(size);
            lock (_allocations)
            {
                _allocations.Add(ptr);
            }
            return ptr;
        };

        Initialize();
    }

    private void Initialize()
    {
        try
        {
            int res = ADL2_Main_Control_Create(_allocCallback, 1, out _context);
            if (res != 0 || _context == IntPtr.Zero)
            {
                _context = IntPtr.Zero;
                return;
            }

            if (ADL2_Adapter_NumberOfAdapters_Get(_context, out int count) != 0 || count <= 0)
            {
                Dispose();
                return;
            }

            for (int i = 0; i < count; i++)
            {
                var data = CreateEmptyPmLog();
                if (ADL2_New_QueryPMLogData_Get(_context, i, ref data) == 0)
                {
                    if ((data.Sensors[ADL_PMLOG_TEMPERATURE_EDGE].Supported != 0 && IsValidTemp(data.Sensors[ADL_PMLOG_TEMPERATURE_EDGE].Value)) ||
                        (data.Sensors[ADL_PMLOG_TEMPERATURE_HOTSPOT].Supported != 0 && IsValidTemp(data.Sensors[ADL_PMLOG_TEMPERATURE_HOTSPOT].Value)))
                    {
                        _activeAdapterIndex = i;
                        break;
                    }
                }
            }
        }
        catch
        {
            _context = IntPtr.Zero;
            _activeAdapterIndex = -1;
        }
    }

    public bool TryReadTemperatures(out double? edgeTempC, out double? hotspotTempC)
    {
        edgeTempC = null;
        hotspotTempC = null;

        if (!IsAvailable || _disposed)
            return false;

        try
        {
            var data = CreateEmptyPmLog();
            if (ADL2_New_QueryPMLogData_Get(_context, _activeAdapterIndex, ref data) != 0)
                return false;

            var edge = data.Sensors[ADL_PMLOG_TEMPERATURE_EDGE];
            if (edge.Supported != 0 && IsValidTemp(edge.Value))
                edgeTempC = edge.Value;

            var hotspot = data.Sensors[ADL_PMLOG_TEMPERATURE_HOTSPOT];
            if (hotspot.Supported != 0 && IsValidTemp(hotspot.Value))
                hotspotTempC = hotspot.Value;

            return edgeTempC.HasValue || hotspotTempC.HasValue;
        }
        catch
        {
            return false;
        }
    }

    private static ADLPMLogDataOutput CreateEmptyPmLog() => new()
    {
        Sensors = new ADLSingleSensorData[256],
        Size = Marshal.SizeOf<ADLPMLogDataOutput>()
    };

    private static bool IsValidTemp(int tempC) => tempC >= 5 && tempC <= 125;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_context != IntPtr.Zero)
        {
            try { ADL2_Main_Control_Destroy(_context); } catch { }
            _context = IntPtr.Zero;
        }

        lock (_allocations)
        {
            foreach (var ptr in _allocations)
            {
                try { Marshal.FreeHGlobal(ptr); } catch { }
            }
            _allocations.Clear();
        }
    }
}
