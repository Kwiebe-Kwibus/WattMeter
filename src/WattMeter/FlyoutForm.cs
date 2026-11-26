using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;

namespace WattMeter;

public sealed class FlyoutForm : Form
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private TelemetrySnapshot? _snap;
    private AppSettings _settings;
    private Dictionary<string, MetricHistory> _histories = [];
    private readonly Action _onResetStats;
    private readonly Action _onOpenSettings;
    private DateTime _lastDeactivatedUtc = DateTime.MinValue;

    private RectangleF _resetRect;
    private RectangleF _settingsRect;
    private RectangleF _closeRect;

    private static readonly Color BgColor = Color.FromArgb(18, 21, 28);
    private static readonly Color CardColor = Color.FromArgb(26, 31, 42);
    private static readonly Color BorderColor = Color.FromArgb(48, 56, 74);
    private static readonly Color TextPrimary = Color.FromArgb(241, 245, 249);
    private static readonly Color TextMuted = Color.FromArgb(148, 163, 184);

    public static string AppVersion =>
        typeof(FlyoutForm).Assembly.GetName().Version is Version v
            ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}"
            : "0.3.0";

    public FlyoutForm(AppSettings settings, Action onResetStats, Action onOpenSettings)
    {
        _settings = settings;
        _onResetStats = onResetStats;
        _onOpenSettings = onOpenSettings;

        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = BgColor;
        StartPosition = FormStartPosition.Manual;

        float s = ScaleFactor;
        Width = (int)Math.Round(450 * s);
        Height = (int)Math.Round(430 * s);

        Deactivate += (_, _) =>
        {
            _lastDeactivatedUtc = DateTime.UtcNow;
            Hide();
        };
        MouseClick += OnFormMouseClick;
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Hide(); };
    }

    private float ScaleFactor => Math.Max(1.0f, DeviceDpi / 96f);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            int corner = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(Handle, 33, ref corner, sizeof(int));
        }
        catch { }
    }

    public void UpdateData(TelemetrySnapshot snap, AppSettings settings, Dictionary<string, MetricHistory> histories)
    {
        _snap = snap;
        _settings = settings;
        _histories = histories;

        float s = ScaleFactor;
        int cards = 2 + (snap.HasBattery ? 1 : 0)
                      + (snap.IgpuName is not null || snap.IgpuPowerW.HasValue || snap.IgpuTempC.HasValue ? 1 : 0)
                      + (snap.DgpuName is not null || snap.DgpuPowerW.HasValue || snap.DgpuTempC.HasValue ? 1 : 0);

        int targetWidth = (int)Math.Round(450 * s);
        int targetHeight = (int)Math.Round((56 + cards * 92 + 34) * s);
        if (Width != targetWidth || Height != targetHeight)
        {
            Width = targetWidth;
            Height = targetHeight;
            if (Visible) PositionNearTaskbar();
        }

        if (Visible) Invalidate();
    }

    internal static bool ShouldSuppressToggleAfterDeactivate(DateTime lastDeactivatedUtc, DateTime nowUtc) =>
        (nowUtc - lastDeactivatedUtc).TotalMilliseconds < 350;

    public void ToggleNearTaskbar()
    {
        if (Visible)
        {
            Hide();
            return;
        }
        if (ShouldSuppressToggleAfterDeactivate(_lastDeactivatedUtc, DateTime.UtcNow))
            return;

        PositionNearTaskbar();
        Show();
        Activate();
        Invalidate();
    }

    public void ShowNearTaskbar()
    {
        PositionNearTaskbar();
        if (!Visible) Show();
        Activate();
        Invalidate();
    }

    private void PositionNearTaskbar()
    {
        float s = ScaleFactor;
        int margin = (int)Math.Round(12 * s);
        Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        Left = Math.Max(wa.Left + 8, wa.Right - Width - margin);
        Top = Math.Max(wa.Top + 8, wa.Bottom - Height - margin);
    }

    private void OnFormMouseClick(object? sender, MouseEventArgs e)
    {
        if (_closeRect.Contains(e.Location))
        {
            Hide();
        }
        else if (_resetRect.Contains(e.Location))
        {
            _onResetStats();
            Invalidate();
        }
        else if (_settingsRect.Contains(e.Location))
        {
            _onOpenSettings();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = ScaleFactor;
        using var borderPen = new Pen(BorderColor, 1f);
        g.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);

        DrawHeader(g, s);

        if (_snap is null) return;

        float y = 54 * s;
        float cardH = 84 * s;
        float gap = 8 * s;

        // 1. CPU
        DrawMetricCard(
            g, s, y, cardH,
            "CPU",
            _snap.CpuName,
            PowerCalculator.FormatWatts(_snap.CpuPowerW),
            PowerCalculator.FormatTemp(_snap.CpuTempC, _settings.UseFahrenheit),
            GetTempColor(_snap.CpuTempC),
            _histories.GetValueOrDefault("cpuW"),
            Color.FromArgb(56, 189, 248),
            FormatTempRange(_histories.GetValueOrDefault("cpuC"), _settings.UseFahrenheit),
            isWatts: true);
        y += cardH + gap;

        // 2. iGPU
        if (_snap.IgpuName is not null || _snap.IgpuPowerW.HasValue || _snap.IgpuTempC.HasValue)
        {
            DrawMetricCard(
                g, s, y, cardH,
                "iGPU",
                _snap.IgpuName ?? "Integrated GPU",
                PowerCalculator.FormatWatts(_snap.IgpuPowerW),
                PowerCalculator.FormatTemp(_snap.IgpuTempC, _settings.UseFahrenheit),
                GetTempColor(_snap.IgpuTempC),
                _histories.GetValueOrDefault("igpuW"),
                Color.FromArgb(167, 139, 250),
                FormatTempRange(_histories.GetValueOrDefault("igpuC"), _settings.UseFahrenheit),
                isWatts: true);
            y += cardH + gap;
        }

        // 3. dGPU (if applicable)
        if (_snap.DgpuName is not null || _snap.DgpuPowerW.HasValue || _snap.DgpuTempC.HasValue)
        {
            DrawMetricCard(
                g, s, y, cardH,
                "dGPU",
                _snap.DgpuName ?? "Discrete GPU",
                PowerCalculator.FormatWatts(_snap.DgpuPowerW),
                PowerCalculator.FormatTemp(_snap.DgpuTempC, _settings.UseFahrenheit),
                GetTempColor(_snap.DgpuTempC),
                _histories.GetValueOrDefault("dgpuW"),
                Color.FromArgb(244, 114, 182),
                FormatTempRange(_histories.GetValueOrDefault("dgpuC"), _settings.UseFahrenheit),
                isWatts: true);
            y += cardH + gap;
        }

        // 4. Battery (only on laptops / UPS-equipped systems)
        if (_snap.HasBattery)
        {
            string battSub = _snap.IsCharging == true
                ? $"Charging · {FormatBattMeta(_snap)}"
                : _snap.IsDischarging == true
                    ? $"Draining · {FormatBattMeta(_snap)}"
                    : $"Idle · {FormatBattMeta(_snap)}";
            string battVal = PowerCalculator.FormatWatts(_snap.BatteryPowerW, signed: true);
            string battBadge = _snap.BatteryChargePercent.HasValue
                ? $"{_snap.BatteryChargePercent.Value:F0}%"
                : "";
            Color battColor = _snap.IsCharging == true
                ? Color.FromArgb(74, 222, 128)
                : _snap.IsDischarging == true
                    ? Color.FromArgb(96, 165, 250)
                    : TextMuted;

            DrawMetricCard(
                g, s, y, cardH,
                "Battery",
                battSub,
                battVal,
                battBadge,
                battColor,
                _histories.GetValueOrDefault("battAbsW"),
                battColor,
                null,
                isWatts: true);
            y += cardH + gap;
        }

        // 5. Wall Power
        double restBase = _settings.EffectiveRestOfSystemWatts(_snap.HasBattery);
        string wallPrefix = !_snap.HasBattery ? "Desktop · " : "";
        string wallSub = _snap.PowerOnline == false
            ? "Unplugged (Running on battery)"
            : _snap.WallPowerIsEstimated
                ? $"{wallPrefix}Est. @ {_settings.AdapterEfficiency:P0} eff · +{restBase:F0}W base"
                : _snap.HardwareWallPowerW.HasValue
                    ? "Hardware ACPI Power Meter"
                    : "Plugged in";
        string wallVal = _snap.PowerOnline == false
            ? "0.0 W"
            : PowerCalculator.FormatWatts(_snap.WallPowerW, estimated: _snap.WallPowerIsEstimated);
        string wallBadge = _snap.PowerOnline == true || !_snap.HasBattery
            ? "AC"
            : _snap.PowerOnline == false ? "BAT" : "";
        Color wallBadgeColor = _snap.PowerOnline == true || !_snap.HasBattery
            ? Color.FromArgb(250, 204, 21)
            : TextMuted;

        DrawMetricCard(
            g, s, y, cardH,
            "Wall Power",
            wallSub,
            wallVal,
            wallBadge,
            wallBadgeColor,
            _histories.GetValueOrDefault("wallW"),
            Color.FromArgb(250, 204, 21),
            null,
            isWatts: true);

        DrawFooter(g, s);
    }

    private void DrawHeader(Graphics g, float s)
    {
        using var titleFont = new Font("Segoe UI", 10.5f, FontStyle.Bold);
        using var badgeFont = new Font("Segoe UI", 7.2f, FontStyle.Bold);
        using var btnFont = new Font("Segoe UI", 8.0f, FontStyle.Regular);
        using var titleBrush = new SolidBrush(TextPrimary);

        string title = $"WattMeter v{AppVersion}";
        float titleX = 14 * s;
        float titleY = 14 * s;
        g.DrawString(title, titleFont, titleBrush, titleX, titleY);
        SizeF titleSz = g.MeasureString(title, titleFont);

        bool hasCpuSensors = _snap?.CpuPowerW.HasValue == true || _snap?.CpuTempC.HasValue == true;
        bool hasGpuSensors = _snap?.IgpuPowerW.HasValue == true || _snap?.IgpuTempC.HasValue == true || _snap?.DgpuPowerW.HasValue == true || _snap?.DgpuTempC.HasValue == true;
        string modeLabel = (hasCpuSensors && hasGpuSensors) || (hasCpuSensors && _snap?.IgpuName is null && _snap?.DgpuName is null)
            ? "FULL SENSORS"
            : (hasCpuSensors || hasGpuSensors)
                ? "PARTIAL SENSORS"
                : "WMI FALLBACK";
        Color modeColor = modeLabel == "FULL SENSORS"
            ? Color.FromArgb(74, 222, 128)
            : modeLabel == "PARTIAL SENSORS"
                ? Color.FromArgb(96, 165, 250)
                : Color.FromArgb(251, 191, 36);

        float btnH = 24 * s;
        float btnY = 13 * s;
        float btnGap = 5 * s;

        float closeW = Math.Max(24 * s, g.MeasureString("✕", btnFont).Width + 10 * s);
        float settingsW = Math.Max(58 * s, g.MeasureString("Settings", btnFont).Width + 14 * s);
        float resetW = Math.Max(48 * s, g.MeasureString("Reset", btnFont).Width + 14 * s);

        _closeRect = new RectangleF(Width - 12 * s - closeW, btnY, closeW, btnH);
        _settingsRect = new RectangleF(_closeRect.Left - btnGap - settingsW, btnY, settingsW, btnH);
        _resetRect = new RectangleF(_settingsRect.Left - btnGap - resetW, btnY, resetW, btnH);

        float pillX = titleX + titleSz.Width + 6 * s;
        float maxPillW = _resetRect.Left - pillX - 6 * s;
        if (maxPillW > 36 * s)
            DrawPill(g, s, modeLabel, badgeFont, modeColor, pillX, 16 * s, maxPillW);

        DrawTextButton(g, s, _resetRect, "Reset", btnFont);
        DrawTextButton(g, s, _settingsRect, "Settings", btnFont);
        DrawTextButton(g, s, _closeRect, "✕", btnFont);
    }

    private void DrawMetricCard(
        Graphics g,
        float s,
        float y,
        float h,
        string title,
        string subtitle,
        string primaryValue,
        string secondaryBadge,
        Color secondaryColor,
        MetricHistory? history,
        Color sparkColor,
        string? extraStat,
        bool isWatts)
    {
        float margin = 12 * s;
        var rect = new RectangleF(margin, y, Width - margin * 2, h);
        using var cardBrush = new SolidBrush(CardColor);
        using var cardPen = new Pen(BorderColor, 1f);
        using var path = RoundedRect(rect, 8f * s);
        g.FillPath(cardBrush, path);
        g.DrawPath(cardPen, path);

        using var titleFont = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        using var subFont = new Font("Segoe UI", 7.8f, FontStyle.Regular);
        using var valFont = new Font("Segoe UI", 10.0f, FontStyle.Bold);
        using var statFont = new Font("Segoe UI", 7.4f, FontStyle.Regular);

        using var primaryBrush = new SolidBrush(TextPrimary);
        using var mutedBrush = new SolidBrush(TextMuted);
        using var secBrush = new SolidBrush(secondaryColor);

        float padX = 10 * s;
        float rightEdge = rect.Right - padX;

        // Row 1: Title (left) & Primary + Badge (right)
        g.DrawString(title, titleFont, primaryBrush, rect.X + padX, rect.Y + 7 * s);

        using var rightFormat = new StringFormat { Alignment = StringAlignment.Far, FormatFlags = StringFormatFlags.NoWrap };
        if (!string.IsNullOrEmpty(secondaryBadge))
        {
            SizeF secSize = g.MeasureString(secondaryBadge, valFont);
            g.DrawString(secondaryBadge, valFont, secBrush, new PointF(rightEdge, rect.Y + 6 * s), rightFormat);
            g.DrawString(primaryValue, valFont, primaryBrush, new PointF(rightEdge - secSize.Width - 6 * s, rect.Y + 6 * s), rightFormat);
        }
        else
        {
            g.DrawString(primaryValue, valFont, primaryBrush, new PointF(rightEdge, rect.Y + 6 * s), rightFormat);
        }

        // Row 2: Truncated subtitle cleanly above sparkline row
        var subRect = new RectangleF(rect.X + padX, rect.Y + 28 * s, rect.Width - padX * 2, 18 * s);
        using var trimFormat = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(subtitle, subFont, mutedBrush, subRect, trimFormat);

        // Row 3: Bottom-left 60s sparkline + Bottom-right Min/Avg/Max
        float sparkW = 122 * s;
        float sparkH = 22 * s;
        float sparkY = rect.Bottom - sparkH - 8 * s;
        var sparkRect = new RectangleF(rect.X + padX, sparkY, sparkW, sparkH);
        DrawSparkline(g, sparkRect, history, sparkColor);

        string statText = FormatHistoryStats(history, isWatts ? "W" : "");
        if (!string.IsNullOrEmpty(extraStat))
            statText = $"{statText} · {extraStat}";

        var statRect = new RectangleF(sparkRect.Right + 8 * s, sparkY + 3 * s, rightEdge - (sparkRect.Right + 8 * s), 18 * s);
        using var statRightFormat = new StringFormat
        {
            Alignment = StringAlignment.Far,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };
        g.DrawString(statText, statFont, mutedBrush, statRect, statRightFormat);
    }

    private static void DrawSparkline(Graphics g, RectangleF area, MetricHistory? history, Color color)
    {
        using var bgBrush = new SolidBrush(Color.FromArgb(20, 24, 34));
        g.FillRectangle(bgBrush, area);

        if (history is null || history.Points.Count < 2)
        {
            using var linePen = new Pen(Color.FromArgb(60, color), 1f);
            float mid = area.Y + area.Height / 2f;
            g.DrawLine(linePen, area.X, mid, area.Right, mid);
            return;
        }

        var pts = history.Points;
        double min = pts.Min(p => p.Value);
        double max = pts.Max(p => p.Value);
        double span = Math.Max(1.0, max - min);

        DateTime end = pts[^1].Time;
        DateTime start = end - TimeSpan.FromSeconds(60);

        var poly = new PointF[pts.Count];
        for (int i = 0; i < pts.Count; i++)
        {
            double tNorm = Math.Clamp((pts[i].Time - start).TotalSeconds / 60.0, 0.0, 1.0);
            double vNorm = Math.Clamp((pts[i].Value - min) / span, 0.0, 1.0);
            float x = area.X + (float)(tNorm * area.Width);
            float y = area.Bottom - 2f - (float)(vNorm * (area.Height - 4f));
            poly[i] = new PointF(x, y);
        }

        using var fillPath = new GraphicsPath();
        fillPath.AddLines(poly);
        fillPath.AddLine(poly[^1].X, area.Bottom, poly[0].X, area.Bottom);
        fillPath.CloseFigure();

        using var fillBrush = new SolidBrush(Color.FromArgb(45, color));
        g.FillPath(fillBrush, fillPath);

        using var pen = new Pen(color, 1.5f);
        g.DrawLines(pen, poly);
    }

    private void DrawFooter(Graphics g, float s)
    {
        using var footerFont = new Font("Segoe UI", 7.8f);
        using var mutedBrush = new SolidBrush(TextMuted);
        string unit = _settings.UseFahrenheit ? "°F" : "°C";
        string smooth = _settings.SmoothingEnabled ? "EMA On" : "Raw";
        string info = $"Poll: {_settings.PollIntervalMs / 1000}s · {smooth} · {unit} · 60s window";
        g.DrawString(info, footerFont, mutedBrush, 14 * s, Height - 25 * s);
    }

    private static string FormatBattMeta(TelemetrySnapshot s)
    {
        var parts = new List<string>();
        if (s.BatteryVoltageV.HasValue) parts.Add(string.Create(CultureInfo.InvariantCulture, $"{s.BatteryVoltageV.Value:F2}V"));
        string eta = PowerCalculator.FormatEta(s.BatteryEta);
        if (!string.IsNullOrEmpty(eta)) parts.Add($"ETA {eta}");
        return parts.Count > 0 ? string.Join(" · ", parts) : "Active";
    }

    private static string FormatHistoryStats(MetricHistory? h, string unit)
    {
        if (h is null || !h.Min.HasValue || !h.Avg.HasValue || !h.Max.HasValue)
            return "Min -- · Avg -- · Max --";
        return string.Create(CultureInfo.InvariantCulture, $"Min {h.Min.Value:F1}{unit} · Avg {h.Avg.Value:F1}{unit} · Max {h.Max.Value:F1}{unit}");
    }

    private static string FormatTempRange(MetricHistory? h, bool fahrenheit)
    {
        if (h is null || !h.Min.HasValue || !h.Max.HasValue) return "";
        return $"{PowerCalculator.FormatTemp(h.Min, fahrenheit)}–{PowerCalculator.FormatTemp(h.Max, fahrenheit)}";
    }

    private static Color GetTempColor(double? tempC) => tempC switch
    {
        null => TextMuted,
        >= 85 => Color.FromArgb(248, 113, 113),
        >= 68 => Color.FromArgb(251, 191, 36),
        _ => Color.FromArgb(74, 222, 128)
    };

    private static void DrawPill(Graphics g, float s, string text, Font font, Color color, float x, float y, float maxWidth)
    {
        SizeF sz = g.MeasureString(text, font);
        float w = Math.Min(maxWidth, sz.Width + 10 * s);
        var rect = new RectangleF(x, y, w, sz.Height + 3 * s);
        using var bg = new SolidBrush(Color.FromArgb(35, color));
        using var pen = new Pen(Color.FromArgb(140, color), 1f);
        using var brush = new SolidBrush(color);
        using var path = RoundedRect(rect, 5f * s);
        using var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        g.FillPath(bg, path);
        g.DrawPath(pen, path);
        g.DrawString(text, font, brush, new RectangleF(x + 5 * s, y + 1.5f * s, Math.Max(1f, w - 10 * s), sz.Height), sf);
    }

    private static void DrawTextButton(Graphics g, float s, RectangleF rect, string label, Font font)
    {
        using var bg = new SolidBrush(Color.FromArgb(32, 38, 52));
        using var pen = new Pen(BorderColor, 1f);
        using var brush = new SolidBrush(TextPrimary);
        using var path = RoundedRect(rect, 4f * s);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        g.FillPath(bg, path);
        g.DrawPath(pen, path);
        g.DrawString(label, font, brush, rect, sf);
    }

    private static GraphicsPath RoundedRect(RectangleF rect, float radius)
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
}
