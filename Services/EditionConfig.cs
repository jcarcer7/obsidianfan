using System.Diagnostics;

namespace ObsidianFan.Services;

/// <summary>
/// Compile-time edition metadata for Open Core distribution:
/// - Community (Open Source, GPL-3.0, Free): full hardware telemetry, fan control & Watchdog safety.
///   Includes an automatic 14-day full Pro trial (no card, no account) on first launch.
/// - Pro ($5 one-time): adds Live Thermal Trend Graph, Full Thermal Audit + Export,
///   Disk/Board/PSU Hardware Audit, OLED themes, Unlimited Custom Presets, and AC/Battery Auto-Switch.
/// </summary>
public static class EditionConfig
{
#if EDITION_PRO
    public static bool IsPro => true;
    public static bool IsPaidPro => true;
    public static bool IsTrial => false;
    public static int TrialDaysRemaining => 0;
    public static string ProductName => "ObsidianFan Pro";
    public static string EditionBadge => "PRO";
    public static string VersionLabel => "v3.3 Pro";
#else
    // Community: Pro features are unlocked by (a) a valid Gumroad license or (b) the automatic
    // 14-day full Pro trial that starts on first launch. After the trial, Community stays free forever.
    public static bool IsPaidPro => LicenseService.IsActivatedPro;
    public static bool IsTrial => !IsPaidPro && LicenseService.GetTrialInfo().IsActive;
    public static int TrialDaysRemaining => IsTrial ? LicenseService.GetTrialInfo().DaysRemaining : 0;
    public static bool IsPro => IsPaidPro || LicenseService.GetTrialInfo().IsActive;
    public static string ProductName => IsPaidPro ? "ObsidianFan Pro" : IsTrial ? "ObsidianFan Pro (Prueba)" : "ObsidianFan Community";
    public static string EditionBadge => IsPaidPro ? "PRO" : IsTrial ? "PRUEBA PRO" : "OPEN SOURCE";
    public static string VersionLabel => IsPaidPro
        ? "v3.3 Pro (Licencia Activa)"
        : IsTrial ? $"v3.3 Prueba Pro ({TrialDaysRemaining} d)" : "v3.3 Open Source";
#endif

    public const string OfficialWebsiteUrl = "https://www.obsidiansuite.org";
    public const string ProUpgradeUrl = "https://jcarcer.gumroad.com/l/cfkfeo";

    public static void OpenProUpgradePage()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = ProUpgradeUrl,
                UseShellExecute = true
            });
        }
        catch { }
    }
}
