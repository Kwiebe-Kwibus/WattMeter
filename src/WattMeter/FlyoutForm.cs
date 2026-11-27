using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;

namespace WattMeter;

public sealed class FlyoutForm : Form
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(Point pt, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    private enum HeaderButton { None, Reset, Settings, Close }

    private TelemetrySnapshot? _snap;
    private AppSettings _settings;
    private Dictionary<string, MetricHistory> _histories = [];
    private readonly Action _onResetStats;
    private readonly Action _onOpenSettings;
    private DateTime _lastDeactivatedUtc = DateTime.MinValue;
    private bool _autostartCached;

    private RectangleF _resetRect;
    private RectangleF _settingsRect;
    private RectangleF _closeRect;
    private HeaderButton _hoveredBtn = HeaderButton.None;

    private static readonly Color BgColor = Color.FromArgb(15, 18, 24);
    private static readonly Color CardColor = Color.FromArgb(23, 28, 38);
    private static readonly Color BorderColor = Color.FromArgb(39, 47, 64);
    private static readonly Color TextPrimary = Color.FromArgb(241, 245, 249);
    private static readonly Color TextMuted = Color.FromArgb(148, 163, 184);

    public static string AppVersion =>
        typeof(FlyoutForm).Assembly.GetName().Version is Version v
            ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}"
            : "0.6.0";

    public FlyoutForm(AppSettings settings, Action onResetStats, Action onOpenSettings)
    {
        _settings = settings;
        _onResetStats = onResetStats;
        _onOpenSettings = onOpenSettings;
        _autostartCached = StartupManager.IsSilentAutostartEnabled();

        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = BgColor;
        StartPosition = FormStartPosition.Manual;

        float s = ScaleFactor;
        Width = (int)Math.Round(396 * s);
        Height = (int)Math.Round(400 * s);

        DpiChanged += (_, _) =>
        {
            ApplyScaledSize();
            Invalidate();
        };
        Deactivate += (_, _) =>
        {
            _lastDeactivatedUtc = DateTime.UtcNow;
            _hoveredBtn = HeaderButton.None;
            Hide();
        };
        MouseClick += OnFormMouseClick;
        MouseMove += OnFormMouseMove;
        MouseLeave += (_, _) => SetHovered(HeaderButton.None);
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Hide(); };
    }

    private float ScaleFactor => Math.Max(1.0f, DeviceDpi / 96f);

    private static float GetCursorMonitorScaleFactor()
    {
        try
        {
            IntPtr mon = MonitorFromPoint(Cursor.Position, 2 /* MONITOR_DEFAULTTONEAREST */);
            if (mon != IntPtr.Zero && GetDpiForMonitor(mon, 0 /* MDT_EFFECTIVE_DPI */, out uint dpiX, out _) == 0 && dpiX >= 96)
                return dpiX / 96f;
        }
        catch { }
        return 1.0f;
    }

    private static Font PxFont(float basePx, FontStyle style, float s) =>
        new("Segoe UI", basePx * s, style, GraphicsUnit.Pixel);

    private int GetCardCount() =>
        _snap is null
            ? 3
            : 2 + (_snap.HasBattery ? 1 : 0)
                + (_snap.IgpuName is not null || _snap.IgpuPowerW.HasValue || _snap.IgpuTempC.HasValue ? 1 : 0)
                + (_snap.DgpuName is not null || _snap.DgpuPowerW.HasValue || _snap.DgpuTempC.HasValue ? 1 : 0);

    private void ApplyScaledSize(float? explicitScale = null)
    {
        float s = explicitScale ?? ScaleFactor;
        int cards = GetCardCount();
        int targetWidth = (int)Math.Round(396 * s);
        int targetHeight = (int)Math.Round((52 + cards * 86 + 28) * s);
        if (Width != targetWidth || Height != targetHeight)
        {
            Width = targetWidth;
            Height = targetHeight;
        }
    }

    public void RefreshAutostartStatus()
    {
        _autostartCached = StartupManager.IsSilentAutostartEnabled();
        if (Visible) Invalidate();
    }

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

        int prevW = Width;
        int prevH = Height;
        ApplyScaledSize();
        if ((Width != prevW || Height != prevH) && Visible)
            PositionNearTaskbar();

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

        ShowNearTaskbar();
    }

    public void ShowNearTaskbar()
    {
        _autostartCached = StartupManager.IsSilentAutostartEnabled();
        float targetScale = GetCursorMonitorScaleFactor();
        ApplyScaledSize(targetScale);
        PositionNearTaskbar(targetScale);
        if (!Visible) Show();
        ApplyScaledSize();
        PositionNearTaskbar();
        Activate();
        Invalidate();
    }

    private void PositionNearTaskbar(float? explicitScale = null)
    {
        float s = explicitScale ?? ScaleFactor;
        int margin = (int)Math.Round(12 * s);
        Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        Left = Math.Max(wa.Left + 8, wa.Right - Width - margin);
        Top = Math.Max(wa.Top + 8, wa.Bottom - Height - margin);
    }

    private void OnFormMouseMove(object? sender, MouseEventArgs e)
    {
        HeaderButton hit = _closeRect.Contains(e.Location) ? HeaderButton.Close
            : _settingsRect.Contains(e.Location) ? HeaderButton.Settings
            : _resetRect.Contains(e.Location) ? HeaderButton.Reset
            : HeaderButton.None;
        SetHovered(hit);
    }

    private void SetHovered(HeaderButton btn)
    {
        if (_hoveredBtn == btn) return;
        _hoveredBtn = btn;
        Cursor = btn == HeaderButton.None ? Cursors.Default : Cursors.Hand;
        Invalidate(new Rectangle(0, 0, Width, (int)Math.Ceiling(56 * ScaleFactor)));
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

        float y = 50 * s;
        float cardH = 78 * s;
        float gap = 8 * s;

        // 1. CPU
        Color cpuAccent = Color.FromArgb(56, 189, 248);
        DrawMetricCard(
            g, s, y, cardH,
            cpuAccent,
            "CPU",
            CleanHardwareName(_snap.CpuName),
            PowerCalculator.FormatWatts(_snap.CpuPowerW),
            _snap.CpuTempC.HasValue ? PowerCalculator.FormatTemp(_snap.CpuTempC, _settings.UseFahrenheit) : null,
            GetTempColor(_snap.CpuTempC),
            _histories.GetValueOrDefault("cpuW"),
            FormatTempRange(_histories.GetValueOrDefault("cpuC"), _settings.UseFahrenheit));
        y += cardH + gap;

        // 2. iGPU
        if (_snap.IgpuName is not null || _snap.IgpuPowerW.HasValue || _snap.IgpuTempC.HasValue)
        {
            Color igpuAccent = Color.FromArgb(167, 139, 250);
            DrawMetricCard(
                g, s, y, cardH,
                igpuAccent,
                "iGPU",
                CleanHardwareName(_snap.IgpuName ?? "Integrated GPU"),
                PowerCalculator.FormatWatts(_snap.IgpuPowerW),
                _snap.IgpuTempC.HasValue ? PowerCalculator.FormatTemp(_snap.IgpuTempC, _settings.UseFahrenheit) : null,
                GetTempColor(_snap.IgpuTempC),
                _histories.GetValueOrDefault("igpuW"),
                FormatTempRange(_histories.GetValueOrDefault("igpuC"), _settings.UseFahrenheit));
            y += cardH + gap;
        }

        // 3. dGPU (if applicable)
        if (_snap.DgpuName is not null || _snap.DgpuPowerW.HasValue || _snap.DgpuTempC.HasValue)
        {
            Color dgpuAccent = Color.FromArgb(244, 114, 182);
            DrawMetricCard(
                g, s, y, cardH,
                dgpuAccent,
                "dGPU",
                CleanHardwareName(_snap.DgpuName ?? "Discrete GPU"),
                PowerCalculator.FormatWatts(_snap.DgpuPowerW),
                _snap.DgpuTempC.HasValue ? PowerCalculator.FormatTemp(_snap.DgpuTempC, _settings.UseFahrenheit) : null,
                GetTempColor(_snap.DgpuTempC),
                _histories.GetValueOrDefault("dgpuW"),
                FormatTempRange(_histories.GetValueOrDefault("dgpuC"), _settings.UseFahrenheit));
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
            string? battBadge = _snap.BatteryChargePercent.HasValue
                ? $"{_snap.BatteryChargePercent.Value:F0}%"
                : null;
            Color battColor = _snap.IsCharging == true
                ? Color.FromArgb(74, 222, 128)
                : _snap.IsDischarging == true
                    ? Color.FromArgb(96, 165, 250)
                    : Color.FromArgb(148, 163, 184);

            DrawMetricCard(
                g, s, y, cardH,
                battColor,
                "Battery",
                battSub,
                battVal,
                battBadge,
                battColor,
                _histories.GetValueOrDefault("battAbsW"),
                null,
                batteryPercent: _snap.BatteryChargePercent);
            y += cardH + gap;
        }

        // 5. Wall Power
        double restBase = _settings.EffectiveRestOfSystemWatts(_snap.HasBattery);
        string wallPrefix = !_snap.HasBattery ? "Desktop · " : "";
        string wallSub = _snap.PowerOnline == false
            ? "Unplugged (Running on battery)"
            : _snap.WallPowerIsEstimated
                ? string.Create(CultureInfo.InvariantCulture, $"{wallPrefix}Est. {_settings.AdapterEfficiency * 100:F0}% eff · +{restBase:F0}W base")
                : _snap.HardwareWallPowerW.HasValue
                    ? "Hardware ACPI Power Meter"
                    : "Plugged in";
        string wallVal = _snap.PowerOnline == false
            ? "0.0 W"
            : PowerCalculator.FormatWatts(_snap.WallPowerW, estimated: _snap.WallPowerIsEstimated);
        string? wallBadge = _snap.PowerOnline == true || !_snap.HasBattery
            ? "AC"
            : _snap.PowerOnline == false ? "BAT" : null;
        Color wallColor = _snap.PowerOnline == true || !_snap.HasBattery
            ? Color.FromArgb(250, 204, 21)
            : TextMuted;

        DrawMetricCard(
            g, s, y, cardH,
            wallColor,
            "Wall Power",
            wallSub,
            wallVal,
            wallBadge,
            wallColor,
            _histories.GetValueOrDefault("wallW"),
            null,
            wallBreakdown: _snap.PowerOnline != false ? _snap : null,
            restBase: restBase);

        DrawFooter(g, s);
    }

    private void DrawHeader(Graphics g, float s)
    {
        using var titleFont = PxFont(14f, FontStyle.Bold, s);
        using var verFont = PxFont(10.5f, FontStyle.Regular, s);
        using var badgeFont = PxFont(9.5f, FontStyle.Bold, s);
        using var btnFont = PxFont(10.5f, FontStyle.Regular, s);
        using var titleBrush = new SolidBrush(TextPrimary);
        using var verBrush = new SolidBrush(TextMuted);

        float titleX = 14 * s;
        float titleY = 13 * s;
        g.DrawString("WattMeter", titleFont, titleBrush, titleX, titleY);
        SizeF titleSz = g.MeasureString("WattMeter", titleFont);

        string ver = $"v{AppVersion}";
        float verX = titleX + titleSz.Width + 2 * s;
        g.DrawString(ver, verFont, verBrush, verX, titleY + 3 * s);
        SizeF verSz = g.MeasureString(ver, verFont);

        bool hasCpuSensors = _snap?.CpuPowerW.HasValue == true || _snap?.CpuTempC.HasValue == true;
        bool hasGpuSensors = _snap?.IgpuPowerW.HasValue == true || _snap?.IgpuTempC.HasValue == true || _snap?.DgpuPowerW.HasValue == true || _snap?.DgpuTempC.HasValue == true;
        string modeLabel = (hasCpuSensors && hasGpuSensors) || (hasCpuSensors && _snap?.IgpuName is null && _snap?.DgpuName is null)
            ? "FULL"
            : (hasCpuSensors || hasGpuSensors)
                ? "PARTIAL"
                : "WMI";
        Color modeColor = modeLabel == "FULL"
            ? Color.FromArgb(74, 222, 128)
            : modeLabel == "PARTIAL"
                ? Color.FromArgb(96, 165, 250)
                : Color.FromArgb(251, 191, 36);

        float btnH = 24 * s;
        float btnY = 12 * s;
        float btnGap = 5 * s;

        float closeW = Math.Max(24 * s, g.MeasureString("✕", btnFont).Width + 10 * s);
        float settingsW = Math.Max(58 * s, g.MeasureString("Settings", btnFont).Width + 14 * s);
        float resetW = Math.Max(48 * s, g.MeasureString("Reset", btnFont).Width + 14 * s);

        _closeRect = new RectangleF(Width - 12 * s - closeW, btnY, closeW, btnH);
        _settingsRect = new RectangleF(_closeRect.Left - btnGap - settingsW, btnY, settingsW, btnH);
        _resetRect = new RectangleF(_settingsRect.Left - btnGap - resetW, btnY, resetW, btnH);

        float pillX = verX + verSz.Width + 6 * s;
        float maxPillW = _resetRect.Left - pillX - 8 * s;
        if (maxPillW > 32 * s)
            DrawPill(g, s, modeLabel, badgeFont, modeColor, pillX, 15 * s, maxPillW);

        DrawTextButton(g, s, _resetRect, "Reset", btnFont, _hoveredBtn == HeaderButton.Reset);
        DrawTextButton(g, s, _settingsRect, "Settings", btnFont, _hoveredBtn == HeaderButton.Settings);
        DrawTextButton(g, s, _closeRect, "✕", btnFont, _hoveredBtn == HeaderButton.Close);
    }

    private void DrawMetricCard(
        Graphics g,
        float s,
        float y,
        float h,
        Color accent,
        string title,
        string subtitle,
        string primaryValue,
        string? pillText,
        Color pillColor,
        MetricHistory? history,
        string? extraStat,
        double? batteryPercent = null,
        TelemetrySnapshot? wallBreakdown = null,
        double restBase = 0)
    {
        float margin = 12 * s;
        var rect = new RectangleF(margin, y, Width - margin * 2, h);
        using var cardBrush = new SolidBrush(CardColor);
        using var cardPen = new Pen(BorderColor, 1f);
        using var path = RoundedRect(rect, 8f * s);
        g.FillPath(cardBrush, path);
        g.DrawPath(cardPen, path);

        // Left 3px colored accent bar clipped cleanly inside card
        var barRect = new RectangleF(rect.X + 1.5f, rect.Y + 8 * s, 3f * s, rect.Height - 16 * s);
        using var barBrush = new SolidBrush(accent);
        using var barPath = RoundedRect(barRect, 1.5f * s);
        g.FillPath(barBrush, barPath);

        using var titleFont = PxFont(12.5f, FontStyle.Bold, s);
        using var subFont = PxFont(10.5f, FontStyle.Regular, s);
        using var valFont = PxFont(14f, FontStyle.Bold, s);
        using var pillFont = PxFont(10.5f, FontStyle.Bold, s);
        using var statFont = PxFont(10f, FontStyle.Regular, s);

        using var primaryBrush = new SolidBrush(TextPrimary);
        using var mutedBrush = new SolidBrush(TextMuted);

        float padX = 12 * s;
        float rightEdge = rect.Right - 10 * s;

        // Row 1: Title + Right Value + Tinted Pill Badge
        g.DrawString(title, titleFont, primaryBrush, rect.X + padX, rect.Y + 7 * s);

        using var rightFormat = new StringFormat { Alignment = StringAlignment.Far, FormatFlags = StringFormatFlags.NoWrap };
        if (!string.IsNullOrEmpty(pillText))
        {
            SizeF pillSz = g.MeasureString(pillText, pillFont);
            float pillW = pillSz.Width + 10 * s;
            float pillH = pillSz.Height + 2 * s;
            float pillX = rightEdge - pillW;
            DrawPill(g, s, pillText, pillFont, pillColor, pillX, rect.Y + 7 * s, pillW + 2);
            g.DrawString(primaryValue, valFont, primaryBrush, new PointF(pillX - 6 * s, rect.Y + 6 * s), rightFormat);
        }
        else
        {
            g.DrawString(primaryValue, valFont, primaryBrush, new PointF(rightEdge, rect.Y + 6 * s), rightFormat);
        }

        // Row 2: Clean hardware subtitle
        float subMaxW = rect.Width - padX - 10 * s;
        var subRect = new RectangleF(rect.X + padX, rect.Y + 26 * s, subMaxW, 16 * s);
        using var trimFormat = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(subtitle, subFont, mutedBrush, subRect, trimFormat);

        // Optional slim visual bar at y+43s (Battery % bar OR Wall Power breakdown bar)
        bool hasBar = batteryPercent.HasValue || wallBreakdown is not null;
        if (batteryPercent.HasValue)
            DrawBatteryBar(g, s, rect.X + padX, rect.Y + 43 * s, rect.Width - padX - 10 * s, batteryPercent.Value, accent);
        else if (wallBreakdown is not null)
            DrawWallShareBar(g, s, rect.X + padX, rect.Y + 43 * s, rect.Width - padX - 10 * s, wallBreakdown, restBase);

        // Row 3: Compact fixed-width sparkline + Min/Avg/Max
        float sparkX = rect.X + padX;
        float sparkW = 106 * s;
        float sparkH = hasBar ? 18 * s : 24 * s;
        float sparkY = rect.Bottom - sparkH - 6 * s;

        var sparkRect = new RectangleF(sparkX, sparkY, sparkW, sparkH);
        DrawSparkline(g, sparkRect, history, accent);

        string statText = FormatHistoryStats(history);
        if (!string.IsNullOrEmpty(extraStat))
            statText = $"{statText} · {extraStat}";

        var statRect = new RectangleF(sparkRect.Right + 8 * s, sparkY + (sparkH - 14 * s) / 2f, rightEdge - (sparkRect.Right + 8 * s), 16 * s);
        using var statRightFormat = new StringFormat
        {
            Alignment = StringAlignment.Far,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };
        g.DrawString(statText, statFont, mutedBrush, statRect, statRightFormat);
    }

    private static void DrawBatteryBar(Graphics g, float s, float x, float y, float w, double percent, Color fillColor)
    {
        float h = 4f * s;
        var bg = new RectangleF(x, y, w, h);
        using var bgBrush = new SolidBrush(Color.FromArgb(30, 36, 48));
        using var bgPath = RoundedRect(bg, h / 2f);
        g.FillPath(bgBrush, bgPath);

        float fillW = Math.Max(h, (float)(Math.Clamp(percent, 0, 100) / 100.0 * w));
        var fg = new RectangleF(x, y, fillW, h);
        using var fgBrush = new SolidBrush(fillColor);
        using var fgPath = RoundedRect(fg, h / 2f);
        g.FillPath(fgBrush, fgPath);
    }

    private static void DrawWallShareBar(Graphics g, float s, float x, float y, float w, TelemetrySnapshot snap, double restBase)
    {
        double cpu = Math.Max(0, snap.CpuPowerW ?? 0);
        double dgpu = Math.Max(0, snap.DgpuPowerW ?? 0);
        double chg = snap.BatteryPowerW is > 0 ? snap.BatteryPowerW.Value : 0;
        double total = cpu + dgpu + restBase + chg;
        if (total <= 0.1) return;

        float h = 4f * s;
        var bg = new RectangleF(x, y, w, h);
        using var bgBrush = new SolidBrush(Color.FromArgb(30, 36, 48));
        using var bgPath = RoundedRect(bg, h / 2f);
        g.FillPath(bgBrush, bgPath);

        float cx = x;
        void DrawSegment(double val, Color c)
        {
            if (val <= 0.05) return;
            float sw = (float)(val / total * w);
            using var b = new SolidBrush(c);
            g.FillRectangle(b, cx, y, sw, h);
            cx += sw;
        }

        DrawSegment(cpu, Color.FromArgb(56, 189, 248));
        DrawSegment(dgpu, Color.FromArgb(244, 114, 182));
        DrawSegment(restBase, Color.FromArgb(100, 116, 139));
        DrawSegment(chg, Color.FromArgb(74, 222, 128));
    }

    private static void DrawSparkline(Graphics g, RectangleF area, MetricHistory? history, Color color)
    {
        using var bgBrush = new SolidBrush(Color.FromArgb(17, 21, 30));
        using var bgPath = RoundedRect(area, 3f);
        g.FillPath(bgBrush, bgPath);

        using var midPen = new Pen(Color.FromArgb(28, 148, 163, 184), 1f) { DashStyle = DashStyle.Dot };
        float midY = area.Y + area.Height / 2f;
        g.DrawLine(midPen, area.X + 2, midY, area.Right - 2, midY);

        if (history is null || history.Points.Count < 2)
            return;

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
            float x = area.X + 1f + (float)(tNorm * (area.Width - 2f));
            float y = area.Bottom - 2f - (float)(vNorm * (area.Height - 4f));
            poly[i] = new PointF(x, y);
        }

        using var fillPath = new GraphicsPath();
        fillPath.AddCurve(poly, 0.25f);
        fillPath.AddLine(poly[^1].X, area.Bottom, poly[0].X, area.Bottom);
        fillPath.CloseFigure();

        using var gradBrush = new LinearGradientBrush(
            area,
            Color.FromArgb(75, color),
            Color.FromArgb(6, color),
            LinearGradientMode.Vertical);
        g.FillPath(gradBrush, fillPath);

        using var pen = new Pen(color, 1.5f);
        g.DrawCurve(pen, poly, 0.25f);
    }

    private void DrawFooter(Graphics g, float s)
    {
        using var footerFont = PxFont(10f, FontStyle.Regular, s);
        using var mutedBrush = new SolidBrush(TextMuted);
        string unit = _settings.UseFahrenheit ? "°F" : "°C";
        string smooth = _settings.SmoothingEnabled ? "EMA" : "Raw";
        string left = $"Poll {_settings.PollIntervalMs / 1000}s · {smooth} · {unit} · 60s";
        g.DrawString(left, footerFont, mutedBrush, 14 * s, Height - 22 * s);

        string auto = _autostartCached ? "Autostart: On" : "Autostart: Off";
        using var rightFormat = new StringFormat { Alignment = StringAlignment.Far };
        g.DrawString(auto, footerFont, mutedBrush, new PointF(Width - 14 * s, Height - 22 * s), rightFormat);
    }

    private static string CleanHardwareName(string name) =>
        name.Replace("(R)", "", StringComparison.Ordinal)
            .Replace("(TM)", "", StringComparison.Ordinal)
            .Replace("  ", " ")
            .Trim();

    private static string FormatBattMeta(TelemetrySnapshot s)
    {
        var parts = new List<string>();
        if (s.BatteryVoltageV.HasValue) parts.Add(string.Create(CultureInfo.InvariantCulture, $"{s.BatteryVoltageV.Value:F2}V"));
        string eta = PowerCalculator.FormatEta(s.BatteryEta);
        if (!string.IsNullOrEmpty(eta)) parts.Add($"ETA {eta}");
        return parts.Count > 0 ? string.Join(" · ", parts) : "Active";
    }

    private static string FormatHistoryStats(MetricHistory? h)
    {
        if (h is null || !h.Min.HasValue || !h.Avg.HasValue || !h.Max.HasValue)
            return "Min -- · Avg -- · Max --";
        return string.Create(CultureInfo.InvariantCulture, $"Min {h.Min.Value:F1} · Avg {h.Avg.Value:F1} · Max {h.Max.Value:F1} W");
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
        var rect = new RectangleF(x, y, w, sz.Height + 2 * s);
        using var bg = new SolidBrush(Color.FromArgb(32, color));
        using var pen = new Pen(Color.FromArgb(120, color), 1f);
        using var brush = new SolidBrush(color);
        using var path = RoundedRect(rect, 5f * s);
        using var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        g.FillPath(bg, path);
        g.DrawPath(pen, path);
        g.DrawString(text, font, brush, new RectangleF(x + 5 * s, y + 1f * s, Math.Max(1f, w - 10 * s), sz.Height), sf);
    }

    private static void DrawTextButton(Graphics g, float s, RectangleF rect, string label, Font font, bool hovered)
    {
        Color bgColor = hovered ? Color.FromArgb(46, 55, 74) : Color.FromArgb(28, 34, 46);
        Color border = hovered ? Color.FromArgb(80, 96, 128) : BorderColor;
        using var bg = new SolidBrush(bgColor);
        using var pen = new Pen(border, 1f);
        using var brush = new SolidBrush(TextPrimary);
        using var path = RoundedRect(rect, 5f * s);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
        g.FillPath(bg, path);
        g.DrawPath(pen, path);
        g.DrawString(label, font, brush, rect, sf);
    }

    private static GraphicsPath RoundedRect(RectangleF rect, float radius)
    {
        float d = Math.Max(1f, radius * 2f);
        var path = new GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
