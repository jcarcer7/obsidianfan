using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace ObsidianFan.Services;

public static class ThemeManager
{
    public const string ThemeBlack = "Negro Profundo";
    public const string ThemeMidnight = "Medianoche Pro";
    public const string ThemeEmerald = "Esmeralda Pro";
    public const string ThemeCobalt = "Azul Cobalto Pro";
    public const string ThemeBlackGold = "Obsidiana Oro";
    public const string ThemeLight = "Claro";

    public static readonly string[] AvailableThemes =
    {
        ThemeBlack,
        ThemeBlackGold,
        ThemeEmerald,
        ThemeCobalt,
        ThemeMidnight,
        ThemeLight
    };

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static string CurrentTheme { get; private set; } = ThemeBlack;
    public static bool IsDarkTheme => CurrentTheme != ThemeLight;

    /// <summary>
    /// Ensures any window fits cleanly inside the current monitor's usable WorkArea (never hidden behind taskbar).
    /// </summary>
    public static void FitWindowToWorkArea(Window window, double maxWidthRatio = 0.94, double maxHeightRatio = 0.92)
    {
        try
        {
            var area = SystemParameters.WorkArea;
            if (area.Width <= 0 || area.Height <= 0) return;

            double maxW = Math.Max(600, area.Width * maxWidthRatio);
            double maxH = Math.Max(420, area.Height * maxHeightRatio);

            window.MaxWidth = area.Width;
            window.MaxHeight = area.Height;

            if (window.Width > maxW) window.Width = maxW;
            if (window.Height > maxH) window.Height = maxH;

            // Keep centered inside usable work area
            if (window.WindowState == WindowState.Normal)
            {
                window.Left = area.Left + Math.Max(0, (area.Width - window.Width) / 2.0);
                window.Top = area.Top + Math.Max(0, (area.Height - window.Height) / 2.0);
            }
        }
        catch { }
    }

    public static void ApplyTheme(string? themeName)
    {
        string resolved = themeName switch
        {
            ThemeMidnight => ThemeMidnight,
            ThemeEmerald => ThemeEmerald,
            ThemeCobalt => ThemeCobalt,
            ThemeBlackGold => ThemeBlackGold,
            ThemeLight => ThemeLight,
            _ => ThemeBlack
        };

        CurrentTheme = resolved;

        var palette = resolved switch
        {
            ThemeMidnight => GetMidnightPalette(),
            ThemeEmerald => GetEmeraldPalette(),
            ThemeCobalt => GetCobaltPalette(),
            ThemeBlackGold => GetBlackGoldPalette(),
            ThemeLight => GetLightPalette(),
            _ => GetObsidianBlackPalette()
        };

        var app = System.Windows.Application.Current;
        if (app == null) return;

        foreach (var kv in palette)
        {
            var brush = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(kv.Value));
            brush.Freeze();
            app.Resources[kv.Key] = brush;
        }

