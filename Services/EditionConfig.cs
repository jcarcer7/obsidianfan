using System.Diagnostics;

namespace ObsidianFan.Services;

/// <summary>
/// Compile-time edition metadata for Open Core distribution:
/// - Community (Open Source, GPL-3.0, Free): full hardware telemetry, fan control & Watchdog safety.
/// - Pro ($5 one-time): adds Live Thermal Trend Graph, Full Thermal Audit + Export,
///   Unlimited Custom Presets, and AC/Battery Auto-Switch.
/// </summary>
public static class EditionConfig
{
#if EDITION_PRO
    public static bool IsPro => true;
    public static string ProductName => "ObsidianFan Pro";
    public static string EditionBadge => "PRO";
    public static string VersionLabel => "v3.1 Pro";
#else
    public static bool IsPro => LicenseService.IsActivatedPro;
    public static string ProductName => IsPro ? "ObsidianFan Pro" : "ObsidianFan Community";
    public static string EditionBadge => IsPro ? "PRO" : "OPEN SOURCE";
    public static string VersionLabel => IsPro ? "v3.1 Pro (Licencia Activa)" : "v3.1 Open Source";
#endif

    public const string OfficialWebsiteUrl = "https://d26ed5ynb4ksn3.cloudfront.net";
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
