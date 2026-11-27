using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace WattMeter;

public sealed class TrayIconRenderer : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private readonly record struct RenderKey(
        TrayMetric TopMetric,
        TrayMetric BottomMetric,
        string TopText,
        int TopArgb,
        string BottomText,
        int BottomArgb,
        int BorderArgb);

    private const int IconSize = 32;
    private readonly Bitmap _bmp;
    private readonly Graphics _g;
    private readonly StringFormat _measureFormat;
    private readonly StringFormat _drawFormat;
    private Icon? _currentIcon;
    private RenderKey? _lastKey;

    public TrayIconRenderer()
    {
        _bmp = new Bitmap(IconSize, IconSize);
        _bmp.SetResolution(96f, 96f);
        _g = Graphics.FromImage(_bmp);
        _g.SmoothingMode = SmoothingMode.AntiAlias;
        _g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        _measureFormat = new StringFormat(StringFormat.GenericTypographic);
        _measureFormat.FormatFlags |= StringFormatFlags.NoWrap;

        _drawFormat = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap
        };
    }

    public Icon Render(TelemetrySnapshot snap, AppSettings settings)
    {
        (TrayMetric topMetric, TrayMetric bottomMetric) = settings.GetEffectiveTrayMetrics();
        (string topText, Color topColor) = FormatMetric(snap, settings, topMetric);
        (string bottomText, Color bottomColor) = FormatMetric(snap, settings, bottomMetric);
        Color borderColor = GetAccentBorder(snap);

        var key = new RenderKey(
            topMetric,
            bottomMetric,
            topText,
            topColor.ToArgb(),
            bottomText,
            bottomColor.ToArgb(),
            borderColor.ToArgb());

        if (_currentIcon is not null && _lastKey == key)
            return _currentIcon;

        _g.Clear(Color.Transparent);

        using var bgBrush = new SolidBrush(Color.FromArgb(240, 22, 24, 31));
        using var borderPen = new Pen(borderColor, 1.5f);
        using var path = CreateRoundedRect(new RectangleF(0.5f, 0.5f, IconSize - 1.5f, IconSize - 1.5f), 5f);
        _g.FillPath(bgBrush, path);
        _g.DrawPath(borderPen, path);

        if (bottomMetric == TrayMetric.None && topMetric != TrayMetric.None)
        {
            DrawFittedLine(_g, topText, topColor, new RectangleF(0.5f, 0.5f, IconSize - 1f, IconSize - 1f), startPx: 28f, fontName: "Bahnschrift");
        }
        else if (topMetric == TrayMetric.None && bottomMetric != TrayMetric.None)
        {
            DrawFittedLine(_g, bottomText, bottomColor, new RectangleF(0.5f, 0.5f, IconSize - 1f, IconSize - 1f), startPx: 28f, fontName: "Bahnschrift");
        }
        else
        {
            if (topMetric != TrayMetric.None)
                DrawFittedLine(_g, topText, topColor, new RectangleF(1f, 2f, IconSize - 2f, 14f));
            if (bottomMetric != TrayMetric.None)
                DrawFittedLine(_g, bottomText, bottomColor, new RectangleF(1f, 16f, IconSize - 2f, 14f));
        }

        IntPtr hIcon = _bmp.GetHicon();
        Icon newIcon = (Icon)Icon.FromHandle(hIcon).Clone();
        DestroyIcon(hIcon);

        _currentIcon?.Dispose();
        _currentIcon = newIcon;
        _lastKey = key;
        return newIcon;
    }

    internal static float ComputeFittedPixelSize(Graphics g, string text, float maxWidth, float startPx = 12.5f, float minPx = 7.5f, float maxHeight = float.MaxValue, string fontName = "Segoe UI")
    {
        using var sf = new StringFormat(StringFormat.GenericTypographic);
        sf.FormatFlags |= StringFormatFlags.NoWrap;

        float px = startPx;
        while (px > minPx)
        {
            using var probeFont = new Font(fontName, px, FontStyle.Bold, GraphicsUnit.Pixel);
            SizeF sz = g.MeasureString(text, probeFont, 1000, sf);
            if (sz.Width <= maxWidth && sz.Height <= maxHeight)
                return px;
            px -= 0.5f;
        }
        return minPx;
    }

    private void DrawFittedLine(Graphics g, string text, Color color, RectangleF box, float startPx = 12.5f, string fontName = "Segoe UI")
    {
        float px = ComputeFittedPixelSize(g, text, box.Width - 0.5f, startPx, maxHeight: box.Height, fontName: fontName);
        using var font = new Font(fontName, px, FontStyle.Bold, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, box, _drawFormat);
    }

    internal static (string Text, Color Color) FormatMetric(TelemetrySnapshot snap, AppSettings settings, TrayMetric metric)
    {
        return metric switch
        {
            TrayMetric.SystemWatts => FormatWatts(snap.TotalSystemPowerW ?? snap.BatteryPowerW ?? snap.CpuPowerW, Color.FromArgb(226, 232, 240)),
            TrayMetric.BatteryWatts => FormatBatteryWatts(snap.BatteryPowerW),
            TrayMetric.WallWatts => FormatWatts(snap.WallPowerW, snap.WallPowerIsEstimated ? Color.FromArgb(250, 204, 21) : Color.FromArgb(226, 232, 240)),
            TrayMetric.CpuWatts => FormatWatts(snap.CpuPowerW, Color.FromArgb(56, 189, 248)),
            TrayMetric.GpuWatts => FormatWatts(snap.DgpuPowerW ?? snap.IgpuPowerW, Color.FromArgb(192, 132, 252)),
            TrayMetric.IgpuWatts => FormatWatts(snap.IgpuPowerW, Color.FromArgb(167, 139, 250)),
            TrayMetric.DgpuWatts => FormatWatts(snap.DgpuPowerW, Color.FromArgb(244, 114, 182)),
            TrayMetric.CpuTemp => FormatTemp(snap.CpuTempC, settings.UseFahrenheit, snap),
            TrayMetric.GpuTemp => FormatTemp(snap.DgpuTempC ?? snap.IgpuTempC, settings.UseFahrenheit, snap),
            TrayMetric.BatteryPercent => snap.HasBattery && snap.BatteryChargePercent.HasValue
                ? ($"{snap.BatteryChargePercent.Value:F0}%", Color.FromArgb(148, 163, 184))
                : ("--", Color.FromArgb(148, 163, 184)),
            _ => ("", Color.Transparent)
        };
    }

    private static (string Text, Color Color) FormatWatts(double? watts, Color color) =>
        watts.HasValue
            ? ($"{Math.Round(Math.Abs(watts.Value)):F0}W", color)
            : ("--", Color.FromArgb(160, 170, 185));

    private static (string Text, Color Color) FormatBatteryWatts(double? watts)
    {
        if (!watts.HasValue) return ("--", Color.FromArgb(160, 170, 185));
        if (watts.Value > 0.4) return ($"+{Math.Round(watts.Value):F0}W", Color.FromArgb(74, 222, 128));
        if (watts.Value < -0.4) return ($"-{Math.Round(Math.Abs(watts.Value)):F0}W", Color.FromArgb(96, 165, 250));
        return ("0W", Color.FromArgb(203, 213, 225));
    }

    private static (string Text, Color Color) FormatTemp(double? tempC, bool useFahrenheit, TelemetrySnapshot snap)
    {
        if (!tempC.HasValue)
        {
            if (snap.HasBattery && snap.BatteryChargePercent.HasValue)
                return ($"{snap.BatteryChargePercent.Value:F0}%", Color.FromArgb(148, 163, 184));
            return ("--", Color.FromArgb(148, 163, 184));
        }

        double display = useFahrenheit ? tempC.Value * 9.0 / 5.0 + 32.0 : tempC.Value;
        Color color = tempC.Value switch
        {
            >= 85 => Color.FromArgb(248, 113, 113),
            >= 68 => Color.FromArgb(251, 191, 36),
            _ => Color.FromArgb(74, 222, 128)
        };
        return ($"{Math.Round(display):F0}°", color);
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
        _g.Dispose();
        _bmp.Dispose();
        _measureFormat.Dispose();
        _drawFormat.Dispose();
    }
}
