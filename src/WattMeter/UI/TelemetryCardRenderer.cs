using System.Drawing.Drawing2D;
using System.Globalization;

namespace WattMeter;

internal static class TelemetryCardRenderer
{
    public static RectangleF DrawHeader(
        Graphics g,
        float s,
        int width,
        bool inSensorPicker,
        int backBtnRight,
        int resetBtnLeft,
        bool resetBtnVisible,
        int closeBtnLeft,
        string appVersion,
        TelemetrySnapshot? snap,
        out string badgeTooltip)
    {
        float headerTop = 10f * s;
        float headerH = 26f * s;

        if (inSensorPicker)
        {
            Font pickerTitleFont = AppleTheme.GetFont(13.5f, FontStyle.Bold, s);
            int titleX = backBtnRight + (int)Math.Round(10 * s);
            var titleRect = new Rectangle(titleX, (int)Math.Round(headerTop), Math.Max(40, closeBtnLeft - titleX - (int)Math.Round(8 * s)), (int)Math.Round(headerH));
            TextRenderer.DrawText(
                g,
                "System Sensors",
                pickerTitleFont,
                titleRect,
                AppleTheme.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            badgeTooltip = "";
            return RectangleF.Empty;
        }

        Font titleFont = AppleTheme.GetFont(14.5f, FontStyle.Bold, s);
        Font verFont = AppleTheme.GetFont(10.5f, FontStyle.Regular, s);
        Font badgeFont = AppleTheme.GetFont(9.2f, FontStyle.Bold, s);

        int titleStart = (int)Math.Round(14 * s);
        int headY = (int)Math.Round(headerTop);
        int headH = (int)Math.Round(headerH);

        Size titleSz = TextRenderer.MeasureText(g, "WattMeter", titleFont, Size.Empty, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(
            g,
            "WattMeter",
            titleFont,
            new Rectangle(titleStart, headY, titleSz.Width + 2, headH),
            AppleTheme.TextPrimary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        string ver = $"v{appVersion}";
        int verX = titleStart + titleSz.Width + (int)Math.Round(6 * s);
        Size verSz = TextRenderer.MeasureText(g, ver, verFont, Size.Empty, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(
            g,
            ver,
            verFont,
            new Rectangle(verX, headY + (int)Math.Round(1 * s), verSz.Width + 2, headH),
            AppleTheme.TextTertiary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        bool hasCpu = snap?.CpuPowerW.HasValue == true || snap?.CpuTempC.HasValue == true;
        bool hasGpu = snap?.IgpuPowerW.HasValue == true || snap?.IgpuTempC.HasValue == true || snap?.DgpuPowerW.HasValue == true || snap?.DgpuTempC.HasValue == true;
        string modeLabel = (hasCpu && hasGpu) || (hasCpu && snap?.IgpuName is null && snap?.DgpuName is null)
            ? "LIVE"
            : (hasCpu || hasGpu)
                ? "PARTIAL"
                : "WMI";
        Color modeColor = modeLabel == "LIVE"
            ? AppleTheme.AccentGreen
            : modeLabel == "PARTIAL"
                ? AppleTheme.AccentBlue
                : AppleTheme.AccentAmber;

        badgeTooltip = modeLabel switch
        {
            "LIVE" => "Hardware CPU & GPU sensors active",
            "PARTIAL" => "Some hardware sensors unavailable (check Admin privileges)",
            _ => "WMI battery only — run as Admin for CPU/GPU sensors"
        };

        float pillX = verX + verSz.Width + 8 * s;
        float rightLimit = (resetBtnVisible ? resetBtnLeft : closeBtnLeft) - 8 * s;
        float maxPillW = rightLimit - pillX;
        float pillH = 18f * s;
        float pillY = headerTop + (headerH - pillH) / 2f;
        return maxPillW > 32 * s
            ? DrawPill(g, s, modeLabel, badgeFont, modeColor, pillX, pillY, maxPillW, pillH)
            : RectangleF.Empty;
    }

    public static void DrawAdminBanner(Graphics g, float s, int width, float y)
    {
        var bannerRect = new RectangleF(14 * s, y, width - 28 * s, 28 * s);
        using var bg = new SolidBrush(AppleTheme.AccentAmberTint);
        using var pen = new Pen(AppleTheme.AccentAmberBorder, 1f);
        using var path = AppleTheme.RoundedRect(bannerRect, 12f * s);
        g.FillPath(bg, path);
        g.DrawPath(pen, path);

        Font font = AppleTheme.GetFont(10.5f, FontStyle.Regular, s);
        TextRenderer.DrawText(
            g,
            "Sensors limited (no Admin)",
            font,
            new Rectangle((int)Math.Round(bannerRect.X + 10 * s), (int)Math.Round(bannerRect.Y), Math.Max(40, (int)Math.Round(bannerRect.Width - 134 * s)), (int)Math.Round(bannerRect.Height)),
            AppleTheme.AccentAmberText,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    public static RectangleF DrawMetricRow(
        Graphics g,
        float s,
        int width,
        float y,
        float h,
        bool hovered,
        Brush mutedBrush,
        string title,
        string subtitle,
        string primaryValue,
        string? pillText,
        Color pillColor,
        MetricHistory? history,
        Color sparkColor,
        string? extraStat,
        out RectangleF wallBarRect,
        out string wallBarTooltip,
        bool signedStats = false,
        double? batteryPercent = null,
        TelemetrySnapshot? wallBreakdown = null,
        double restBase = 0,
        string? statsOverride = null)
    {
        wallBarRect = RectangleF.Empty;
        wallBarTooltip = "";

        float cardX = 14 * s;
        float cardW = width - cardX * 2;
        var cardRect = new RectangleF(cardX, y, cardW, h);

        using (var cardPath = AppleTheme.RoundedRect(cardRect, 12f * s))
        using (var cardBrush = new SolidBrush(hovered ? AppleTheme.BgCardHover : AppleTheme.BgCard))
        using (var cardPen = new Pen(hovered ? AppleTheme.BorderCardHover : AppleTheme.BorderSubtle, 1f))
        {
            g.FillPath(cardBrush, cardPath);
            g.DrawPath(cardPen, cardPath);
        }

        if (hovered)
        {
            using var specPen = new Pen(AppleTheme.BorderSpecular, 1f);
            g.DrawLine(specPen, cardRect.X + 12f * s, cardRect.Y + 1f, cardRect.Right - 12f * s, cardRect.Y + 1f);
        }

        float padX = cardX + 12 * s;
        float rightEdge = cardRect.Right - 12 * s;

        Font titleFont = AppleTheme.GetFont(12.5f, FontStyle.Bold, s);
        Font subFont = AppleTheme.GetFont(10.2f, FontStyle.Regular, s);
        Font valFont = AppleTheme.GetFont(14.5f, FontStyle.Bold, s);
        Font pillFont = AppleTheme.GetFont(10.2f, FontStyle.Bold, s);
        Font statFont = AppleTheme.GetFont(9.8f, FontStyle.Regular, s);

        int row1Y = (int)Math.Round(y + 6 * s);
        int row1H = (int)Math.Round(20 * s);
        float pillH = 19f * s;
        int valW = TextRenderer.MeasureText(g, primaryValue, valFont, Size.Empty, TextFormatFlags.NoPadding).Width;

        if (!string.IsNullOrEmpty(pillText))
        {
            Size pillSz = TextRenderer.MeasureText(g, pillText, pillFont, Size.Empty, TextFormatFlags.NoPadding);
            float pillW = pillSz.Width + 12 * s;
            float pillX = rightEdge - pillW;
            DrawPill(g, s, pillText, pillFont, pillColor, pillX, y + 6.5f * s, pillW + 2, pillH);

            int valRight = (int)Math.Round(pillX - 6 * s);
            int titleW = Math.Max(20, valRight - valW - (int)Math.Round(8 * s) - (int)Math.Round(padX));
            TextRenderer.DrawText(g, primaryValue, valFont, new Rectangle((int)Math.Round(padX), row1Y, Math.Max(20, valRight - (int)Math.Round(padX)), row1H),
                AppleTheme.TextPrimary, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, title, titleFont, new Rectangle((int)Math.Round(padX), row1Y, titleW, row1H),
                AppleTheme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
        else
        {
            var r1 = new Rectangle((int)Math.Round(padX), row1Y, Math.Max(20, (int)Math.Round(rightEdge - padX)), row1H);
            int titleW = Math.Max(20, r1.Width - valW - (int)Math.Round(8 * s));
            TextRenderer.DrawText(g, primaryValue, valFont, r1, AppleTheme.TextPrimary,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, title, titleFont, new Rectangle(r1.X, r1.Y, titleW, r1.Height),
                AppleTheme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }

        var subRect = new Rectangle((int)Math.Round(padX), (int)Math.Round(y + 26 * s), Math.Max(20, (int)Math.Round(rightEdge - padX)), (int)Math.Round(15 * s));
        TextRenderer.DrawText(g, subtitle, subFont, subRect, AppleTheme.TextMuted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        bool hasBar = batteryPercent.HasValue || wallBreakdown is not null;
        if (batteryPercent.HasValue)
        {
            DrawBatteryBar(g, s, padX, y + 42 * s, rightEdge - padX, batteryPercent.Value, pillColor);
        }
        else if (wallBreakdown is not null)
        {
            wallBarRect = new RectangleF(padX, y + 42 * s, rightEdge - padX, 16 * s);
            wallBarTooltip = DrawWallShareBar(g, s, padX, y + 42 * s, rightEdge - padX, wallBreakdown, restBase, mutedBrush);
        }

        string statText = statsOverride ?? FormatHistoryStats(history, signedStats);
        if (!string.IsNullOrEmpty(extraStat))
            statText = $"{statText} · {extraStat}";

        float rowWidth = rightEdge - padX;
        float statTextW = TextRenderer.MeasureText(g, statText, statFont, Size.Empty, TextFormatFlags.NoPadding).Width + 4f * s;
        float sparkW = ComputeSparklineWidth(rowWidth, statTextW, s);
        float sparkH = hasBar ? 17 * s : 24 * s;
        float sparkY = y + h - sparkH - 6 * s;

        var sparkRect = new RectangleF(padX, sparkY, sparkW, sparkH);
        DrawSparkline(g, sparkRect, history, sparkColor, signedStats);

        var statRect = new Rectangle((int)Math.Round(sparkRect.Right + 10 * s), (int)Math.Round(sparkY), Math.Max(20, (int)Math.Round(rightEdge - (sparkRect.Right + 10 * s))), (int)Math.Round(sparkH));
        TextRenderer.DrawText(g, statText, statFont, statRect, AppleTheme.TextMuted,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        return cardRect;
    }

    internal static float ComputeSparklineWidth(float rowWidth, float statTextWidth, float scale)
    {
        float gap = 14f * scale;
        float minW = 72f * scale;
        float maxW = rowWidth * 0.64f;
        float available = rowWidth - statTextWidth - gap;
        float clamped = Math.Clamp(available, minW, Math.Max(minW, maxW));
        float step = 12f * scale;
        float snapped = (float)Math.Floor(clamped / step) * step;
        return Math.Max(minW, snapped);
    }

    private static void DrawBatteryBar(Graphics g, float s, float x, float y, float w, double percent, Color fillColor)
    {
        float h = 4f * s;
        var bg = new RectangleF(x, y, w, h);
        using var bgBrush = new SolidBrush(Color.FromArgb(30, 36, 48));
        using var bgPath = AppleTheme.RoundedRect(bg, h / 2f);
        g.FillPath(bgBrush, bgPath);

        float fillW = Math.Max(h, (float)(Math.Clamp(percent, 0, 100) / 100.0 * w));
        var fg = new RectangleF(x, y, fillW, h);
        using var fgBrush = new SolidBrush(fillColor);
        using var fgPath = AppleTheme.RoundedRect(fg, h / 2f);
        g.FillPath(fgBrush, fgPath);
    }

    private static string DrawWallShareBar(Graphics g, float s, float x, float y, float w, TelemetrySnapshot snap, double restBase, Brush mutedBrush)
    {
        double cpu = Math.Max(0, snap.CpuPowerW ?? 0);
        double dgpu = Math.Max(0, snap.DgpuPowerW ?? 0);
        double chg = snap.BatteryPowerW is > 0 ? snap.BatteryPowerW.Value : 0;
        double total = cpu + dgpu + restBase + chg;
        if (total <= 0.1) return "";

        float h = 4f * s;
        var bg = new RectangleF(x, y, w, h);
        using var bgBrush = new SolidBrush(Color.FromArgb(30, 36, 48));
        using var bgPath = AppleTheme.RoundedRect(bg, h / 2f);
        g.FillPath(bgBrush, bgPath);

        float cx = x;
        var legend = new List<(string Label, Color Color)>();
        var tipParts = new List<string>();

        void DrawSegment(double val, Color c, string name)
        {
            if (val <= 0.05) return;
            float sw = (float)(val / total * w);
            using var b = new SolidBrush(c);
            g.FillRectangle(b, cx, y, sw, h);
            cx += sw;
            legend.Add((name, c));
            tipParts.Add(string.Create(CultureInfo.InvariantCulture, $"{name} {val:F1}W"));
        }

        DrawSegment(cpu, AppleTheme.AccentBlue, "CPU");
        DrawSegment(dgpu, AppleTheme.AccentPurple, "dGPU");
        DrawSegment(restBase, AppleTheme.TextTertiary, "Base");
        DrawSegment(chg, AppleTheme.AccentGreen, "Chg");

        Font legFont = AppleTheme.GetFont(8.5f, FontStyle.Regular, s);
        float lx = x;
        float ly = y + h + 2 * s;
        foreach (var (label, col) in legend)
        {
            using var dotBrush = new SolidBrush(col);
            g.FillRectangle(dotBrush, lx, ly + 3 * s, 5 * s, 5 * s);
            lx += 7 * s;
            g.DrawString(label, legFont, mutedBrush, lx, ly);
            lx += g.MeasureString(label, legFont).Width + 6 * s;
        }

        return string.Join(" · ", tipParts);
    }

    private static void DrawSparkline(Graphics g, RectangleF area, MetricHistory? history, Color color, bool zeroCenter)
    {
        using var bgBrush = new SolidBrush(AppleTheme.BgInput);
        using var bgPen = new Pen(AppleTheme.BorderSubtle, 1f);
        using var bgPath = AppleTheme.RoundedRect(area, 6f);
        g.FillPath(bgBrush, bgPath);

        using var midPen = new Pen(Color.FromArgb(34, 148, 163, 184), 1f) { DashStyle = DashStyle.Dot };
        float midY = area.Y + area.Height / 2f;
        g.DrawLine(midPen, area.X + 2, midY, area.Right - 2, midY);

        if (history is not null && history.Points.Count >= 2)
        {
            var pts = history.Points;
            double min = pts.Min(p => p.Value);
            double max = pts.Max(p => p.Value);
            if (zeroCenter)
            {
                double absMax = Math.Max(1.0, Math.Max(Math.Abs(min), Math.Abs(max)));
                min = -absMax;
                max = absMax;
            }
            double span = Math.Max(1.0, max - min);

            DateTime end = pts[^1].Time;
            DateTime start = end - TimeSpan.FromSeconds(60);

            var poly = new PointF[pts.Count];
            for (int i = 0; i < pts.Count; i++)
            {
                double tNorm = Math.Clamp((pts[i].Time - start).TotalSeconds / 60.0, 0.0, 1.0);
                double vNorm = Math.Clamp((pts[i].Value - min) / span, 0.0, 1.0);
                float px = area.X + 1f + (float)(tNorm * (area.Width - 2f));
                float py = area.Bottom - 2f - (float)(vNorm * (area.Height - 4f));
                poly[i] = new PointF(px, py);
            }

            using var fillPath = new GraphicsPath();
            fillPath.AddCurve(poly, 0.25f);
            fillPath.AddLine(poly[^1].X, area.Bottom, poly[0].X, area.Bottom);
            fillPath.CloseFigure();

            using var gradBrush = new LinearGradientBrush(
                area,
                Color.FromArgb(70, color),
                Color.FromArgb(6, color),
                LinearGradientMode.Vertical);
            using var pen = new Pen(color, 1.5f);

            GraphicsState state = g.Save();
            g.SetClip(bgPath);
            g.FillPath(gradBrush, fillPath);
            g.DrawCurve(pen, poly, 0.25f);
            g.Restore(state);
        }

        g.DrawPath(bgPen, bgPath);
    }

    public static void DrawFooter(Graphics g, float s, int width, int height, Pen dividerPen, AppSettings settings, bool autostartEnabled)
    {
        int footerTop = height - (int)Math.Round(28 * s);
        int footerH = height - footerTop;
        int margin = (int)Math.Round(14 * s);
        g.DrawLine(dividerPen, margin, footerTop, width - margin, footerTop);

        Font footerFont = AppleTheme.GetFont(9.8f, FontStyle.Regular, s);
        string unit = settings.UseFahrenheit ? "°F" : "°C";
        string smooth = settings.SmoothingEnabled ? "EMA" : "Raw";
        string left = $"Poll {settings.PollIntervalMs / 1000}s · {smooth} · {unit} · 60s";
        string auto = autostartEnabled ? "Autostart: On" : "Autostart: Off";

        var footerRect = new Rectangle(margin, footerTop, Math.Max(20, width - margin * 2), footerH);
        TextRenderer.DrawText(g, left, footerFont, footerRect, AppleTheme.TextTertiary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, auto, footerFont, footerRect, AppleTheme.TextTertiary,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }

    public static RectangleF DrawPill(Graphics g, float s, string text, Font font, Color color, float x, float y, float maxWidth, float? fixedHeight = null)
    {
        Size sz = TextRenderer.MeasureText(g, text, font, Size.Empty, TextFormatFlags.NoPadding);
        float w = Math.Min(maxWidth, sz.Width + 12 * s);
        float h = fixedHeight ?? sz.Height + 4 * s;
        var rect = new RectangleF(x, y, w, h);
        Color textColor = color == AppleTheme.AccentGreen
            ? AppleTheme.AccentGreenText
            : color == AppleTheme.AccentAmber
                ? AppleTheme.AccentAmberText
                : color == AppleTheme.AccentRed
                    ? AppleTheme.AccentRedText
                    : color == AppleTheme.AccentBlue
                        ? AppleTheme.AccentBlueText
                        : color;
        using var bg = new SolidBrush(Color.FromArgb(38, color));
        using var pen = new Pen(Color.FromArgb(87, color), 1f);
        using var path = AppleTheme.RoundedRect(rect, 8f * s);
        g.FillPath(bg, path);
        g.DrawPath(pen, path);
        TextRenderer.DrawText(
            g,
            text,
            font,
            new Rectangle((int)Math.Round(x), (int)Math.Round(y), Math.Max(4, (int)Math.Round(w)), Math.Max(4, (int)Math.Round(h))),
            textColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        return rect;
    }

    public static string CleanHardwareName(string name) =>
        name.Replace("(R)", "", StringComparison.Ordinal)
            .Replace("(TM)", "", StringComparison.Ordinal)
            .Replace("  ", " ")
            .Trim();

    public static string FormatBattMeta(TelemetrySnapshot s)
    {
        var parts = new List<string>();
        if (s.BatteryVoltageV.HasValue) parts.Add(string.Create(CultureInfo.InvariantCulture, $"{s.BatteryVoltageV.Value:F2}V"));
        string eta = PowerCalculator.FormatEta(s.BatteryEta);
        if (!string.IsNullOrEmpty(eta)) parts.Add($"ETA {eta}");
        return parts.Count > 0 ? string.Join(" · ", parts) : "Active";
    }

    public static string FormatHistoryStats(MetricHistory? h, bool signed = false)
    {
        if (h is null || !h.Min.HasValue || !h.Avg.HasValue || !h.Max.HasValue)
            return "Min -- · Avg -- · Max --";
        string fmt = signed ? "+0.0;-0.0;0.0" : "0.0";
        return string.Create(
            CultureInfo.InvariantCulture,
            $"Min {h.Min.Value.ToString(fmt, CultureInfo.InvariantCulture)} · Avg {h.Avg.Value.ToString(fmt, CultureInfo.InvariantCulture)} · Max {h.Max.Value.ToString(fmt, CultureInfo.InvariantCulture)} W");
    }

    public static string FormatCustomHistoryStats(MetricHistory? h, string sensorType, bool useFahrenheit)
    {
        if (h is null || !h.Min.HasValue || !h.Avg.HasValue || !h.Max.HasValue)
            return "Min -- · Avg -- · Max --";
        string min = PowerCalculator.FormatSensorValue(h.Min, sensorType, useFahrenheit);
        string avg = PowerCalculator.FormatSensorValue(h.Avg, sensorType, useFahrenheit);
        string max = PowerCalculator.FormatSensorValue(h.Max, sensorType, useFahrenheit);
        return $"Min {min} · Avg {avg} · Max {max}";
    }

    public static string FormatTempRange(MetricHistory? h, bool fahrenheit)
    {
        if (h is null || !h.Min.HasValue || !h.Max.HasValue) return "";
        return $"{PowerCalculator.FormatTemp(h.Min, fahrenheit)}–{PowerCalculator.FormatTemp(h.Max, fahrenheit)}";
    }

    public static Color GetTempColor(double? tempC) => tempC switch
    {
        null => AppleTheme.TextTertiary,
        >= 85 => AppleTheme.AccentRed,
        >= 68 => AppleTheme.AccentAmber,
        _ => AppleTheme.AccentGreen
    };

    public static Color GetCustomSensorColor(string sensorType, double? value) => sensorType switch
    {
        "Temperature" => GetTempColor(value),
        "Power" => AppleTheme.AccentBlue,
        "Fan" => AppleTheme.AccentGreen,
        "Clock" => AppleTheme.AccentPurple,
        "Throughput" => AppleTheme.AccentAmber,
        _ => AppleTheme.AccentBlueText
    };
}
