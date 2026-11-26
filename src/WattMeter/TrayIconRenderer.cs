using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace WattMeter;

public sealed class TrayIconRenderer : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private Icon? _currentIcon;

    public Icon Render(TelemetrySnapshot snap, AppSettings settings)
    {
        (string topText, Color topColor) = GetTopMetric(snap, settings.TrayMode);
        (string bottomText, Color bottomColor) = GetBottomMetric(snap, settings);

        const int size = 32;
        using var bmp = new Bitmap(size, size);
        bmp.SetResolution(96f, 96f);

        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.Transparent);

        using var bgBrush = new SolidBrush(Color.FromArgb(240, 22, 24, 31));
        using var borderPen = new Pen(GetAccentBorder(snap), 1.5f);
        using var path = CreateRoundedRect(new RectangleF(0.5f, 0.5f, size - 1.5f, size - 1.5f), 5f);
        g.FillPath(bgBrush, path);
        g.DrawPath(borderPen, path);

        DrawFittedLine(g, topText, topColor, new RectangleF(1f, 2f, size - 2f, 14f));
        DrawFittedLine(g, bottomText, bottomColor, new RectangleF(1f, 16f, size - 2f, 14f));

        IntPtr hIcon = bmp.GetHicon();
        Icon newIcon = (Icon)Icon.FromHandle(hIcon).Clone();
        DestroyIcon(hIcon);

        _currentIcon?.Dispose();
        _currentIcon = newIcon;
        return newIcon;
    }

    internal static float ComputeFittedPixelSize(Graphics g, string text, float maxWidth, float startPx = 12.5f, float minPx = 7.5f)
    {
        using var sf = StringFormat.GenericTypographic;
        sf.FormatFlags |= StringFormatFlags.NoWrap;

        float px = startPx;
        while (px > minPx)
        {
            using var probeFont = new Font("Segoe UI", px, FontStyle.Bold, GraphicsUnit.Pixel);
            SizeF sz = g.MeasureString(text, probeFont, 1000, sf);
            if (sz.Width <= maxWidth)
                return px;
            px -= 0.5f;
        }
        return minPx;
    }

    private static void DrawFittedLine(Graphics g, string text, Color color, RectangleF box)
    {
        float px = ComputeFittedPixelSize(g, text, box.Width - 1f);
        using var font = new Font("Segoe UI", px, FontStyle.Bold, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        using var sf = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap
        };
        g.DrawString(text, font, brush, box, sf);
    }

    private static (string Text, Color Color) GetTopMetric(TelemetrySnapshot snap, TrayDisplayMode mode)
    {
        double? watts = mode switch
        {
            TrayDisplayMode.BatteryAndCpuTemp => snap.BatteryPowerW,
            TrayDisplayMode.WallAndCpuTemp => snap.WallPowerW,
            TrayDisplayMode.CpuPowerAndTemp => snap.CpuPowerW,
            TrayDisplayMode.GpuPowerAndTemp => snap.DgpuPowerW ?? snap.IgpuPowerW,
            _ => snap.TotalSystemPowerW ?? snap.BatteryPowerW ?? snap.CpuPowerW
        };

        if (!watts.HasValue) return ("--", Color.FromArgb(160, 170, 185));

        if (mode == TrayDisplayMode.BatteryAndCpuTemp)
        {
            if (watts.Value > 0.4) return ($"+{Math.Round(watts.Value):F0}W", Color.FromArgb(74, 222, 128));
            if (watts.Value < -0.4) return ($"-{Math.Round(Math.Abs(watts.Value)):F0}W", Color.FromArgb(96, 165, 250));
            return ("0W", Color.FromArgb(203, 213, 225));
        }

        double rounded = Math.Round(watts.Value);
        string text = $"{rounded:F0}W";
        Color color = mode == TrayDisplayMode.WallAndCpuTemp && snap.WallPowerIsEstimated
            ? Color.FromArgb(250, 204, 21)
            : Color.FromArgb(226, 232, 240);

        return (text, color);
    }

    private static (string Text, Color Color) GetBottomMetric(TelemetrySnapshot snap, AppSettings settings)
    {
        double? tempC = settings.TrayMode == TrayDisplayMode.GpuPowerAndTemp
            ? (snap.DgpuTempC ?? snap.IgpuTempC)
            : snap.CpuTempC;

        if (!tempC.HasValue)
        {
            if (snap.HasBattery && snap.BatteryChargePercent.HasValue)
                return ($"{snap.BatteryChargePercent.Value:F0}%", Color.FromArgb(148, 163, 184));
            return ("--", Color.FromArgb(148, 163, 184));
        }

        double display = settings.UseFahrenheit ? tempC.Value * 9.0 / 5.0 + 32.0 : tempC.Value;
        string text = $"{Math.Round(display):F0}°";

        Color color = tempC.Value switch
        {
            >= 85 => Color.FromArgb(248, 113, 113), // Red
            >= 68 => Color.FromArgb(251, 191, 36),  // Amber
            _ => Color.FromArgb(74, 222, 128)       // Green
        };

        return (text, color);
    }

    private static Color GetAccentBorder(TelemetrySnapshot snap)
    {
        if (snap.CpuTempC is >= 85) return Color.FromArgb(220, 248, 113, 113);
        if (snap.IsCharging == true) return Color.FromArgb(200, 74, 222, 128);
        if (snap.PowerOnline == false) return Color.FromArgb(200, 96, 165, 250);
        return Color.FromArgb(180, 71, 85, 105);
    }

    private static GraphicsPath CreateRoundedRect(RectangleF rect, float radius)
    {
        float d = radius * 2f;
        var path = new GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void Dispose()
    {
        _currentIcon?.Dispose();
        _currentIcon = null;
    }
}
