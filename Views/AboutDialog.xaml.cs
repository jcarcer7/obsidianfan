using System.Windows;
using ObsidianFan.Services;

namespace ObsidianFan.Views;

public partial class AboutDialog : Window
{
    public AboutDialog(SmcHardwareService smc)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyWindowTitleBarTheme(this);
        Loaded += (_, _) => ThemeManager.FitWindowToWorkArea(this, 0.90, 0.90);
        TxtModelSubtitle.Text = $"{smc.SystemManufacturer} {smc.MachineModel} — Control Térmico Universal";
        TxtHardwareDetails.Text =
            $"Equipo detectado: {smc.SystemManufacturer} {smc.MachineModel}\n" +
            $"Procesador: {smc.CpuModelName}\n" +
            $"Motor activo: {smc.BackendMode} ({smc.ProtocolName})\n" +
            $"Privilegios Admin: {(SystemIntegrationService.IsRunningAsAdministrator() ? "Sí" : "No")}\n" +
            $"Licencia: Open Source GPL-3.0 (usa PawnIO + AppleT2Smc LGPL-2.1 + LibreHardwareMonitor MPL-2.0)";
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
