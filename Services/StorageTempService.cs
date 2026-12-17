using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace ObsidianFan.Services;

public sealed class DriveTempReading
{
    public int DriveIndex { get; set; }
    public string Key { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public double TemperatureCelsius { get; set; }
}

/// <summary>
/// Reads real NVMe / SATA SSD temperatures directly from Windows Storage Port driver
/// via IOCTL_STORAGE_QUERY_PROPERTY (StorageDeviceTemperatureProperty). Requires Administrator privileges.
/// </summary>
public sealed class StorageTempService
{
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;

    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
    private const uint StorageDeviceProperty = 0;
    private const uint StorageDeviceTemperatureProperty = 15;
    private const uint PropertyStandardQuery = 0;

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
        byte[] lpInBuffer,
        uint nInBufferSize,
        byte[] lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    public List<DriveTempReading> ReadAllDrives(int maxDrives = 4)
    {
        var results = new List<DriveTempReading>();

        for (int i = 0; i < maxDrives; i++)
        {
            if (TryReadDriveTemperature(i, out var reading) && reading != null)
            {
                results.Add(reading);
            }
        }

        return results;
    }

    public bool TryReadDriveTemperature(int driveIndex, out DriveTempReading? reading)
    {
        reading = null;
        string path = $@"\\.\PhysicalDrive{driveIndex}";

        IntPtr handle = CreateFile(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (handle == new IntPtr(-1) || handle == IntPtr.Zero)
        {
            // Fallback to read-only open
            handle = CreateFile(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        }

        if (handle == new IntPtr(-1) || handle == IntPtr.Zero)
            return false;

        try
        {
            if (!QueryTemperature(handle, out short tempC))
                return false;

            string modelName = QueryModelName(handle);
            if (string.IsNullOrWhiteSpace(modelName))
                modelName = $"Disco físico #{driveIndex} (NVMe/SMART)";

            reading = new DriveTempReading
            {
                DriveIndex = driveIndex,
                Key = $"DISK_{driveIndex}",
                DisplayName = modelName,
                TemperatureCelsius = tempC
            };
            return true;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static bool QueryTemperature(IntPtr handle, out short temperatureC)
    {
        temperatureC = 0;

        // STORAGE_PROPERTY_QUERY: PropertyId (4 bytes), QueryType (4 bytes), AdditionalParameters (4 bytes)
        byte[] query = new byte[12];
        BitConverter.GetBytes(StorageDeviceTemperatureProperty).CopyTo(query, 0);
        BitConverter.GetBytes(PropertyStandardQuery).CopyTo(query, 4);

        byte[] outBuf = new byte[1024];
        if (!DeviceIoControl(handle, IOCTL_STORAGE_QUERY_PROPERTY, query, (uint)query.Length, outBuf, (uint)outBuf.Length, out uint bytesReturned, IntPtr.Zero))
            return false;

        // STORAGE_TEMPERATURE_DATA_DESCRIPTOR layout:
        // 0: Version (4), 4: Size (4), 8: CriticalTemperature (2), 10: WarningTemperature (2),
        // 12: InfoCount (2), 14: Reserved0[2] (2), 16: Reserved1[2] (8) => TemperatureInfo starts at offset 24
        // STORAGE_TEMPERATURE_INFO layout (16 bytes each):
        // +0: Index (2), +2: Temperature (2, signed short °C), +4: OverThreshold (2), +6: UnderThreshold (2)...
        if (bytesReturned < 28)
            return false;

        ushort infoCount = BitConverter.ToUInt16(outBuf, 12);
        if (infoCount == 0)
            return false;

        short temp = BitConverter.ToInt16(outBuf, 24 + 2);
        if (temp >= 5 && temp <= 115)
        {
            temperatureC = temp;
            return true;
        }

        return false;
    }

    private static string QueryModelName(IntPtr handle)
    {
        try
        {
            byte[] query = new byte[12];
            BitConverter.GetBytes(StorageDeviceProperty).CopyTo(query, 0);
            BitConverter.GetBytes(PropertyStandardQuery).CopyTo(query, 4);

            byte[] outBuf = new byte[1024];
            if (!DeviceIoControl(handle, IOCTL_STORAGE_QUERY_PROPERTY, query, (uint)query.Length, outBuf, (uint)outBuf.Length, out uint bytesReturned, IntPtr.Zero))
                return string.Empty;

            if (bytesReturned < 36)
                return string.Empty;

            uint vendorOffset = BitConverter.ToUInt32(outBuf, 12);
            uint productOffset = BitConverter.ToUInt32(outBuf, 16);

            string vendor = ReadNullTerminatedAscii(outBuf, vendorOffset, bytesReturned).Trim();
            string product = ReadNullTerminatedAscii(outBuf, productOffset, bytesReturned).Trim();

            string combined = string.IsNullOrWhiteSpace(vendor) ? product : $"{vendor} {product}".Trim();
            return combined;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string ReadNullTerminatedAscii(byte[] buffer, uint offset, uint maxLen)
    {
        if (offset == 0 || offset >= maxLen)
            return string.Empty;

        int start = (int)offset;
        int end = start;
        while (end < maxLen && buffer[end] != 0)
            end++;

        return Encoding.ASCII.GetString(buffer, start, end - start);
    }
}