        // Update Windows 11 native title bars on all currently open windows
        foreach (Window win in app.Windows)
        {
            ApplyWindowTitleBarTheme(win);
        }
    }

    public static void ApplyWindowTitleBarTheme(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            int useDark = IsDarkTheme ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));
        }
        catch { }
    }

    /// <summary>
    /// Tema Negro Profundo (Obsidian OLED) — máximo contraste con letras blancas nítidas.
    /// </summary>
    private static Dictionary<string, string> GetObsidianBlackPalette() => new()
    {
        ["AppBgBrush"] = "#090B10",
        ["PanelBgBrush"] = "#11151E",
        ["CardBgBrush"] = "#171D29",
        ["HeaderBgBrush"] = "#1A2130",
        ["SubHeaderBgBrush"] = "#131822",
        ["PanelBorderBrush"] = "#263042",
        ["SubtleBorderBrush"] = "#1E2636",
        ["TextPrimaryBrush"] = "#F8FAFC",
        ["TextSecondaryBrush"] = "#A3B1C6",
        ["AccentBlueBrush"] = "#0EA5E9",
        ["AccentBlueHoverBrush"] = "#38BDF8",
        ["AccentBluePressedBrush"] = "#0284C7",
        ["ButtonBgBrush"] = "#1C2433",
        ["ButtonHoverBgBrush"] = "#263247",
        ["ButtonPressedBgBrush"] = "#151D2B",
        ["ButtonBorderBrush"] = "#334155",
        ["InputBgBrush"] = "#151B26",
        ["InputBorderBrush"] = "#334155",
        ["ItemHoverBgBrush"] = "#1E293B",
        ["ProgressBgBrush"] = "#1E293B",
        ["InfoBgBrush"] = "#101E2E",
        ["InfoBorderBrush"] = "#1E3A5F",
        ["WarnBoxBgBrush"] = "#261F0E",
        ["WarnBoxBorderBrush"] = "#5C4716",
        ["WarnBoxTextBrush"] = "#FCD34D",
        ["DangerBoxBgBrush"] = "#2A1215",
        ["DangerBoxBorderBrush"] = "#7F1D1D",
        ["DangerBoxTextBrush"] = "#FCA5A5",
        ["HeatWarmBrush"] = "#FBBF24",
        ["HeatHotBrush"] = "#F87171",
    };

    /// <summary>
    /// Tema Medianoche Pro (Apple Space Midnight) — azul grafito espacial elegante de alto contraste.
    /// </summary>
    private static Dictionary<string, string> GetMidnightPalette() => new()
    {
        ["AppBgBrush"] = "#0F172A",
        ["PanelBgBrush"] = "#1E293B",
        ["CardBgBrush"] = "#243247",
        ["HeaderBgBrush"] = "#283750",
        ["SubHeaderBgBrush"] = "#182234",
        ["PanelBorderBrush"] = "#334155",
        ["SubtleBorderBrush"] = "#2B394F",
        ["TextPrimaryBrush"] = "#F1F5F9",
        ["TextSecondaryBrush"] = "#CBD5E1",
        ["AccentBlueBrush"] = "#3B82F6",
        ["AccentBlueHoverBrush"] = "#60A5FA",
        ["AccentBluePressedBrush"] = "#2563EB",
        ["ButtonBgBrush"] = "#2A3952",
        ["ButtonHoverBgBrush"] = "#364A6A",
        ["ButtonPressedBgBrush"] = "#1F2C41",
        ["ButtonBorderBrush"] = "#475569",
        ["InputBgBrush"] = "#172033",
        ["InputBorderBrush"] = "#475569",
        ["ItemHoverBgBrush"] = "#334155",
        ["ProgressBgBrush"] = "#0F172A",
        ["InfoBgBrush"] = "#172554",
        ["InfoBorderBrush"] = "#1D4ED8",
        ["WarnBoxBgBrush"] = "#2B2210",
        ["WarnBoxBorderBrush"] = "#715315",
        ["WarnBoxTextBrush"] = "#FDE047",
        ["DangerBoxBgBrush"] = "#321419",
        ["DangerBoxBorderBrush"] = "#991B1B",
        ["DangerBoxTextBrush"] = "#FCA5A5",
        ["HeatWarmBrush"] = "#FBBF24",
        ["HeatHotBrush"] = "#FB7185",
    };

    /// <summary>
    /// Tema Claro Clásico (contraste mejorado).
    /// </summary>
    private static Dictionary<string, string> GetLightPalette() => new()
    {
        ["AppBgBrush"] = "#ECEFF4",
        ["PanelBgBrush"] = "#FFFFFF",
        ["CardBgBrush"] = "#F8FAFC",
        ["HeaderBgBrush"] = "#E2E8F0",
        ["SubHeaderBgBrush"] = "#F1F5F9",
        ["PanelBorderBrush"] = "#CBD5E1",
        ["SubtleBorderBrush"] = "#E2E8F0",
        ["TextPrimaryBrush"] = "#0F172A",
        ["TextSecondaryBrush"] = "#334155",
        ["AccentBlueBrush"] = "#0066CC",
        ["AccentBlueHoverBrush"] = "#0052A3",
        ["AccentBluePressedBrush"] = "#004080",
        ["ButtonBgBrush"] = "#FFFFFF",
        ["ButtonHoverBgBrush"] = "#EFF6FF",
        ["ButtonPressedBgBrush"] = "#DBEAFE",
        ["ButtonBorderBrush"] = "#94A3B8",
        ["InputBgBrush"] = "#FFFFFF",
        ["InputBorderBrush"] = "#94A3B8",
        ["ItemHoverBgBrush"] = "#E2E8F0",
        ["ProgressBgBrush"] = "#E2E8F0",
        ["InfoBgBrush"] = "#EFF6FF",
        ["InfoBorderBrush"] = "#BFDBFE",
        ["WarnBoxBgBrush"] = "#FFFBEB",
        ["WarnBoxBorderBrush"] = "#FDE68A",
        ["WarnBoxTextBrush"] = "#92400E",
        ["DangerBoxBgBrush"] = "#FEF2F2",
        ["DangerBoxBorderBrush"] = "#FECACA",
        ["DangerBoxTextBrush"] = "#991B1B",
        ["HeatWarmBrush"] = "#D97706",
        ["HeatHotBrush"] = "#DC2626",
    };

    /// <summary>
    /// Tema Esmeralda Pro — verde oscuro OLED con acentos esmeralda de alto contraste.
    /// </summary>
    private static Dictionary<string, string> GetEmeraldPalette() => new()
    {
        ["AppBgBrush"] = "#050D0A",
        ["PanelBgBrush"] = "#0B1914",
        ["CardBgBrush"] = "#10241D",
        ["HeaderBgBrush"] = "#132B22",
        ["SubHeaderBgBrush"] = "#0D1E18",
        ["PanelBorderBrush"] = "#1F4738",
        ["SubtleBorderBrush"] = "#163328",
        ["TextPrimaryBrush"] = "#F0FDF9",
        ["TextSecondaryBrush"] = "#9CC4B5",
        ["AccentBlueBrush"] = "#059669",
        ["AccentBlueHoverBrush"] = "#10B981",
        ["AccentBluePressedBrush"] = "#047857",
        ["ButtonBgBrush"] = "#122B22",
        ["ButtonHoverBgBrush"] = "#1A3D30",
        ["ButtonPressedBgBrush"] = "#0D2019",
        ["ButtonBorderBrush"] = "#285947",
        ["InputBgBrush"] = "#0B1B15",
        ["InputBorderBrush"] = "#285947",
        ["ItemHoverBgBrush"] = "#153328",
        ["ProgressBgBrush"] = "#122B22",
        ["InfoBgBrush"] = "#0A241B",
        ["InfoBorderBrush"] = "#10B981",
        ["WarnBoxBgBrush"] = "#261F0E",
        ["WarnBoxBorderBrush"] = "#5C4716",
        ["WarnBoxTextBrush"] = "#FCD34D",
        ["DangerBoxBgBrush"] = "#2A1215",
        ["DangerBoxBorderBrush"] = "#7F1D1D",
        ["DangerBoxTextBrush"] = "#FCA5A5",
        ["HeatWarmBrush"] = "#FBBF24",
        ["HeatHotBrush"] = "#F87171",
    };

    /// <summary>
    /// Tema Azul Cobalto Pro — azul profundo eléctrico de grado ingeniería.
    /// </summary>
    private static Dictionary<string, string> GetCobaltPalette() => new()
    {
        ["AppBgBrush"] = "#060C1A",
        ["PanelBgBrush"] = "#0C172E",
        ["CardBgBrush"] = "#112142",
        ["HeaderBgBrush"] = "#152850",
        ["SubHeaderBgBrush"] = "#0E1B36",
        ["PanelBorderBrush"] = "#234078",
        ["SubtleBorderBrush"] = "#192F59",
        ["TextPrimaryBrush"] = "#F0F7FF",
        ["TextSecondaryBrush"] = "#9EB7DF",
        ["AccentBlueBrush"] = "#2563EB",
        ["AccentBlueHoverBrush"] = "#3B82F6",
        ["AccentBluePressedBrush"] = "#1D4ED8",
        ["ButtonBgBrush"] = "#14264B",
        ["ButtonHoverBgBrush"] = "#1D3669",
        ["ButtonPressedBgBrush"] = "#0F1E3C",
        ["ButtonBorderBrush"] = "#2E5299",
        ["InputBgBrush"] = "#0B162C",
        ["InputBorderBrush"] = "#2E5299",
        ["ItemHoverBgBrush"] = "#172D59",
        ["ProgressBgBrush"] = "#112142",
        ["InfoBgBrush"] = "#0F234A",
        ["InfoBorderBrush"] = "#3B82F6",
        ["WarnBoxBgBrush"] = "#261F0E",
        ["WarnBoxBorderBrush"] = "#5C4716",
        ["WarnBoxTextBrush"] = "#FCD34D",
        ["DangerBoxBgBrush"] = "#2A1215",
        ["DangerBoxBorderBrush"] = "#7F1D1D",
        ["DangerBoxTextBrush"] = "#FCA5A5",
        ["HeatWarmBrush"] = "#FBBF24",
        ["HeatHotBrush"] = "#F87171",
    };

    /// <summary>
    /// Tema Obsidiana Oro — negro OLED puro con líneas y bordes dorados metálicos de lujo.
    /// </summary>
    private static Dictionary<string, string> GetBlackGoldPalette() => new()
    {
        ["AppBgBrush"] = "#050507",
        ["PanelBgBrush"] = "#0C0B0F",
        ["CardBgBrush"] = "#131117",
        ["HeaderBgBrush"] = "#18151D",
        ["SubHeaderBgBrush"] = "#0F0E13",
        ["PanelBorderBrush"] = "#9E7B2C",
        ["SubtleBorderBrush"] = "#5C4618",
        ["TextPrimaryBrush"] = "#FAF6EC",
        ["TextSecondaryBrush"] = "#CBBF9E",
        ["AccentBlueBrush"] = "#B8860B",
        ["AccentBlueHoverBrush"] = "#D4AF37",
        ["AccentBluePressedBrush"] = "#966B08",
        ["ButtonBgBrush"] = "#18151B",
        ["ButtonHoverBgBrush"] = "#241F24",
        ["ButtonPressedBgBrush"] = "#110F14",
        ["ButtonBorderBrush"] = "#C59B38",
        ["InputBgBrush"] = "#0B0A0E",
        ["InputBorderBrush"] = "#9E7B2C",
        ["ItemHoverBgBrush"] = "#1E1A20",
        ["ProgressBgBrush"] = "#1C1814",
        ["InfoBgBrush"] = "#1A150B",
        ["InfoBorderBrush"] = "#C59B38",
        ["WarnBoxBgBrush"] = "#261E0A",
        ["WarnBoxBorderBrush"] = "#B8860B",
        ["WarnBoxTextBrush"] = "#FDE047",
        ["DangerBoxBgBrush"] = "#2A1215",
        ["DangerBoxBorderBrush"] = "#8C2222",
        ["DangerBoxTextBrush"] = "#FCA5A5",
        ["HeatWarmBrush"] = "#F59E0B",
        ["HeatHotBrush"] = "#F87171",
    };
}
