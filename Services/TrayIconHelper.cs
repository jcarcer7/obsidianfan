using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace ObsidianFan.Services;

public static class TrayIconHelper
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static Icon CreateDynamicTrayIcon(
        int? rpm,
        double? tempCelsius,
        bool useFahrenheit,
        bool isHardwareConnected = true,
        bool isEmergencyActive = false)
    {
        // 64x64 high-resolution canvas for maximum clarity on Retina/4K Boot Camp displays
        const int size = 64;
        using var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);

        g.SmoothingMode = SmoothingMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        bool hasTemp = tempCelsius.HasValue && tempCelsius.Value > 0;
        double currentTemp = tempCelsius ?? 0;
        double displayTemp = useFahrenheit ? (currentTemp * 9.0 / 5.0 + 32.0) : currentTemp;
        string mainText = hasTemp ? $"{Math.Round(displayTemp):0}°" : (isHardwareConnected ? "--" : "!");

        Color accentColor;
        Color bgColor;

        if (isEmergencyActive)
        {
            accentColor = Color.FromArgb(255, 255, 255, 255);
            bgColor = Color.FromArgb(255, 220, 38, 38); // Solid emergency red
        }
        else if (!isHardwareConnected)
        {
            accentColor = Color.FromArgb(255, 251, 146, 60); // Orange warning if SMC disconnected
            bgColor = Color.FromArgb(245, 55, 20, 12);
        }
        else if (currentTemp >= 78.0)
        {
            accentColor = Color.FromArgb(255, 248, 113, 113); // Hot red
            bgColor = Color.FromArgb(245, 48, 10, 16);
        }
        else if (currentTemp >= 67.0)
        {
            accentColor = Color.FromArgb(255, 251, 146, 60); // Warm orange
            bgColor = Color.FromArgb(245, 48, 22, 6);
        }
        else if (currentTemp >= 54.0)
        {
            accentColor = Color.FromArgb(255, 250, 204, 21); // Amber
            bgColor = Color.FromArgb(245, 40, 32, 6);
        }
        else
        {
            accentColor = Color.FromArgb(255, 74, 222, 128); // Cool green
            bgColor = Color.FromArgb(245, 8, 36, 20);
        }

        // 1. Rounded tile with dynamic thermal border
        using (var bgBrush = new SolidBrush(bgColor))
        using (var borderPen = new Pen(isEmergencyActive ? Color.Yellow : accentColor, 3.5f))
        {
            var rect = new Rectangle(2, 2, size - 5, size - 5);
            DrawRoundedRectangle(g, rect, 10, bgBrush, borderPen);
        }

        using var sf = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center
        };

        // 2. Maximum-size temperature digits
        float fontSize = mainText.Length > 3 ? 27.0f : 31.0f;
        using (var font = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var brush = new SolidBrush(accentColor))
        {
            g.DrawString(mainText, font, brush, new RectangleF(0, 0, size, size - 4), sf);
        }

        // 3. Bottom thermal intensity bar
        if (hasTemp)
        {
            int barWidth = (int)Math.Clamp((currentTemp - 35.0) / 60.0 * (size - 16), 8, size - 16);
            using var barBrush = new SolidBrush(isEmergencyActive ? Color.Yellow : accentColor);
            g.FillRectangle(barBrush, 8, size - 8, barWidth, 4);
        }

        // 4. Small red corner dot if SMC disconnected while showing GPU temp
        if (!isHardwareConnected)
        {
            using var dotBrush = new SolidBrush(Color.FromArgb(255, 239, 68, 68));
            g.FillEllipse(dotBrush, size - 15, 4, 10, 10);
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var tempIcon = Icon.FromHandle(hIcon);
            return (Icon)tempIcon.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static void DrawRoundedRectangle(Graphics g, Rectangle bounds, int radius, Brush fillBrush, Pen borderPen)
    {
        using var path = new GraphicsPath();
        int d = radius * 2;
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();

        g.FillPath(fillBrush, path);
        g.DrawPath(borderPen, path);
    }
}
