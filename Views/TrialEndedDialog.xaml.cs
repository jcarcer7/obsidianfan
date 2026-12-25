using System.Windows;
using ObsidianFan.Services;

namespace ObsidianFan.Views;

public enum TrialEndedChoice
{
    Continue = 0,
    Buy = 1,
    EnterKey = 2
}

/// <summary>
/// Shown once when the 14-day Pro trial ends. Never blocks the app: the user can always
/// keep using Community for free.
/// </summary>
public partial class TrialEndedDialog : Window
{
    public TrialEndedChoice Choice { get; private set; } = TrialEndedChoice.Continue;

    public TrialEndedDialog()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyWindowTitleBarTheme(this);

        Title = $"{LocalizationService.T("trial_end_title")} — ObsidianFan";
        TxtTitle.Text = LocalizationService.T("trial_end_title");
        TxtBody.Text = LocalizationService.T("trial_end_body");
        BtnBuy.Content = LocalizationService.T("trial_end_buy");
        BtnKey.Content = LocalizationService.T("trial_end_key");
        BtnContinue.Content = LocalizationService.T("trial_end_continue");
    }

    private void BtnBuy_Click(object sender, RoutedEventArgs e)
    {
        Choice = TrialEndedChoice.Buy;
        Close();
    }

    private void BtnKey_Click(object sender, RoutedEventArgs e)
    {
        Choice = TrialEndedChoice.EnterKey;
        Close();
    }

    private void BtnContinue_Click(object sender, RoutedEventArgs e)
    {
        Choice = TrialEndedChoice.Continue;
        Close();
    }
}
