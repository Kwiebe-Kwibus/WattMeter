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

    private TelemetrySnapshot? _snap;
    private AppSettings _settings;
    private Dictionary<string, MetricHistory> _histories = [];
    private readonly Action _onResetStats;
    private readonly Action _onOpenSettings;
    private readonly Func<bool> _onRestartAsAdmin;
    private DateTime _lastDeactivatedUtc = DateTime.MinValue;
    private bool _autostartCached;

    private readonly ToolTip _toolTip = new();
    private readonly ActionButton _resetBtn;
    private readonly ActionButton _settingsBtn;
    private readonly ActionButton _closeBtn;
    private readonly ActionButton _elevateBtn;
    private readonly ActionButton _powerTabBtn;
    private readonly ActionButton _sensorsTabBtn;
    private readonly ActionButton _pickSensorsBtn;
    private int _activeTab; // 0 = Power, 1 = Sensors
    private int _sensorsScrollOffset;
    private RectangleF _badgeRect;
    private string _badgeTooltip = "";
    private RectangleF _wallBarRect;
    private string _wallBarTooltip = "";

    private static readonly Color BgColor = Color.FromArgb(15, 18, 24);
    private static readonly Color DividerColor = Color.FromArgb(34, 41, 56);
    private static readonly Color BorderColor = Color.FromArgb(46, 56, 76);
    private static readonly Color TextPrimary = Color.FromArgb(241, 245, 249);
    private static readonly Color TextMuted = Color.FromArgb(148, 163, 184);

    private readonly Pen _borderPen = new(BorderColor, 1f);
    private readonly Pen _dividerPen = new(DividerColor, 1f);
    private readonly SolidBrush _primaryBrush = new(TextPrimary);
    private readonly SolidBrush _mutedBrush = new(TextMuted);

    public static string AppVersion =>
        typeof(FlyoutForm).Assembly.GetName().Version is Version v
            ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}"
            : "0.9.0";

    public FlyoutForm(AppSettings settings, Action onResetStats, Action onOpenSettings, Func<bool> onRestartAsAdmin)
    {
        _settings = settings;
        _activeTab = settings.ActiveFlyoutTab is 0 or 1 ? settings.ActiveFlyoutTab : 0;
        _onResetStats = onResetStats;
        _onOpenSettings = onOpenSettings;
        _onRestartAsAdmin = onRestartAsAdmin;
        _autostartCached = StartupManager.IsSilentAutostartEnabled();

        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = BgColor;
        StartPosition = FormStartPosition.Manual;
        AccessibleName = "WattMeter Telemetry Dashboard";
        AccessibleRole = AccessibleRole.Window;

        _resetBtn = CreateHeaderButton("Reset", "Reset session Min / Avg / Max stats", 0, () =>
        {
            _onResetStats();
            Invalidate();
        });
        _settingsBtn = CreateHeaderButton("Settings", "Open WattMeter settings", 1, () => _onOpenSettings());
        _closeBtn = CreateHeaderButton("✕", "Close WattMeter flyout (Esc)", 2, Hide);
        _elevateBtn = CreateHeaderButton("Restart as Admin", "Run elevated for CPU & GPU hardware sensors", 3, () => _onRestartAsAdmin());
        _elevateBtn.Visible = false;

        _powerTabBtn = CreateHeaderButton("Power", "Show core power & thermal summary", 4, () => SwitchTab(0));
        _sensorsTabBtn = CreateHeaderButton("Sensors", "Show pinned custom system sensors", 5, () => SwitchTab(1));
        _pickSensorsBtn = CreateHeaderButton("Pick Sensors in Settings", "Open Settings to choose system sensors to track", 6, () => _onOpenSettings());
        _pickSensorsBtn.Visible = false;

        Controls.AddRange([_resetBtn, _settingsBtn, _closeBtn, _elevateBtn, _powerTabBtn, _sensorsTabBtn, _pickSensorsBtn]);

        float s = ScaleFactor;
        Width = (int)Math.Round(396 * s);
        Height = (int)Math.Round(390 * s);
        LayoutControls(s);

        DpiChanged += (_, _) =>
        {
            ApplyScaledSize();
            Invalidate();
        };
        Deactivate += (_, _) =>
        {
            _lastDeactivatedUtc = DateTime.UtcNow;
            Hide();
        };
        MouseMove += OnFormMouseMove;
        MouseWheel += OnFormMouseWheel;
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Hide(); };
    }

    private void SwitchTab(int tab)
    {
        if (_activeTab == tab) return;
        _activeTab = tab;
        _sensorsScrollOffset = 0;
        _settings.ActiveFlyoutTab = tab;
        _settings.Save();
        ApplyScaledSize();
        if (Visible) PositionNearTaskbar();
        Invalidate();
    }

    private void OnFormMouseWheel(object? sender, MouseEventArgs e)
    {
        if (_activeTab != 1) return;
        int total = _settings.GetPinnedSensors().Count;
        int maxOffset = Math.Max(0, total - 5);
        if (maxOffset <= 0) return;

        int delta = e.Delta > 0 ? -1 : 1;
        int next = Math.Clamp(_sensorsScrollOffset + delta, 0, maxOffset);
        if (next != _sensorsScrollOffset)
        {
            _sensorsScrollOffset = next;
            Invalidate();
        }
    }

    private ActionButton CreateHeaderButton(string text, string tooltip, int tabIndex, Action onClick)
    {
        var btn = new ActionButton
        {
            Text = text,
            TabIndex = tabIndex,
            TabStop = true,
            AccessibleName = tooltip,
            Cursor = Cursors.Hand
        };
        btn.Click += (_, _) => onClick();
        _toolTip.SetToolTip(btn, tooltip);
        return btn;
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

    private bool NeedsAdminBanner() =>
        _snap is not null && !_snap.IsElevated && !_snap.LibreHardwareActive;

    private int GetCardCount() =>
        _snap is null
            ? 3
            : 2 + (_snap.HasBattery ? 1 : 0)
                + (_snap.IgpuName is not null || _snap.IgpuPowerW.HasValue || _snap.IgpuTempC.HasValue ? 1 : 0)
                + (_snap.DgpuName is not null || _snap.DgpuPowerW.HasValue || _snap.DgpuTempC.HasValue ? 1 : 0);

    private void ApplyScaledSize(float? explicitScale = null)
    {
        float s = explicitScale ?? ScaleFactor;
        int bannerH = NeedsAdminBanner() ? 32 : 0;
        int tabBarH = 28;
        int contentH;
        if (_activeTab == 1)
        {
            int pinnedCount = _settings.GetPinnedSensors().Count;
            int visibleRows = pinnedCount == 0 ? 0 : Math.Min(5, pinnedCount);
            contentH = pinnedCount == 0 ? 150 : visibleRows * 88;
        }
        else
        {
            contentH = GetCardCount() * 88;
        }

        int targetWidth = (int)Math.Round(396 * s);
        int targetHeight = (int)Math.Round((46 + tabBarH + bannerH + contentH + 30) * s);
        if (Width != targetWidth || Height != targetHeight)
        {
            Width = targetWidth;
            Height = targetHeight;
        }
        LayoutControls(s);
    }

    private void LayoutControls(float s)
    {
        int btnH = (int)Math.Round(26 * s);
        int btnY = (int)Math.Round(11 * s);
        int gap = (int)Math.Round(5 * s);
        int margin = (int)Math.Round(12 * s);

        int closeW = (int)Math.Round(28 * s);
        int settingsW = (int)Math.Round(64 * s);
        int resetW = (int)Math.Round(52 * s);

        _closeBtn.Bounds = new Rectangle(Width - margin - closeW, btnY, closeW, btnH);
        _settingsBtn.Bounds = new Rectangle(_closeBtn.Left - gap - settingsW, btnY, settingsW, btnH);
        _resetBtn.Bounds = new Rectangle(_settingsBtn.Left - gap - resetW, btnY, resetW, btnH);

        int tabY = (int)Math.Round(43 * s);
        int tabH = (int)Math.Round(22 * s);
        int tabW = (Width - (int)Math.Round(28 * s) - gap) / 2;
        int tabX = (int)Math.Round(14 * s);
        _powerTabBtn.Bounds = new Rectangle(tabX, tabY, tabW, tabH);
        _sensorsTabBtn.Bounds = new Rectangle(tabX + tabW + gap, tabY, tabW, tabH);
        int pinnedCount = _settings.GetPinnedSensors().Count;
        _sensorsTabBtn.Text = pinnedCount > 0 ? $"Sensors ({pinnedCount})" : "Sensors";
        _powerTabBtn.IsActive = _activeTab == 0;
        _sensorsTabBtn.IsActive = _activeTab == 1;

        if (NeedsAdminBanner())
        {
            int bannerMargin = (int)Math.Round(18 * s);
            int elevW = (int)Math.Round(114 * s);
            int elevH = (int)Math.Round(20 * s);
            _elevateBtn.Bounds = new Rectangle(Width - bannerMargin - elevW, (int)Math.Round(77 * s), elevW, elevH);
            _elevateBtn.Visible = true;
        }
        else
        {
            _elevateBtn.Visible = false;
        }

        if (_activeTab == 1 && pinnedCount == 0)
        {
            int pickW = (int)Math.Round(176 * s);
            int pickH = (int)Math.Round(28 * s);
            int pickY = (int)Math.Round((NeedsAdminBanner() ? 176 : 144) * s);
            _pickSensorsBtn.Bounds = new Rectangle((Width - pickW) / 2, pickY, pickW, pickH);
            _pickSensorsBtn.Visible = true;
        }
        else
        {
            _pickSensorsBtn.Visible = false;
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

        UpdateAccessibleSummary(snap);

        int prevW = Width;
        int prevH = Height;
        ApplyScaledSize();
        if ((Width != prevW || Height != prevH) && Visible)
            PositionNearTaskbar();

        if (Visible) Invalidate();
    }

    private void UpdateAccessibleSummary(TelemetrySnapshot s)
    {
        bool f = _settings.UseFahrenheit;
        var parts = new List<string>
        {
            $"CPU {PowerCalculator.FormatWatts(s.CpuPowerW)} {PowerCalculator.FormatTemp(s.CpuTempC, f)}"
        };
        if (s.IgpuName is not null || s.IgpuPowerW.HasValue || s.IgpuTempC.HasValue)
            parts.Add($"iGPU {PowerCalculator.FormatWatts(s.IgpuPowerW)}");
        if (s.DgpuName is not null || s.DgpuPowerW.HasValue || s.DgpuTempC.HasValue)
            parts.Add($"dGPU {PowerCalculator.FormatWatts(s.DgpuPowerW)} {PowerCalculator.FormatTemp(s.DgpuTempC, f)}");
        if (s.HasBattery)
            parts.Add($"Battery {PowerCalculator.FormatWatts(s.BatteryPowerW, signed: true)} {s.BatteryChargePercent:F0}%");

        string wall = s.PowerOnline == false ? "0W on battery" : PowerCalculator.FormatWatts(s.WallPowerW, estimated: s.WallPowerIsEstimated);
        parts.Add($"Wall {wall}");
        if (NeedsAdminBanner())
            parts.Add("Sensors limited without Admin");

        AccessibleDescription = string.Join(", ", parts);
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
        string tip = "";
        if (_badgeRect.Contains(e.Location))
            tip = _badgeTooltip;
        else if (_wallBarRect.Contains(e.Location))
            tip = _wallBarTooltip;

        if (_toolTip.GetToolTip(this) != tip)
            _toolTip.SetToolTip(this, tip);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = ScaleFactor;
        _wallBarRect = RectangleF.Empty;
        _wallBarTooltip = "";
        g.DrawRectangle(_borderPen, 0, 0, Width - 1, Height - 1);

        DrawHeader(g, s);
        if (_snap is null) return;

        float y = 74 * s;
        if (NeedsAdminBanner())
        {
            DrawAdminBanner(g, s, y);
            y += 30 * s;
        }

        if (_activeTab == 1)
        {
            DrawCustomSensorsTab(g, s, y);
            DrawFooter(g, s);
            return;
        }

        float rowH = 84 * s;
        float rowGap = 4 * s;
        bool drewRow = false;

        void DrawSeparator()
        {
            if (drewRow)
                g.DrawLine(_dividerPen, 14 * s, y - rowGap / 2f, Width - 14 * s, y - rowGap / 2f);
            drewRow = true;
        }

        // 1. CPU
        DrawSeparator();
        DrawMetricRow(
            g, s, y, rowH,
            "CPU",
            CleanHardwareName(_snap.CpuName),
            PowerCalculator.FormatWatts(_snap.CpuPowerW),
            _snap.CpuTempC.HasValue ? PowerCalculator.FormatTemp(_snap.CpuTempC, _settings.UseFahrenheit) : null,
            GetTempColor(_snap.CpuTempC),
            _histories.GetValueOrDefault("cpuW"),
            Color.FromArgb(56, 189, 248),
            FormatTempRange(_histories.GetValueOrDefault("cpuC"), _settings.UseFahrenheit));
        y += rowH + rowGap;

        // 2. iGPU
        if (_snap.IgpuName is not null || _snap.IgpuPowerW.HasValue || _snap.IgpuTempC.HasValue)
        {
            DrawSeparator();
            DrawMetricRow(
                g, s, y, rowH,
                "iGPU",
                CleanHardwareName(_snap.IgpuName ?? "Integrated GPU"),
                PowerCalculator.FormatWatts(_snap.IgpuPowerW),
                _snap.IgpuTempC.HasValue ? PowerCalculator.FormatTemp(_snap.IgpuTempC, _settings.UseFahrenheit) : null,
                GetTempColor(_snap.IgpuTempC),
                _histories.GetValueOrDefault("igpuW"),
                Color.FromArgb(148, 163, 184),
                FormatTempRange(_histories.GetValueOrDefault("igpuC"), _settings.UseFahrenheit));
            y += rowH + rowGap;
        }

        // 3. dGPU (if applicable)
        if (_snap.DgpuName is not null || _snap.DgpuPowerW.HasValue || _snap.DgpuTempC.HasValue)
        {
            DrawSeparator();
            DrawMetricRow(
                g, s, y, rowH,
                "dGPU",
                CleanHardwareName(_snap.DgpuName ?? "Discrete GPU"),
                PowerCalculator.FormatWatts(_snap.DgpuPowerW),
                _snap.DgpuTempC.HasValue ? PowerCalculator.FormatTemp(_snap.DgpuTempC, _settings.UseFahrenheit) : null,
                GetTempColor(_snap.DgpuTempC),
                _histories.GetValueOrDefault("dgpuW"),
                Color.FromArgb(244, 114, 182),
                FormatTempRange(_histories.GetValueOrDefault("dgpuC"), _settings.UseFahrenheit));
            y += rowH + rowGap;
        }

        // 4. Battery
        if (_snap.HasBattery)
        {
            DrawSeparator();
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
                    : TextMuted;

            DrawMetricRow(
                g, s, y, rowH,
                "Battery",
                battSub,
                battVal,
                battBadge,
                battColor,
                _histories.GetValueOrDefault("battW"),
                battColor,
                null,
                signedStats: true,
                batteryPercent: _snap.BatteryChargePercent);
            y += rowH + rowGap;
        }

        // 5. Wall Power
        DrawSeparator();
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

        DrawMetricRow(
            g, s, y, rowH,
            "Wall Power",
            wallSub,
            wallVal,
            wallBadge,
            wallColor,
            _histories.GetValueOrDefault("wallW"),
            Color.FromArgb(250, 204, 21),
            null,
            wallBreakdown: _snap.PowerOnline != false ? _snap : null,
            restBase: restBase);

        DrawFooter(g, s);
    }

    private void DrawHeader(Graphics g, float s)
    {
        using var titleFont = PxFont(14f, FontStyle.Bold, s);
        using var verFont = PxFont(10.5f, FontStyle.Regular, s);
        using var badgeFont = PxFont(9.2f, FontStyle.Bold, s);

        float titleX = 14 * s;
        float titleY = 13 * s;
        g.DrawString("WattMeter", titleFont, _primaryBrush, titleX, titleY);
        SizeF titleSz = g.MeasureString("WattMeter", titleFont);

        string ver = $"v{AppVersion}";
        float verX = titleX + titleSz.Width + 2 * s;
        g.DrawString(ver, verFont, _mutedBrush, verX, titleY + 3 * s);
        SizeF verSz = g.MeasureString(ver, verFont);

        bool hasCpu = _snap?.CpuPowerW.HasValue == true || _snap?.CpuTempC.HasValue == true;
        bool hasGpu = _snap?.IgpuPowerW.HasValue == true || _snap?.IgpuTempC.HasValue == true || _snap?.DgpuPowerW.HasValue == true || _snap?.DgpuTempC.HasValue == true;
        string modeLabel = (hasCpu && hasGpu) || (hasCpu && _snap?.IgpuName is null && _snap?.DgpuName is null)
            ? "LIVE"
            : (hasCpu || hasGpu)
                ? "PARTIAL"
                : "WMI";
        Color modeColor = modeLabel == "LIVE"
            ? Color.FromArgb(74, 222, 128)
            : modeLabel == "PARTIAL"
                ? Color.FromArgb(96, 165, 250)
                : Color.FromArgb(251, 191, 36);

        _badgeTooltip = modeLabel switch
        {
            "LIVE" => "Hardware CPU & GPU sensors active",
            "PARTIAL" => "Some hardware sensors unavailable (check Admin privileges)",
            _ => "WMI battery only — run as Admin for CPU/GPU sensors"
        };

        float pillX = verX + verSz.Width + 6 * s;
        float maxPillW = _resetBtn.Left - pillX - 8 * s;
        _badgeRect = maxPillW > 32 * s
            ? DrawPill(g, s, modeLabel, badgeFont, modeColor, pillX, 15 * s, maxPillW)
            : RectangleF.Empty;
    }

    private void DrawCustomSensorsTab(Graphics g, float s, float y)
    {
        IReadOnlyList<CustomSensorConfig> pinned = _settings.GetPinnedSensors();
        if (pinned.Count == 0)
        {
            using var emptyFont = PxFont(11f, FontStyle.Regular, s);
            using var sf = new StringFormat { Alignment = StringAlignment.Center };
            g.DrawString(
                "No custom system sensors pinned yet.",
                emptyFont,
                _mutedBrush,
                new RectangleF(18 * s, y + 32 * s, Width - 36 * s, 24 * s),
                sf);
            return;
        }

        float rowH = 84 * s;
        float rowGap = 4 * s;
        int maxStart = Math.Max(0, pinned.Count - 5);
        int start = Math.Clamp(_sensorsScrollOffset, 0, maxStart);
        int end = Math.Min(pinned.Count, start + 5);

        for (int i = start; i < end; i++)
        {
            if (i > start)
                g.DrawLine(_dividerPen, 14 * s, y - rowGap / 2f, Width - 14 * s, y - rowGap / 2f);

            CustomSensorConfig cfg = pinned[i];
            CustomSensorReading? reading = null;
            foreach (var r in _snap!.CustomSensors)
            {
                if (r.Id == cfg.Id)
                {
                    reading = r;
                    break;
                }
            }

            string sensorType = reading?.SensorType ?? cfg.SensorType;
            string hwName = CleanHardwareName(reading?.HardwareName ?? cfg.HardwareName);
            string label = string.IsNullOrWhiteSpace(cfg.Label) ? (reading?.Label ?? cfg.Id) : cfg.Label;
            string valText = PowerCalculator.FormatSensorValue(reading?.Value, sensorType, _settings.UseFahrenheit);
            MetricHistory? hist = _histories.GetValueOrDefault("custom:" + cfg.Id);
            Color accent = GetCustomSensorColor(sensorType, reading?.Value);
            string stats = FormatCustomHistoryStats(hist, sensorType, _settings.UseFahrenheit);

            DrawMetricRow(
                g, s, y, rowH,
                label,
                string.IsNullOrWhiteSpace(hwName) ? sensorType : $"{hwName} · {sensorType}",
                valText,
                null,
                accent,
                hist,
                accent,
                null,
                statsOverride: stats);
            y += rowH + rowGap;
        }

        if (pinned.Count > 5)
        {
            using var hintFont = PxFont(8.8f, FontStyle.Regular, s);
            using var sf = new StringFormat { Alignment = StringAlignment.Far };
            g.DrawString(
                $"Scroll ({start + 1}–{end} of {pinned.Count})",
                hintFont,
                _mutedBrush,
                new RectangleF(14 * s, Height - 44 * s, Width - 28 * s, 14 * s),
                sf);
        }
    }

    private static Color GetCustomSensorColor(string sensorType, double? value) => sensorType switch
    {
        "Temperature" => GetTempColor(value),
        "Power" => Color.FromArgb(56, 189, 248),
        "Fan" => Color.FromArgb(45, 212, 191),
        "Clock" => Color.FromArgb(192, 132, 252),
        "Throughput" => Color.FromArgb(250, 204, 21),
        _ => Color.FromArgb(96, 165, 250)
    };

    private static string FormatCustomHistoryStats(MetricHistory? h, string sensorType, bool useFahrenheit)
    {
        if (h is null || !h.Min.HasValue || !h.Avg.HasValue || !h.Max.HasValue)
            return "Min -- · Avg -- · Max --";
        string min = PowerCalculator.FormatSensorValue(h.Min, sensorType, useFahrenheit);
        string avg = PowerCalculator.FormatSensorValue(h.Avg, sensorType, useFahrenheit);
        string max = PowerCalculator.FormatSensorValue(h.Max, sensorType, useFahrenheit);
        return $"Min {min} · Avg {avg} · Max {max}";
    }

    private void DrawAdminBanner(Graphics g, float s, float y)
    {
        var bannerRect = new RectangleF(14 * s, y, Width - 28 * s, 26 * s);
        using var bg = new SolidBrush(Color.FromArgb(35, 251, 191, 36));
        using var pen = new Pen(Color.FromArgb(110, 251, 191, 36), 1f);
        using var path = RoundedRect(bannerRect, 5f * s);
        g.FillPath(bg, path);
        g.DrawPath(pen, path);

        using var font = PxFont(10f, FontStyle.Regular, s);
        using var textBrush = new SolidBrush(Color.FromArgb(253, 224, 71));
        g.DrawString("Sensors limited (no Admin)", font, textBrush, bannerRect.X + 8 * s, bannerRect.Y + 5 * s);
    }

    private void DrawMetricRow(
        Graphics g,
        float s,
        float y,
        float h,
        string title,
        string subtitle,
        string primaryValue,
        string? pillText,
        Color pillColor,
        MetricHistory? history,
        Color sparkColor,
        string? extraStat,
        bool signedStats = false,
        double? batteryPercent = null,
        TelemetrySnapshot? wallBreakdown = null,
        double restBase = 0,
        string? statsOverride = null)
    {
        float padX = 14 * s;
        float rightEdge = Width - 14 * s;

        using var titleFont = PxFont(12.5f, FontStyle.Bold, s);
        using var subFont = PxFont(10.2f, FontStyle.Regular, s);
        using var valFont = PxFont(14f, FontStyle.Bold, s);
        using var pillFont = PxFont(10.2f, FontStyle.Bold, s);
        using var statFont = PxFont(9.8f, FontStyle.Regular, s);

        // Row 1: Title + Tabular-like Right Value + Status Pill
        g.DrawString(title, titleFont, _primaryBrush, padX, y + 4 * s);

        using var rightFormat = new StringFormat { Alignment = StringAlignment.Far, FormatFlags = StringFormatFlags.NoWrap };
        if (!string.IsNullOrEmpty(pillText))
        {
            SizeF pillSz = g.MeasureString(pillText, pillFont);
            float pillW = pillSz.Width + 10 * s;
            float pillX = rightEdge - pillW;
            DrawPill(g, s, pillText, pillFont, pillColor, pillX, y + 5 * s, pillW + 2);
            g.DrawString(primaryValue, valFont, _primaryBrush, new PointF(pillX - 6 * s, y + 3 * s), rightFormat);
        }
        else
        {
            g.DrawString(primaryValue, valFont, _primaryBrush, new PointF(rightEdge, y + 3 * s), rightFormat);
        }

        // Row 2: Subtitle
        var subRect = new RectangleF(padX, y + 23 * s, Width - padX * 2, 15 * s);
        using var trimFormat = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(subtitle, subFont, _mutedBrush, subRect, trimFormat);

        bool hasBar = batteryPercent.HasValue || wallBreakdown is not null;
        if (batteryPercent.HasValue)
        {
            DrawBatteryBar(g, s, padX, y + 38 * s, Width - padX * 2, batteryPercent.Value, pillColor);
        }
        else if (wallBreakdown is not null)
        {
            _wallBarRect = new RectangleF(padX, y + 38 * s, Width - padX * 2, 16 * s);
            DrawWallShareBar(g, s, padX, y + 38 * s, Width - padX * 2, wallBreakdown, restBase);
        }

        // Row 3: Sparkline + Min/Avg/Max (dynamic sparkline width based on stat text length & DPI scale)
        string statText = statsOverride ?? FormatHistoryStats(history, signedStats);
        if (!string.IsNullOrEmpty(extraStat))
            statText = $"{statText} · {extraStat}";

        float rowWidth = rightEdge - padX;
        float statTextW = g.MeasureString(statText, statFont, new PointF(0, 0), StringFormat.GenericTypographic).Width + 4f * s;
        float sparkW = ComputeSparklineWidth(rowWidth, statTextW, s);
        float sparkH = hasBar ? 18 * s : 25 * s;
        float sparkY = y + h - sparkH - 4 * s;

        var sparkRect = new RectangleF(padX, sparkY, sparkW, sparkH);
        DrawSparkline(g, sparkRect, history, sparkColor, signedStats);

        var statRect = new RectangleF(sparkRect.Right + 10 * s, sparkY + (sparkH - 13 * s) / 2f, rightEdge - (sparkRect.Right + 10 * s), 15 * s);
        using var statRightFormat = new StringFormat
        {
            Alignment = StringAlignment.Far,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };
        g.DrawString(statText, statFont, _mutedBrush, statRect, statRightFormat);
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
        using var bgPath = RoundedRect(bg, h / 2f);
        g.FillPath(bgBrush, bgPath);

        float fillW = Math.Max(h, (float)(Math.Clamp(percent, 0, 100) / 100.0 * w));
        var fg = new RectangleF(x, y, fillW, h);
        using var fgBrush = new SolidBrush(fillColor);
        using var fgPath = RoundedRect(fg, h / 2f);
        g.FillPath(fgBrush, fgPath);
    }

    private void DrawWallShareBar(Graphics g, float s, float x, float y, float w, TelemetrySnapshot snap, double restBase)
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

        Color cCpu = Color.FromArgb(56, 189, 248);
        Color cDgpu = Color.FromArgb(244, 114, 182);
        Color cBase = Color.FromArgb(100, 116, 139);
        Color cChg = Color.FromArgb(74, 222, 128);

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

        DrawSegment(cpu, cCpu, "CPU");
        DrawSegment(dgpu, cDgpu, "dGPU");
        DrawSegment(restBase, cBase, "Base");
        DrawSegment(chg, cChg, "Chg");

        _wallBarTooltip = string.Join(" · ", tipParts);

        // Compact inline legend directly below bar
        using var legFont = PxFont(8.5f, FontStyle.Regular, s);
        float lx = x;
        float ly = y + h + 2 * s;
        foreach (var (label, col) in legend)
        {
            using var dotBrush = new SolidBrush(col);
            g.FillRectangle(dotBrush, lx, ly + 3 * s, 5 * s, 5 * s);
            lx += 7 * s;
            g.DrawString(label, legFont, _mutedBrush, lx, ly);
            lx += g.MeasureString(label, legFont).Width + 6 * s;
        }
    }

    private static void DrawSparkline(Graphics g, RectangleF area, MetricHistory? history, Color color, bool zeroCenter)
    {
        using var bgBrush = new SolidBrush(Color.FromArgb(20, 25, 35));
        using var bgPath = RoundedRect(area, 3f);
        g.FillPath(bgBrush, bgPath);

        using var midPen = new Pen(Color.FromArgb(34, 148, 163, 184), 1f) { DashStyle = DashStyle.Dot };
        float midY = area.Y + area.Height / 2f;
        g.DrawLine(midPen, area.X + 2, midY, area.Right - 2, midY);

        if (history is null || history.Points.Count < 2)
            return;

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
            Color.FromArgb(70, color),
            Color.FromArgb(6, color),
            LinearGradientMode.Vertical);
        g.FillPath(gradBrush, fillPath);

        using var pen = new Pen(color, 1.5f);
        g.DrawCurve(pen, poly, 0.25f);
    }

    private void DrawFooter(Graphics g, float s)
    {
        g.DrawLine(_dividerPen, 14 * s, Height - 27 * s, Width - 14 * s, Height - 27 * s);
        using var footerFont = PxFont(9.8f, FontStyle.Regular, s);
        string unit = _settings.UseFahrenheit ? "°F" : "°C";
        string smooth = _settings.SmoothingEnabled ? "EMA" : "Raw";
        string left = $"Poll {_settings.PollIntervalMs / 1000}s · {smooth} · {unit} · 60s";
        g.DrawString(left, footerFont, _mutedBrush, 14 * s, Height - 21 * s);

        string auto = _autostartCached ? "Autostart: On" : "Autostart: Off";
        using var rightFormat = new StringFormat { Alignment = StringAlignment.Far };
        g.DrawString(auto, footerFont, _mutedBrush, new PointF(Width - 14 * s, Height - 21 * s), rightFormat);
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

    private static string FormatHistoryStats(MetricHistory? h, bool signed = false)
    {
        if (h is null || !h.Min.HasValue || !h.Avg.HasValue || !h.Max.HasValue)
            return "Min -- · Avg -- · Max --";
        string fmt = signed ? "+0.0;-0.0;0.0" : "0.0";
        return string.Create(
            CultureInfo.InvariantCulture,
            $"Min {h.Min.Value.ToString(fmt, CultureInfo.InvariantCulture)} · Avg {h.Avg.Value.ToString(fmt, CultureInfo.InvariantCulture)} · Max {h.Max.Value.ToString(fmt, CultureInfo.InvariantCulture)} W");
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

    private static RectangleF DrawPill(Graphics g, float s, string text, Font font, Color color, float x, float y, float maxWidth)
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
        return rect;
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

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _toolTip.Dispose();
            _borderPen.Dispose();
            _dividerPen.Dispose();
            _primaryBrush.Dispose();
            _mutedBrush.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class ActionButton : Control
    {
        private bool _hovered;
        private bool _pressed;
        private bool _isActive;

        public bool IsActive
        {
            get => _isActive;
            set { if (_isActive != value) { _isActive = value; Invalidate(); } }
        }

        public ActionButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
            AccessibleRole = AccessibleRole.PushButton;
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { _pressed = false; Invalidate(); base.OnLostFocus(e); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode is Keys.Enter or Keys.Space)
            {
                e.Handled = true;
                OnClick(EventArgs.Empty);
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width <= 2 || Height <= 2) return;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Color bg = _pressed
                ? Color.FromArgb(56, 68, 92)
                : _isActive
                    ? Color.FromArgb(37, 56, 92)
                    : _hovered
                        ? Color.FromArgb(40, 49, 68)
                        : Color.FromArgb(26, 32, 44);
            Color border = Focused
                ? Color.FromArgb(96, 165, 250)
                : _isActive
                    ? Color.FromArgb(59, 130, 246)
                    : _hovered
                        ? Color.FromArgb(78, 94, 126)
                        : BorderColor;

            var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            float s = Math.Max(1.0f, DeviceDpi / 96f);
            using var font = PxFont(10.5f, FontStyle.Regular, s);
            using var bgBrush = new SolidBrush(bg);
            using var pen = new Pen(border, Focused ? 1.5f : 1f);
            using var textBrush = new SolidBrush(TextPrimary);
            using var path = RoundedRect(rect, 5f);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };

            g.FillPath(bgBrush, path);
            g.DrawPath(pen, path);
            g.DrawString(Text, font, textBrush, rect, sf);
        }
    }
}
