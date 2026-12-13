using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WattMeter;

public sealed class TrayIconRenderer : IDisposable
{
    private readonly record struct RenderKey(
        TrayMetric TopMetric,
        TrayMetric BottomMetric,
        string TopText,
        int TopArgb,
        string BottomText,
        int BottomArgb,
        int BorderArgb,
        bool Transparent,
        bool HideUnits,
        bool LightTaskbar);

    private static readonly int[] IconSizes = [16, 20, 24, 32];
    private Icon? _currentIcon;
    private RenderKey? _lastKey;

    public Icon Render(TelemetrySnapshot snap, AppSettings settings)
    {
        (TrayMetric topMetric, TrayMetric bottomMetric) = settings.GetEffectiveTrayMetrics();
        (string topText, Color topColor) = FormatMetric(snap, settings, topMetric, settings.HideTrayUnits, settings.TrayTopCustomSensorId);
        (string bottomText, Color bottomColor) = FormatMetric(snap, settings, bottomMetric, settings.HideTrayUnits, settings.TrayBottomCustomSensorId);
        bool lightTaskbar = IsSystemTaskbarLight();
        Color borderColor = GetAccentBorder(snap);

        if (settings.TransparentTrayIcon && lightTaskbar)
        {
            topColor = DarkenForLightTaskbar(topColor);
            bottomColor = DarkenForLightTaskbar(bottomColor);
        }

        var key = new RenderKey(
            topMetric,
            bottomMetric,
            topText,
            topColor.ToArgb(),
            bottomText,
            bottomColor.ToArgb(),
            borderColor.ToArgb(),
            settings.TransparentTrayIcon,
            settings.HideTrayUnits,
            lightTaskbar);

        if (_currentIcon is not null && _lastKey == key)
            return _currentIcon;

        Icon newIcon = BuildMultiSizeIcon(
            topMetric, bottomMetric,
            topText, topColor,
            bottomText, bottomColor,
            borderColor,
            settings.TransparentTrayIcon,
            lightTaskbar);

        _currentIcon?.Dispose();
        _currentIcon = newIcon;
        _lastKey = key;
        return newIcon;
    }

    internal static Icon BuildMultiSizeIcon(
        TrayMetric topMetric,
        TrayMetric bottomMetric,
        string topText,
        Color topColor,
        string bottomText,
        Color bottomColor,
        Color borderColor,
        bool transparentBg,
        bool lightTaskbar)
    {
        var pngFrames = new byte[IconSizes.Length][];
        for (int i = 0; i < IconSizes.Length; i++)
        {
            int size = IconSizes[i];
            using var bmp = RenderFrame(
                size,
                topMetric, bottomMetric,
                topText, topColor,
                bottomText, bottomColor,
                borderColor,
                transparentBg,
                lightTaskbar);
            using var frameStream = new MemoryStream();
            bmp.Save(frameStream, ImageFormat.Png);
            pngFrames[i] = frameStream.ToArray();
        }

        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write((ushort)0); // reserved
        bw.Write((ushort)1); // type = icon
        bw.Write((ushort)IconSizes.Length);

        int offset = 6 + IconSizes.Length * 16;
        for (int i = 0; i < IconSizes.Length; i++)
        {
            byte dim = (byte)(IconSizes[i] >= 256 ? 0 : IconSizes[i]);
            bw.Write(dim);
            bw.Write(dim);
            bw.Write((byte)0);
            bw.Write((byte)0);
            bw.Write((ushort)1);
            bw.Write((ushort)32);
            bw.Write((uint)pngFrames[i].Length);
            bw.Write((uint)offset);
            offset += pngFrames[i].Length;
        }

        foreach (byte[] png in pngFrames)
            bw.Write(png);

        ms.Position = 0;
        return new Icon(ms);
    }

