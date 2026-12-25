using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace ObsidianFan.Services;

/// <summary>
/// Manages Windows privilege elevation, elevated Scheduled Task auto-start (zero UAC at boot),
/// external fan-controller conflict detection, and official PawnIO installation.
/// </summary>
public static class SystemIntegrationService
{
    public const string ScheduledTaskName = "ObsidianFan_AutoStart";

    // External fan-control process names that could compete for SMC writes if running simultaneously
    private static readonly string[] CompetingSmcControllers = { "MacsFanControl" };

    public static bool IsRunningAsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static bool RestartAsAdministrator(out string error)
    {
        error = string.Empty;
        try
        {
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath))
            {
                error = "No se pudo determinar la ruta del ejecutable.";
                return false;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true,
                Verb = "runas"
            });
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool IsCompetingFanControllerRunning()
    {
        try
        {
            foreach (var name in CompetingSmcControllers)
            {
                if (Process.GetProcessesByName(name).Length > 0)
                    return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryCloseCompetingFanControllers(out string message)
    {
        try
        {
            int closed = 0;
            foreach (var name in CompetingSmcControllers)
            {
                foreach (var p in Process.GetProcessesByName(name))
                {
                    try
                    {
                        p.CloseMainWindow();
                        if (!p.WaitForExit(1500))
                        {
                            p.Kill();
                            p.WaitForExit(2000);
                        }
                        closed++;
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }

            message = closed > 0
                ? "Controlador externo cerrado correctamente. ObsidianFan Pro tiene el control exclusivo."
                : "No se detectaron otros controladores activos.";
            return true;
        }
        catch (Exception ex)
        {
            message = $"No se pudo cerrar el controlador externo: {ex.Message}";
            return false;
        }
    }

    public static bool IsElevatedAutoStartEnabled()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Query /TN \"{ScheduledTaskName}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            p?.WaitForExit(3000);
            return p != null && p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static bool SetElevatedAutoStart(bool enable, out string message)
    {
        if (!IsRunningAsAdministrator())
        {
            message = "Se requieren permisos de Administrador para configurar el inicio automático elevado.";
            return false;
        }

        try
        {
            if (enable)
            {
                string exePath = Environment.ProcessPath ?? string.Empty;
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    message = "Ruta del ejecutable no encontrada.";
                    return false;
                }

                // Security (Anti-LPE): Never register a RunLevel=HighestAvailable Scheduled Task
                // pointing to a user-writable directory (e.g. Downloads / Desktop in Portable mode).
                string fullExe = Path.GetFullPath(exePath);
                string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                string progFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                bool inProtectedDir =
                    (!string.IsNullOrEmpty(progFiles) && fullExe.StartsWith(progFiles + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrEmpty(progFilesX86) && fullExe.StartsWith(progFilesX86 + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

                if (!inProtectedDir)
                {
                    message = "Por seguridad del sistema, el inicio automático con privilegios de Administrador solo se permite cuando ObsidianFan está instalado en Archivos de programa.\n\nEjecuta Instalar_ObsidianFan.bat para instalarlo de forma segura.";
                    return false;
                }

                // Clean up obsolete legacy task if present
                try
                {
                    using var pOld = Process.Start(new ProcessStartInfo
                    {
                        FileName = "schtasks.exe",
                        Arguments = "/Delete /TN \"MacsFanControlPro_AutoStart\" /F",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                    pOld?.WaitForExit(3000);
                }
                catch { }

                string exeDir = Path.GetDirectoryName(exePath) ?? string.Empty;
                string escapedExe = System.Security.SecurityElement.Escape(exePath) ?? exePath;
                string escapedDir = System.Security.SecurityElement.Escape(exeDir) ?? exeDir;

                // Use proper Task Scheduler XML so Windows:
                // 1) Starts on BOTH AC power and battery (DisallowStartIfOnBatteries=false)
                // 2) NEVER kills the app when unplugging charger (StopIfGoingOnBatteries=false)
                // 3) NEVER kills the app after 72h uptime (ExecutionTimeLimit=PT0S)
                // 4) Waits 3s after logon so Explorer tray & PawnIO are ready (Delay=PT3S)
                // 5) Runs with correct WorkingDirectory
                string xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo>
    <Description>ObsidianFan Pro - Proteccion termica y control de ventiladores al iniciar Windows (sin UAC)</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <Delay>PT3S</Delay>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <GroupId>S-1-5-32-544</GroupId>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>false</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>5</Priority>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>{escapedExe}</Command>
      <Arguments>/minimized</Arguments>
      <WorkingDirectory>{escapedDir}</WorkingDirectory>
    </Exec>
  </Actions>
</Task>";

                string tempXml = Path.Combine(Path.GetTempPath(), $"ObsidianFan_AutoStart_{Guid.NewGuid():N}.xml");
                File.WriteAllText(tempXml, xml, System.Text.Encoding.Unicode);

                try
                {
                    using var p = Process.Start(new ProcessStartInfo
                    {
                        FileName = "schtasks.exe",
                        Arguments = $"/Create /TN \"{ScheduledTaskName}\" /XML \"{tempXml}\" /F",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    });
                    p?.WaitForExit(5000);

                    if (p != null && p.ExitCode == 0)
                    {
                        message = "Inicio automático con privilegios de hardware (sin UAC, compatible con batería y sin límite de tiempo) activado correctamente.";
                        return true;
                    }

                    string err = p?.StandardError.ReadToEnd() ?? "Error desconocido";
                    message = $"No se pudo crear la tarea programada: {err.Trim()}";
                    return false;
                }
                finally
                {
                    try { File.Delete(tempXml); } catch { }
                }
            }
            else
            {
                using var p = Process.Start(new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = $"/Delete /TN \"{ScheduledTaskName}\" /F",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                });
                p?.WaitForExit(4000);
                message = "Inicio automático desactivado.";
                return true;
            }
        }
        catch (Exception ex)
        {
            message = $"Error al configurar inicio automático: {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Installs the official HVCI-signed PawnIO driver directly from its official source
    /// (winget namazso.PawnIO or official GitHub release) without bundling proprietary installers.
    /// </summary>
    public static bool InstallPawnIoDriver(out string message)
    {
        if (!IsRunningAsAdministrator())
        {
            message = "Se requieren permisos de Administrador para instalar el controlador oficial PawnIO.";
            return false;
        }

        try
        {
            try
            {
                using var pWinget = Process.Start(new ProcessStartInfo
                {
                    FileName = "winget.exe",
                    Arguments = "install --id namazso.PawnIO -e --silent --accept-package-agreements --accept-source-agreements",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                pWinget?.WaitForExit(35000);
                if (PawnIoT2SmcBackend.IsPawnIoInstalled())
                {
                    message = "Controlador oficial PawnIO (firmado HVCI Windows 11) instalado correctamente vía winget.";
                    return true;
                }
            }
            catch { }

            // Security (Anti-TOCTOU + Authenticode): Download into a unique folder under ProgramData
            // and cryptographically verify Windows Authenticode signature BEFORE executing as Admin.
            string safeDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "ObsidianFan",
                "Setup_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(safeDir);
            string tempInstaller = Path.Combine(safeDir, "PawnIO_setup_official.exe");

            try
            {
                using (var http = new System.Net.Http.HttpClient())
                {
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("ObsidianFanPro/3.1");
                    http.Timeout = TimeSpan.FromSeconds(30);
                    byte[] bytes = http.GetByteArrayAsync("https://github.com/namazso/PawnIO.Setup/releases/latest/download/PawnIO_setup.exe").GetAwaiter().GetResult();
                    File.WriteAllBytes(tempInstaller, bytes);
                }

                if (!VerifyAuthenticodeSignature(tempInstaller))
                {
                    message = "BLOQUEADO POR SEGURIDAD: El archivo descargado de PawnIO no tiene una firma digital Authenticode válida. Descárgalo manualmente desde https://pawnio.eu/";
                    return false;
                }

                using var p = Process.Start(new ProcessStartInfo
                {
                    FileName = tempInstaller,
                    Arguments = "-install -silent",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                p?.WaitForExit(30000);
            }
            finally
            {
                try { Directory.Delete(safeDir, true); } catch { }
            }

            if (PawnIoT2SmcBackend.IsPawnIoInstalled())
            {
                message = "Controlador oficial PawnIO (firma Authenticode verificada + HVCI Windows 11) instalado correctamente.";
                return true;
            }

            message = "No se completó la instalación automática de PawnIO. Puedes descargarlo oficialmente desde https://pawnio.eu/";
            return false;
        }
        catch (Exception ex)
        {
            message = $"No se pudo instalar PawnIO automáticamente ({ex.Message}). Descárgalo oficialmente desde https://pawnio.eu/";
            return false;
        }
    }

    #region WinVerifyTrust Authenticode Verification

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid pgActionID, ref WINTRUST_DATA pWVTData);

    public static bool VerifyAuthenticodeSignature(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return false;

        Guid actionVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
        var fileInfo = new WINTRUST_FILE_INFO
        {
            cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
            pcwszFilePath = filePath,
            hFile = IntPtr.Zero,
            pgKnownSubject = IntPtr.Zero
        };

        IntPtr pFileInfo = Marshal.AllocCoTaskMem(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(fileInfo, pFileInfo, false);
            var trustData = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = 2,          // WTD_UI_NONE
                fdwRevocationChecks = 0, // WTD_REVOKE_NONE
                dwUnionChoice = 1,       // WTD_CHOICE_FILE
                pFile = pFileInfo,
                dwStateAction = 1,       // WTD_STATEACTION_VERIFY
                dwProvFlags = 0x00000010 // WTD_REVOCATION_CHECK_NONE
            };

            int hr = WinVerifyTrust(IntPtr.Zero, actionVerifyV2, ref trustData);

            // Clean up state handle
            trustData.dwStateAction = 2; // WTD_STATEACTION_CLOSE
            WinVerifyTrust(IntPtr.Zero, actionVerifyV2, ref trustData);

            if (hr != 0)
                return false;

            // Verify expected publisher RDN (O=namazso / CN=namazso.eu / E=admin@namazso.eu)
            try
            {
#pragma warning disable SYSLIB0057
                using var cert = System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(filePath);
#pragma warning restore SYSLIB0057
                string subject = cert.Subject ?? string.Empty;
                var parts = subject.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                foreach (var part in parts)
                {
                    if (part.Equals("O=namazso", StringComparison.OrdinalIgnoreCase) ||
                        part.Equals("CN=namazso.eu", StringComparison.OrdinalIgnoreCase) ||
                        part.Equals("E=admin@namazso.eu", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                return false;
            }
            catch
            {
                return false;
            }
        }
        catch
        {
            return false;
        }
        finally
        {
            Marshal.FreeCoTaskMem(pFileInfo);
        }
    }

    #endregion
}
