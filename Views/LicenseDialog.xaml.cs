using System.Windows;
using System.Windows.Media;
using ObsidianFan.Services;

namespace ObsidianFan.Views;

public partial class LicenseDialog : Window
{
    public bool LicenseStateChanged { get; private set; }

    public LicenseDialog()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyWindowTitleBarTheme(this);
        Loaded += (_, _) => ThemeManager.FitWindowToWorkArea(this, 0.90, 0.88);
        RefreshUiState();
    }

    private void RefreshUiState()
    {
        TxtHwId.Text = $"ID de hardware ligado: {LicenseService.GetShortHardwareId()}";

        if (EditionConfig.IsPaidPro)
        {
            PanelActivate.Visibility = Visibility.Collapsed;
            PanelActiveInfo.Visibility = Visibility.Visible;

            var rec = LicenseService.CurrentLicense;
            if (rec != null)
            {
                TxtLicenseDetails.Text =
                    $"Clave: {rec.LicenseKeyMasked}\n" +
                    $"Titular: {rec.BuyerEmail}\n" +
                    $"Activada: {rec.ActivatedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm}\n" +
                    "Estado: Ligada a este equipo (funciona sin conexión).";
                BtnDeactivate.Visibility = Visibility.Visible;
            }
            else
            {
                TxtLicenseDetails.Text = "Edición Pro directa activa (compilación Pro completa).";
                BtnDeactivate.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            PanelActivate.Visibility = Visibility.Visible;
            PanelActiveInfo.Visibility = Visibility.Collapsed;

            var trial = LicenseService.GetTrialInfo();
            PanelTrialInfo.Visibility = Visibility.Visible;
            if (trial.State == TrialState.Active)
            {
                TxtTrialInfo.Text =
                    $"✦ Prueba Pro gratuita activa: te quedan {trial.DaysRemaining} día(s) con TODO desbloqueado " +
                    $"(vence el {trial.ExpiresAtUtc.ToLocalTime():yyyy-MM-dd}). Después sigues gratis con Community.";
            }
            else
            {
                TxtTrialInfo.Text =
                    "Tu prueba Pro de 14 días terminó. Sigues protegido gratis con Community; " +
                    "activa Pro por $5 (pago único) para recuperar Temas OLED, Gráfico en Vivo, Perfiles y Auditorías.";
            }
        }
    }

    private async void BtnActivate_Click(object sender, RoutedEventArgs e)
    {
        BtnActivate.IsEnabled = false;
        BtnActivate.Content = "Verificando con Gumroad...";
        TxtStatusMsg.Visibility = Visibility.Collapsed;

        var res = await LicenseService.ActivateWithGumroadKeyAsync(TxtLicenseKey.Text);

        BtnActivate.IsEnabled = true;
        BtnActivate.Content = "Activar Licencia Pro";

        TxtStatusMsg.Visibility = Visibility.Visible;
        TxtStatusMsg.Text = res.Message;
        TxtStatusMsg.Foreground = new SolidColorBrush(res.Success
            ? System.Windows.Media.Color.FromRgb(52, 211, 153)
            : System.Windows.Media.Color.FromRgb(251, 191, 36));

        if (res.Success)
        {
            LicenseStateChanged = true;
            RefreshUiState();
            System.Windows.MessageBox.Show(this, res.Message, "ObsidianFan Pro Activado", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void BtnBuyKey_Click(object sender, RoutedEventArgs e) => EditionConfig.OpenProUpgradePage();

    private void BtnDeactivate_Click(object sender, RoutedEventArgs e)
    {
        if (System.Windows.MessageBox.Show(
                this,
                "¿Quitar la licencia Pro de este equipo y volver a edición Community (Open Source)?",
                "Quitar licencia",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        LicenseService.DeactivateLocalLicense();
        LicenseStateChanged = true;
        RefreshUiState();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = LicenseStateChanged;
        Close();
    }
}