    internal static Bitmap RenderFrame(
        int size,
        TrayMetric topMetric,
        TrayMetric bottomMetric,
        string topText,
        Color topColor,
        string bottomText,
        Color bottomColor,
        Color borderColor,
        bool transparentBg,
        bool lightTaskbar)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        bmp.SetResolution(96f, 96f);

        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);

        float pad = transparentBg ? Math.Max(0.5f, size * 0.03f) : Math.Max(1.5f, size * 0.09f);
        if (!transparentBg)
        {
            using var bgBrush = new SolidBrush(Color.FromArgb(242, 20, 23, 31));
            using var borderPen = new Pen(borderColor, Math.Max(1f, size / 24f));
            using var path = CreateRoundedRect(new RectangleF(0.5f, 0.5f, size - 1f, size - 1f), size * 0.16f);
            g.FillPath(bgBrush, path);
            g.DrawPath(borderPen, path);
        }

        Color? outline = transparentBg
            ? (lightTaskbar ? Color.FromArgb(140, 255, 255, 255) : Color.FromArgb(180, 10, 12, 18))
            : null;

        bool singleTop = bottomMetric == TrayMetric.None && topMetric != TrayMetric.None;
        bool singleBottom = topMetric == TrayMetric.None && bottomMetric != TrayMetric.None;

        if (singleTop || singleBottom)
        {
            string val = singleTop ? topText : bottomText;
            Color col = singleTop ? topColor : bottomColor;
            var fullBox = new RectangleF(pad, pad, size - pad * 2, size - pad * 2);

            // If a single value ends with 'W' and has 1-2 digits (e.g. "7W", "17W"), draw huge digits + compact W.
            if (val.EndsWith('W') && val.Length is >= 2 and <= 3 && !val.Contains('-'))
            {
                string numPart = val[..^1];
                float splitW = fullBox.Width * 0.68f;
                var numBox = new RectangleF(fullBox.X, fullBox.Y, splitW, fullBox.Height);
                var unitBox = new RectangleF(numBox.Right + Math.Max(0.5f, size * 0.03f), fullBox.Y + fullBox.Height * 0.42f, fullBox.Right - numBox.Right - Math.Max(0.5f, size * 0.03f), fullBox.Height * 0.56f);
                DrawInkCenteredText(g, numPart, col, numBox, outline, size);
                DrawInkCenteredText(g, "W", Color.FromArgb(210, col), unitBox, outline, size);
            }
            else
            {
                DrawInkCenteredText(g, val, col, fullBox, outline, size);
            }
        }
        else
        {
            float rowGap = Math.Max(1f, size * 0.05f);
            float rowH = (size - pad * 2 - rowGap) / 2f;
            if (topMetric != TrayMetric.None)
                DrawInkCenteredText(g, topText, topColor, new RectangleF(pad, pad, size - pad * 2, rowH), outline, size);
            if (bottomMetric != TrayMetric.None)
                DrawInkCenteredText(g, bottomText, bottomColor, new RectangleF(pad, pad + rowH + rowGap, size - pad * 2, rowH), outline, size);
        }

        return bmp;
    }

    internal static RectangleF DrawInkCenteredText(
        Graphics g,
        string text,
        Color color,
        RectangleF targetBox,
        Color? outlineColor,
        int iconSize)
    {
        if (string.IsNullOrWhiteSpace(text) || targetBox.Width <= 1 || targetBox.Height <= 1)
            return RectangleF.Empty;

        using var path = new GraphicsPath();
        using var family = new FontFamily("Segoe UI");
        using var sf = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap };

        // Render at high reference em-size first, then uniformly scale actual inked pixels to fill targetBox.
        path.AddString(text, family, (int)FontStyle.Bold, 100f, PointF.Empty, sf);
        RectangleF inkBounds = path.GetBounds();
        if (inkBounds.Width <= 0.1f || inkBounds.Height <= 0.1f)
            return RectangleF.Empty;

        float scale = Math.Min(targetBox.Width / inkBounds.Width, targetBox.Height / inkBounds.Height);
        float scaledW = inkBounds.Width * scale;
        float scaledH = inkBounds.Height * scale;
        float destX = targetBox.X + (targetBox.Width - scaledW) / 2f;
        float destY = targetBox.Y + (targetBox.Height - scaledH) / 2f;

        using var matrix = new Matrix();
        matrix.Translate(destX - inkBounds.X * scale, destY - inkBounds.Y * scale);
        matrix.Scale(scale, scale);
        path.Transform(matrix);

        if (outlineColor.HasValue)
        {
            using var pen = new Pen(outlineColor.Value, Math.Max(1.2f, iconSize * 0.08f)) { LineJoin = LineJoin.Round };
            g.DrawPath(pen, path);
        }

        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
        return path.GetBounds();
    }

    internal static (string Text, Color Color) FormatMetric(
        TelemetrySnapshot snap,
        AppSettings settings,
        TrayMetric metric,
        bool hideUnits = false,
        string? customSensorId = null)
    {
        return metric switch
        {
            TrayMetric.SystemWatts => FormatWatts(snap.TotalSystemPowerW ?? snap.BatteryPowerW ?? snap.CpuPowerW, Color.FromArgb(241, 245, 249), hideUnits),
            TrayMetric.BatteryWatts => FormatBatteryWatts(snap.BatteryPowerW, hideUnits),
            TrayMetric.WallWatts => FormatWatts(snap.WallPowerW, snap.WallPowerIsEstimated ? Color.FromArgb(250, 204, 21) : Color.FromArgb(241, 245, 249), hideUnits),
            TrayMetric.CpuWatts => FormatWatts(snap.CpuPowerW, Color.FromArgb(56, 189, 248), hideUnits),
            TrayMetric.GpuWatts => FormatWatts(snap.DgpuPowerW ?? snap.IgpuPowerW, Color.FromArgb(192, 132, 252), hideUnits),
            TrayMetric.IgpuWatts => FormatWatts(snap.IgpuPowerW, Color.FromArgb(167, 139, 250), hideUnits),
            TrayMetric.DgpuWatts => FormatWatts(snap.DgpuPowerW, Color.FromArgb(244, 114, 182), hideUnits),
            TrayMetric.CpuTemp => FormatTemp(snap.CpuTempC, settings.UseFahrenheit, snap, hideUnits),
            TrayMetric.GpuTemp => FormatTemp(snap.DgpuTempC ?? snap.IgpuTempC, settings.UseFahrenheit, snap, hideUnits),
            TrayMetric.BatteryPercent => snap.HasBattery && snap.BatteryChargePercent.HasValue
                ? (hideUnits ? $"{snap.BatteryChargePercent.Value:F0}" : $"{snap.BatteryChargePercent.Value:F0}%", Color.FromArgb(148, 163, 184))
                : ("--", Color.FromArgb(148, 163, 184)),
            TrayMetric.Custom => FormatCustomMetric(snap, settings, customSensorId, hideUnits),
            _ => ("", Color.Transparent)
        };
    }

    private static (string Text, Color Color) FormatCustomMetric(
        TelemetrySnapshot snap,
        AppSettings settings,
        string? customSensorId,
        bool hideUnits)
    {
        if (string.IsNullOrWhiteSpace(customSensorId))
            return ("--", Color.FromArgb(148, 163, 184));

        CustomSensorReading? reading = null;
        for (int i = 0; i < snap.CustomSensors.Count; i++)
        {
            if (snap.CustomSensors[i].Id == customSensorId)
            {
                reading = snap.CustomSensors[i];
                break;
            }
        }

        if (reading is null || !reading.Value.HasValue)
            return ("--", Color.FromArgb(148, 163, 184));

        if (reading.SensorType.Equals("Temperature", StringComparison.OrdinalIgnoreCase))
            return FormatTemp(reading.Value, settings.UseFahrenheit, snap, hideUnits);

        string text = PowerCalculator.FormatSensorValue(reading.Value, reading.SensorType, settings.UseFahrenheit, compact: true, hideUnits);
        Color color = reading.SensorType switch
        {
            "Power" => Color.FromArgb(56, 189, 248),
            "Load" or "Level" or "Control" => Color.FromArgb(96, 165, 250),
            "Fan" => Color.FromArgb(45, 212, 191),
            "Clock" => Color.FromArgb(192, 132, 252),
            "Throughput" => Color.FromArgb(250, 204, 21),
            _ => Color.FromArgb(241, 245, 249)
        };
        return (text, color);
    }

    private static (string Text, Color Color) FormatWatts(double? watts, Color color, bool hideUnits) =>
        watts.HasValue
            ? (hideUnits ? $"{Math.Round(Math.Abs(watts.Value)):F0}" : $"{Math.Round(Math.Abs(watts.Value)):F0}W", color)
            : ("--", Color.FromArgb(160, 170, 185));

    private static (string Text, Color Color) FormatBatteryWatts(double? watts, bool hideUnits)
    {
        if (!watts.HasValue) return ("--", Color.FromArgb(160, 170, 185));
        string unit = hideUnits ? "" : "W";
        if (watts.Value > 0.4) return ($"+{Math.Round(watts.Value):F0}{unit}", Color.FromArgb(74, 222, 128));
        if (watts.Value < -0.4) return ($"-{Math.Round(Math.Abs(watts.Value)):F0}{unit}", Color.FromArgb(96, 165, 250));
        return ($"0{unit}", Color.FromArgb(203, 213, 225));
    }

    private static (string Text, Color Color) FormatTemp(double? tempC, bool useFahrenheit, TelemetrySnapshot snap, bool hideUnits)
    {
        if (!tempC.HasValue)
        {
            if (snap.HasBattery && snap.BatteryChargePercent.HasValue)
                return (hideUnits ? $"{snap.BatteryChargePercent.Value:F0}" : $"{snap.BatteryChargePercent.Value:F0}%", Color.FromArgb(148, 163, 184));
            return ("--", Color.FromArgb(148, 163, 184));
        }

        double display = useFahrenheit ? tempC.Value * 9.0 / 5.0 + 32.0 : tempC.Value;
        Color color = tempC.Value switch
        {
            >= 85 => Color.FromArgb(248, 113, 113),
            >= 68 => Color.FromArgb(251, 191, 36),
            _ => Color.FromArgb(74, 222, 128)
        };
        return (hideUnits ? $"{Math.Round(display):F0}" : $"{Math.Round(display):F0}°", color);
    }

    private static bool IsSystemTaskbarLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            object? val = key?.GetValue("SystemUsesLightTheme");
            return val is int i && i == 1;
        }
        catch
        {
            return false;
        }
    }

    private static Color DarkenForLightTaskbar(Color c)
    {
        if (c == Color.FromArgb(241, 245, 249) || c == Color.FromArgb(203, 213, 225))
            return Color.FromArgb(15, 23, 42);
        return Color.FromArgb(c.A, (int)(c.R * 0.65), (int)(c.G * 0.65), (int)(c.B * 0.65));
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
