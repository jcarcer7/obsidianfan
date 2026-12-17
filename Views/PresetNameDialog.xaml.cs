using System.Windows;

namespace ObsidianFan.Views;

public partial class PresetNameDialog : Window
{
    public string PresetName { get; private set; } = string.Empty;

    public PresetNameDialog(string initialName)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Services.ThemeManager.ApplyWindowTitleBarTheme(this);
        TxtPresetName.Text = initialName;
        Loaded += (_, _) =>
        {
            TxtPresetName.Focus();
            TxtPresetName.SelectAll();
        };
    }

    private void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        string name = TxtPresetName.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            System.Windows.MessageBox.Show(this, "Por favor escribe un nombre válido para el perfil.", "Nombre requerido",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        PresetName = name;
        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
