using System.Drawing.Drawing2D;
using System.Globalization;

namespace WattMeter;

internal readonly record struct SparkScrubResult(double Value, double AgeSeconds, int PointIndex);

internal static class TelemetryCardRenderer
{
    public static RectangleF DrawHeader(
        Graphics g,
        float s,
        bool inSensorPicker,
        int backBtnRight,
        int rightActionLeft,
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
        float rightLimit = rightActionLeft - 8 * s;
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
        using var path = AppleTheme.RoundedRect(bannerRect, 12f * s);
        g.FillPath(AppleTheme.GetBrush(AppleTheme.AccentAmberTint), path);
        g.DrawPath(AppleTheme.GetPen(AppleTheme.AccentAmberBorder, 1f), path);

        Font font = AppleTheme.GetFont(10.5f, FontStyle.Regular, s);
        TextRenderer.DrawText(
            g,
            "Sensors limited (no Admin)",
            font,
            new Rectangle((int)Math.Round(bannerRect.X + 10 * s), (int)Math.Round(bannerRect.Y), Math.Max(40, (int)Math.Round(bannerRect.Width - 134 * s)), (int)Math.Round(bannerRect.Height)),
            AppleTheme.AccentAmberText,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    public static RectangleF DrawHeroPowerCard(
        Graphics g,
        float s,
        int width,
        float y,
        float h,
        bool hovered,
        string title,
        string subtitle,
        string primaryValue,
        string? pillText,
        Color pillColor,
        MetricHistory? history,
        Color sparkColor,
        TelemetrySnapshot? wallBreakdown,
        double restBase,
        float? scrubRelX,
        out RectangleF sparkRect,
        out RectangleF wallBarRect,
        out string wallBarTooltip)
    {
        wallBarRect = RectangleF.Empty;
        wallBarTooltip = "";

        float cardX = 14 * s;
        float cardW = width - cardX * 2;
        var cardRect = new RectangleF(cardX, y, cardW, h);

        using (var cardPath = AppleTheme.RoundedRect(cardRect, 14f * s))
        {
            g.FillPath(AppleTheme.GetBrush(hovered ? Color.FromArgb(0x2B, 0x2B, 0x31) : Color.FromArgb(0x26, 0x26, 0x2B)), cardPath);
            g.DrawPath(AppleTheme.GetPen(hovered ? AppleTheme.BorderCardHover : AppleTheme.BorderStrong, 1f), cardPath);
        }

        // Subtle top specular highlight anchors the hero card visually.
        g.DrawLine(AppleTheme.GetPen(Color.FromArgb(46, 255, 255, 255), 1f), cardRect.X + 14f * s, cardRect.Y + 1f, cardRect.Right - 14f * s, cardRect.Y + 1f);

        float padX = cardX + 14 * s;
        float rightEdge = cardRect.Right - 14 * s;

        Font titleFont = AppleTheme.GetFont(11.5f, FontStyle.Bold, s);
        Font subFont = AppleTheme.GetFont(10.0f, FontStyle.Regular, s);
        Font heroValFont = AppleTheme.GetFont(24.0f, FontStyle.Bold, s);
        Font pillFont = AppleTheme.GetFont(9.2f, FontStyle.Bold, s);
        Font statFont = AppleTheme.GetFont(9.8f, FontStyle.Regular, s);

        int valW = MeasureTabularWidth(g, primaryValue, heroValFont);
        var valRect = new Rectangle((int)Math.Round(rightEdge - valW - 2), (int)Math.Round(y + 8 * s), valW + 2, (int)Math.Round(30 * s));
        DrawTabularText(g, primaryValue, heroValFont, valRect, AppleTheme.TextPrimary, alignRight: true);

        Size titleSz = TextRenderer.MeasureText(g, title, titleFont, Size.Empty, TextFormatFlags.NoPadding);
        int titleMaxW = Math.Max(40, valRect.Left - (int)Math.Round(padX) - (int)Math.Round(46 * s));
        TextRenderer.DrawText(
            g,
            title,
            titleFont,
            new Rectangle((int)Math.Round(padX), (int)Math.Round(y + 10 * s), Math.Min(titleSz.Width + 2, titleMaxW), (int)Math.Round(17 * s)),
            AppleTheme.TextSecondary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        if (!string.IsNullOrEmpty(pillText))
        {
            float pillX = padX + Math.Min(titleSz.Width, titleMaxW) + 7 * s;
            float maxPillW = valRect.Left - pillX - 6 * s;
            if (maxPillW > 24 * s)
                DrawPill(g, s, pillText, pillFont, pillColor, pillX, y + 10.5f * s, maxPillW, 16f * s);
        }

        var subRect = new Rectangle((int)Math.Round(padX), (int)Math.Round(y + 28 * s), Math.Max(40, valRect.Left - (int)Math.Round(padX) - (int)Math.Round(8 * s)), (int)Math.Round(14 * s));
        TextRenderer.DrawText(
            g,
            subtitle,
            subFont,
            subRect,
            AppleTheme.TextMuted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        if (wallBreakdown is not null)
        {
            wallBarRect = new RectangleF(padX, y + 48 * s, rightEdge - padX, 20 * s);
            wallBarTooltip = DrawWallShareBar(g, s, padX, y + 48 * s, rightEdge - padX, wallBreakdown, restBase);
        }

        SparkScrubResult? scrub = scrubRelX.HasValue && history is not null && history.Points.Count >= 2
            ? FindNearestSparkPoint(history.Points, scrubRelX.Value)
            : null;

        string statText = scrub.HasValue
            ? FormatScrubText(scrub.Value, false, null, false)
            : FormatHistoryStats(history, signed: false);

        float rowWidth = rightEdge - padX;
        float statTextW = MeasureTabularWidth(g, statText, statFont) + 6f * s;
        float sparkW = ComputeSparklineWidth(rowWidth, statTextW, s);
        float sparkH = 26f * s;
        float sparkY = y + h - sparkH - 9f * s;

        sparkRect = new RectangleF(padX, sparkY, sparkW, sparkH);
        DrawSparkline(g, sparkRect, history, sparkColor, zeroCenter: false, scrub);

        var statRect = new Rectangle((int)Math.Round(sparkRect.Right + 10 * s), (int)Math.Round(sparkY), Math.Max(20, (int)Math.Round(rightEdge - (sparkRect.Right + 10 * s))), (int)Math.Round(sparkH));
        DrawTabularText(g, statText, statFont, statRect, scrub.HasValue ? AppleTheme.TextPrimary : AppleTheme.TextMuted, alignRight: true);

        return cardRect;
    }

    public static RectangleF DrawMetricRow(
        Graphics g,
        float s,
        int width,
        float y,
        float h,
        bool hovered,
        string title,
        string subtitle,
        string primaryValue,
        string? pillText,
        Color pillColor,
        MetricHistory? history,
        Color sparkColor,
        string? extraStat,
        float? scrubRelX,
        out RectangleF sparkRect,
        out RectangleF removeRect,
        bool signedStats = false,
        double? batteryPercent = null,
        string? statsOverride = null,
        string? customSensorType = null,
        bool useFahrenheit = false,
        float removeProgress = 0f,
        bool removeHovered = false)
    {
        removeRect = RectangleF.Empty;

        float cardX = 14 * s;
        float cardW = width - cardX * 2;
        var cardRect = new RectangleF(cardX, y, cardW, h);

        using (var cardPath = AppleTheme.RoundedRect(cardRect, 12f * s))
        {
            g.FillPath(AppleTheme.GetBrush(hovered ? AppleTheme.BgCardHover : AppleTheme.BgCard), cardPath);
            g.DrawPath(AppleTheme.GetPen(hovered ? AppleTheme.BorderCardHover : AppleTheme.BorderSubtle, 1f), cardPath);
        }

        if (hovered)
            g.DrawLine(AppleTheme.GetPen(AppleTheme.BorderSpecular, 1f), cardRect.X + 12f * s, cardRect.Y + 1f, cardRect.Right - 12f * s, cardRect.Y + 1f);

        float padX = cardX + 12 * s;
        float rightEdge = cardRect.Right - 12 * s;

        Font titleFont = AppleTheme.GetFont(12.2f, FontStyle.Bold, s);
        Font subFont = AppleTheme.GetFont(10.0f, FontStyle.Regular, s);
        Font valFont = AppleTheme.GetFont(14.5f, FontStyle.Bold, s);
        Font pillFont = AppleTheme.GetFont(10.0f, FontStyle.Bold, s);
        Font statFont = AppleTheme.GetFont(9.6f, FontStyle.Regular, s);

        int row1Y = (int)Math.Round(y + 6 * s);
        int row1H = (int)Math.Round(20 * s);
        float pillH = 18.5f * s;
        int valW = MeasureTabularWidth(g, primaryValue, valFont);

        if (!string.IsNullOrEmpty(pillText))
        {
            int pillTextW = MeasureTabularWidth(g, pillText, pillFont);
            float pillW = pillTextW + 12 * s;
            float pillX = rightEdge - pillW;
            DrawTabularPill(g, s, pillText, pillFont, pillColor, pillX, y + 6.5f * s, pillW, pillH);

            int valRight = (int)Math.Round(pillX - 6 * s);
            var valRect = new Rectangle(valRight - valW - 2, row1Y, valW + 2, row1H);
            DrawTabularText(g, primaryValue, valFont, valRect, AppleTheme.TextPrimary, alignRight: true);

            int titleW = Math.Max(20, valRect.Left - (int)Math.Round(8 * s) - (int)Math.Round(padX));
            TextRenderer.DrawText(g, title, titleFont, new Rectangle((int)Math.Round(padX), row1Y, titleW, row1H),
                AppleTheme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
        else
        {
            float clampedRemove = Math.Clamp(removeProgress, 0f, 1f);
            float removeShift = 0f;
            if (clampedRemove > 0.001f)
            {
                float chipSz = 18f * s;
                removeShift = (chipSz + 6f * s) * clampedRemove;
                float chipY = row1Y + (row1H - chipSz) * 0.5f;
                removeRect = new RectangleF(rightEdge - chipSz, chipY, chipSz, chipSz);
                float slideInX = (1f - clampedRemove) * 4f * s;
                var drawRect = new RectangleF(removeRect.X + slideInX, removeRect.Y, removeRect.Width, removeRect.Height);

                Color bgCol = Color.FromArgb(
                    (int)Math.Round((removeHovered ? 62 : 255) * clampedRemove),
                    removeHovered ? AppleTheme.AccentRed : AppleTheme.BgElevated);
                Color borderCol = Color.FromArgb(
                    (int)Math.Round(255 * clampedRemove),
                    removeHovered ? AppleTheme.AccentRed : AppleTheme.BorderStrong);
                Color xCol = Color.FromArgb(
                    (int)Math.Round(255 * clampedRemove),
                    removeHovered ? AppleTheme.TextPrimary : AppleTheme.TextSecondary);

                using (var chipPath = AppleTheme.RoundedRect(drawRect, 5f * s))
                using (var chipBrush = new SolidBrush(bgCol))
                using (var chipPen = new Pen(borderCol, 1f))
                {
                    g.FillPath(chipBrush, chipPath);
                    g.DrawPath(chipPen, chipPath);
                }

                float cx = drawRect.X + drawRect.Width * 0.5f;
                float cy = drawRect.Y + drawRect.Height * 0.5f;
                float arm = 3.2f * s;
                using var xPen = new Pen(xCol, Math.Max(1.3f, 1.45f * s))
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                };
                g.DrawLine(xPen, cx - arm, cy - arm, cx + arm, cy + arm);
                g.DrawLine(xPen, cx + arm, cy - arm, cx - arm, cy + arm);
            }

            int valRightEdge = (int)Math.Round(rightEdge - removeShift);
            var r1 = new Rectangle((int)Math.Round(padX), row1Y, Math.Max(20, valRightEdge - (int)Math.Round(padX)), row1H);
            DrawTabularText(g, primaryValue, valFont, r1, AppleTheme.TextPrimary, alignRight: true);
            int titleW = Math.Max(20, r1.Width - valW - (int)Math.Round(8 * s));
            TextRenderer.DrawText(g, title, titleFont, new Rectangle(r1.X, r1.Y, titleW, r1.Height),
                AppleTheme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }

        int subRight = (int)Math.Round(rightEdge);
        var subRect = new Rectangle((int)Math.Round(padX), (int)Math.Round(y + 25 * s), Math.Max(20, subRight - (int)Math.Round(padX)), (int)Math.Round(15 * s));
        TextRenderer.DrawText(g, subtitle, subFont, subRect, AppleTheme.TextMuted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        bool hasBar = batteryPercent.HasValue;
        if (batteryPercent.HasValue)
            DrawBatteryBar(g, s, padX, y + 41 * s, rightEdge - padX, batteryPercent.Value, pillColor);

        SparkScrubResult? scrub = scrubRelX.HasValue && history is not null && history.Points.Count >= 2
            ? FindNearestSparkPoint(history.Points, scrubRelX.Value)
            : null;

        string statText;
        if (scrub.HasValue)
        {
            statText = FormatScrubText(scrub.Value, signedStats, customSensorType, useFahrenheit);
        }
        else
        {
            statText = statsOverride ?? FormatHistoryStats(history, signedStats);
            if (!string.IsNullOrEmpty(extraStat))
                statText = $"{statText} · {extraStat}";
        }

        float rowWidth = rightEdge - padX;
        float statTextW = MeasureTabularWidth(g, statText, statFont) + 6f * s;
        float sparkW = ComputeSparklineWidth(rowWidth, statTextW, s);
        float sparkH = hasBar ? 16 * s : 21 * s;
        float sparkY = y + h - sparkH - 6 * s;

        sparkRect = new RectangleF(padX, sparkY, sparkW, sparkH);
        DrawSparkline(g, sparkRect, history, sparkColor, signedStats, scrub);

        var statRect = new Rectangle((int)Math.Round(sparkRect.Right + 10 * s), (int)Math.Round(sparkY), Math.Max(20, (int)Math.Round(rightEdge - (sparkRect.Right + 10 * s))), (int)Math.Round(sparkH));
        DrawTabularText(g, statText, statFont, statRect, scrub.HasValue ? AppleTheme.TextPrimary : AppleTheme.TextMuted, alignRight: true);

        return cardRect;
    }

    internal static SparkScrubResult? FindNearestSparkPoint(IReadOnlyList<(DateTime Time, double Value)> pts, float relX)
    {
        if (pts.Count == 0) return null;
        float clampedRel = Math.Clamp(relX, 0f, 1f);
        DateTime end = pts[^1].Time;
        DateTime targetTime = end - TimeSpan.FromSeconds((1.0 - clampedRel) * 60.0);

        int bestIdx = 0;
        double bestDiff = double.MaxValue;
        for (int i = 0; i < pts.Count; i++)
        {
            double diff = Math.Abs((pts[i].Time - targetTime).TotalSeconds);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                bestIdx = i;
            }
        }

        double age = Math.Max(0.0, (end - pts[bestIdx].Time).TotalSeconds);
        return new SparkScrubResult(pts[bestIdx].Value, age, bestIdx);
    }

    private static string FormatScrubText(SparkScrubResult scrub, bool signed, string? customSensorType, bool useFahrenheit)
    {
        string valueText = customSensorType is not null
            ? PowerCalculator.FormatSensorValue(scrub.Value, customSensorType, useFahrenheit)
            : PowerCalculator.FormatWatts(scrub.Value, signed: signed);
        string ageText = scrub.AgeSeconds < 1.5 ? "now" : $"{Math.Round(scrub.AgeSeconds):F0}s ago";
        return $"{valueText} · {ageText}";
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
        using var bgPath = AppleTheme.RoundedRect(bg, h / 2f);
        g.FillPath(AppleTheme.GetBrush(Color.FromArgb(30, 36, 48)), bgPath);

        float fillW = Math.Max(h, (float)(Math.Clamp(percent, 0, 100) / 100.0 * w));
        var fg = new RectangleF(x, y, fillW, h);
        using var fgPath = AppleTheme.RoundedRect(fg, h / 2f);
        g.FillPath(AppleTheme.GetBrush(fillColor), fgPath);
    }

    private static string DrawWallShareBar(Graphics g, float s, float x, float y, float w, TelemetrySnapshot snap, double restBase)
    {
        double cpu = Math.Max(0, snap.CpuPowerW ?? 0);
        double dgpu = Math.Max(0, snap.DgpuPowerW ?? 0);
        double chg = snap.BatteryPowerW is > 0 ? snap.BatteryPowerW.Value : 0;
        double total = cpu + dgpu + restBase + chg;
        if (total <= 0.1) return "";

        float h = 5f * s;
        var bg = new RectangleF(x, y, w, h);
        using var bgPath = AppleTheme.RoundedRect(bg, h / 2f);
        g.FillPath(AppleTheme.GetBrush(Color.FromArgb(30, 36, 48)), bgPath);

        var legend = new List<(string Label, Color Color)>(4);
        var tipParts = new List<string>(4);
        var segs = new List<(double Val, Color Col, string Name)>(4);

        if (cpu > 0.05) segs.Add((cpu, AppleTheme.AccentBlue, "CPU"));
        if (dgpu > 0.05) segs.Add((dgpu, AppleTheme.AccentPurple, "dGPU"));
        if (restBase > 0.05) segs.Add((restBase, AppleTheme.TextTertiary, "Base"));
        if (chg > 0.05) segs.Add((chg, AppleTheme.AccentGreen, "Chg"));

        GraphicsState state = g.Save();
        g.SetClip(bgPath);
        float cx = x;
        for (int i = 0; i < segs.Count; i++)
        {
            var (val, col, name) = segs[i];
            float sw = i == segs.Count - 1 ? Math.Max(0f, x + w - cx) : (float)(val / total * w);
            g.FillRectangle(AppleTheme.GetBrush(col), cx, y, sw, h);
            if (i > 0)
                g.DrawLine(AppleTheme.GetPen(Color.FromArgb(0x26, 0x26, 0x2B), Math.Max(1f, s)), cx, y, cx, y + h);
            cx += sw;
            legend.Add((name, col));
            tipParts.Add(string.Create(CultureInfo.InvariantCulture, $"{name} {val:F1}W"));
        }
        g.Restore(state);

        Font legFont = AppleTheme.GetFont(9.0f, FontStyle.Regular, s);
        int lx = (int)Math.Round(x);
        int ly = (int)Math.Round(y + h + 3 * s);
        int legH = Math.Max(10, (int)Math.Round(12 * s));
        float dotDia = 5f * s;
        foreach (var (label, col) in legend)
        {
            g.FillEllipse(AppleTheme.GetBrush(col), lx, ly + (legH - dotDia) / 2f, dotDia, dotDia);
            lx += (int)Math.Round(dotDia + 4 * s);
            int lblW = TextRenderer.MeasureText(g, label, legFont, Size.Empty, TextFormatFlags.NoPadding).Width;
            TextRenderer.DrawText(
                g,
                label,
                legFont,
                new Rectangle(lx, ly, lblW + 2, legH),
                AppleTheme.TextMuted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            lx += lblW + (int)Math.Round(9 * s);
        }

        return string.Join(" · ", tipParts);
    }

    private static void DrawSparkline(Graphics g, RectangleF area, MetricHistory? history, Color color, bool zeroCenter, SparkScrubResult? scrub)
    {
        using var bgPath = AppleTheme.RoundedRect(area, 6f);
        g.FillPath(AppleTheme.GetBrush(AppleTheme.BgInput), bgPath);

        using var midPen = new Pen(Color.FromArgb(30, 148, 163, 184), 1f) { DashStyle = DashStyle.Dot };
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
            float peakY = area.Bottom;
            for (int i = 0; i < pts.Count; i++)
            {
                double tNorm = Math.Clamp((pts[i].Time - start).TotalSeconds / 60.0, 0.0, 1.0);
                double vNorm = Math.Clamp((pts[i].Value - min) / span, 0.0, 1.0);
                float px = area.X + 2f + (float)(tNorm * (area.Width - 4f));
                float py = area.Bottom - 2.5f - (float)(vNorm * (area.Height - 5f));
                poly[i] = new PointF(px, py);
                if (py < peakY) peakY = py;
            }

            GraphicsState state = g.Save();
            g.SetClip(bgPath);

            using var peakPen = new Pen(Color.FromArgb(44, color), 1f) { DashStyle = DashStyle.Dash };
            g.DrawLine(peakPen, area.X + 2f, peakY, area.Right - 2f, peakY);

            using var fillPath = new GraphicsPath();
            fillPath.AddCurve(poly, 0.25f);
            fillPath.AddLine(poly[^1].X, area.Bottom, poly[0].X, area.Bottom);
            fillPath.CloseFigure();

            using var gradBrush = new LinearGradientBrush(
                area,
                Color.FromArgb(72, color),
                Color.FromArgb(6, color),
                LinearGradientMode.Vertical);
            g.FillPath(gradBrush, fillPath);
            g.DrawCurve(AppleTheme.GetPen(color, 1.5f), poly, 0.25f);

            // Live glowing dot on latest reading.
            PointF last = poly[^1];
            g.FillEllipse(AppleTheme.GetBrush(Color.FromArgb(80, color)), last.X - 4f, last.Y - 4f, 8f, 8f);
            g.FillEllipse(AppleTheme.GetBrush(color), last.X - 2.2f, last.Y - 2.2f, 4.4f, 4.4f);
            g.FillEllipse(AppleTheme.GetBrush(Color.White), last.X - 0.9f, last.Y - 0.9f, 1.8f, 1.8f);

            if (scrub.HasValue && scrub.Value.PointIndex >= 0 && scrub.Value.PointIndex < poly.Length)
            {
                PointF sp = poly[scrub.Value.PointIndex];
                g.DrawLine(AppleTheme.GetPen(Color.FromArgb(140, 255, 255, 255), 1f), sp.X, area.Y + 1f, sp.X, area.Bottom - 1f);
                g.FillEllipse(AppleTheme.GetBrush(Color.FromArgb(95, color)), sp.X - 4.5f, sp.Y - 4.5f, 9f, 9f);
                g.FillEllipse(AppleTheme.GetBrush(Color.White), sp.X - 2f, sp.Y - 2f, 4f, 4f);
            }

            g.Restore(state);
        }

        g.DrawPath(AppleTheme.GetPen(AppleTheme.BorderSubtle, 1f), bgPath);
    }

    public static void DrawFooter(Graphics g, float s, int width, int height, AppSettings settings, bool autostartEnabled)
    {
        int footerTop = height - (int)Math.Round(28 * s);
        int footerH = height - footerTop;
        int margin = (int)Math.Round(14 * s);
        g.DrawLine(AppleTheme.GetPen(AppleTheme.DividerRow, 1f), margin, footerTop, width - margin, footerTop);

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
        return DrawPillCore(g, s, text, font, color, x, y, w, h, tabular: false);
    }

    private static RectangleF DrawTabularPill(Graphics g, float s, string text, Font font, Color color, float x, float y, float w, float h) =>
        DrawPillCore(g, s, text, font, color, x, y, w, h, tabular: true);

    private static RectangleF DrawPillCore(Graphics g, float s, string text, Font font, Color color, float x, float y, float w, float h, bool tabular)
    {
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
        using var path = AppleTheme.RoundedRect(rect, 8f * s);
        g.FillPath(AppleTheme.GetBrush(Color.FromArgb(38, color)), path);
        g.DrawPath(AppleTheme.GetPen(Color.FromArgb(87, color), 1f), path);

        var textRect = new Rectangle((int)Math.Round(x), (int)Math.Round(y), Math.Max(4, (int)Math.Round(w)), Math.Max(4, (int)Math.Round(h)));
        if (tabular)
        {
            int tw = MeasureTabularWidth(g, text, font);
            int cx = textRect.X + Math.Max(0, (textRect.Width - tw) / 2);
            DrawTabularText(g, text, font, new Rectangle(cx, textRect.Y, tw + 2, textRect.Height), textColor, alignRight: false);
        }
        else
        {
            TextRenderer.DrawText(
                g,
                text,
                font,
                textRect,
                textColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
        return rect;
    }

    public static int MeasureTabularWidth(Graphics g, string text, Font font)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        int digitW = TextRenderer.MeasureText(g, "0", font, Size.Empty, TextFormatFlags.NoPadding).Width;
        int total = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            total += char.IsAsciiDigit(c)
                ? digitW
                : TextRenderer.MeasureText(g, c.ToString(), font, Size.Empty, TextFormatFlags.NoPadding).Width;
        }
        return total;
    }

    public static void DrawTabularText(Graphics g, string text, Font font, Rectangle bounds, Color color, bool alignRight = false)
    {
        if (string.IsNullOrEmpty(text) || bounds.Width <= 0 || bounds.Height <= 0) return;

        int digitW = TextRenderer.MeasureText(g, "0", font, Size.Empty, TextFormatFlags.NoPadding).Width;
        int totalW = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            totalW += char.IsAsciiDigit(c)
                ? digitW
                : TextRenderer.MeasureText(g, c.ToString(), font, Size.Empty, TextFormatFlags.NoPadding).Width;
        }

        int x = alignRight ? bounds.Right - totalW : bounds.X;
        const TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            string ch = c.ToString();
            int adv = char.IsAsciiDigit(c)
                ? digitW
                : TextRenderer.MeasureText(g, ch, font, Size.Empty, TextFormatFlags.NoPadding).Width;
            TextRenderer.DrawText(g, ch, font, new Rectangle(x, bounds.Y, Math.Max(1, adv), bounds.Height), color, flags);
            x += adv;
        }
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
