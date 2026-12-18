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
    private readonly AppleButton _resetBtn;
    private readonly AppleButton _closeBtn;
    private readonly AppleButton _backBtn;
    private readonly AppleButton _elevateBtn;
    private readonly AppleSegmentedControl _tabControl;
    private readonly AppleButton _pickSensorsBtn;
    private readonly SettingsPanel _settingsPanel;
    private readonly SensorPickerPanel _sensorPickerPanel;
    private readonly List<RectangleF> _cardRects = [];
    private int _hoveredCardIndex = -1;
    private int _activeTab; // 0 = Power, 1 = Sensors, 2 = Settings
    private bool _inSensorPicker;
    private int _pickerReturnTab = 2;
    private int _suppressDeactivateCount;
    private int _sensorsScrollOffset;
    private RectangleF _badgeRect;
    private string _badgeTooltip = "";
    private RectangleF _wallBarRect;
    private string _wallBarTooltip = "";

    private static readonly Color BgColor = AppleTheme.BgWindow;
    private static readonly Color DividerColor = AppleTheme.DividerRow;
    private static readonly Color BorderColor = AppleTheme.BorderStrong;
    private static readonly Color TextPrimary = AppleTheme.TextPrimary;
    private static readonly Color TextMuted = AppleTheme.TextMuted;

    private readonly Pen _borderPen = new(BorderColor, 1f);
    private readonly Pen _dividerPen = new(DividerColor, 1f);
    private readonly SolidBrush _primaryBrush = new(TextPrimary);
    private readonly SolidBrush _mutedBrush = new(TextMuted);

    public static string AppVersion =>
        typeof(FlyoutForm).Assembly.GetName().Version is Version v
            ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}"
            : "0.9.0";

    public FlyoutForm(
        AppSettings settings,
        Action onResetStats,
        Action onOpenSettings,
        Func<bool> onRestartAsAdmin,
        bool isElevated = false,
        Func<IReadOnlyList<DiscoveredSensorInfo>>? discoverSensors = null,
        Action? onSettingsChanged = null)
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

        _resetBtn = CreateHeaderButton("Reset", "Reset session Min / Avg / Max stats", 0, AppleButtonVariant.Ghost, () =>
        {
            _onResetStats();
            Invalidate();
        });
        _closeBtn = CreateHeaderButton("✕", "Close WattMeter flyout (Esc)", 1, AppleButtonVariant.Ghost, Hide);
        _backBtn = CreateHeaderButton("‹ Back", "Return from System Sensors", 0, AppleButtonVariant.Default, CloseSensorPicker);
        _backBtn.Visible = false;
        _elevateBtn = CreateHeaderButton("Restart as Admin", "Run elevated for CPU & GPU hardware sensors", 2, AppleButtonVariant.Default, () => _onRestartAsAdmin());
        _elevateBtn.Visible = false;

        _tabControl = new AppleSegmentedControl
        {
            TabIndex = 3,
            TabStop = true,
            AccessibleName = "Flyout view tabs"
        };
        _tabControl.SetSegments("Power", "Sensors", "Settings");
        _tabControl.SelectedIndex = _activeTab;
        _tabControl.SelectedIndexChanged += (_, _) => SwitchTab(_tabControl.SelectedIndex);

        _pickSensorsBtn = CreateHeaderButton("Pick Sensors", "Choose system sensors to track", 4, AppleButtonVariant.Primary, () => OpenSensorPicker(returnTab: 1));
        _pickSensorsBtn.Visible = false;

        Action settingsChangedCallback = () =>
        {
            _autostartCached = StartupManager.IsSilentAutostartEnabled();
            onSettingsChanged?.Invoke();
            ApplyScaledSize();
            Invalidate();
        };

        _settingsPanel = new SettingsPanel(
            _settings,
            isElevated,
            settingsChangedCallback,
            () => OpenSensorPicker(returnTab: 2),
            _onRestartAsAdmin,
            suppress =>
            {
                if (suppress) _suppressDeactivateCount++;
                else _suppressDeactivateCount = Math.Max(0, _suppressDeactivateCount - 1);
            })
        {
            Visible = _activeTab == 2
        };

        _sensorPickerPanel = new SensorPickerPanel(
            _settings,
            discoverSensors ?? (() => []),
            settingsChangedCallback)
        {
            Visible = false
        };

        Controls.AddRange([_resetBtn, _closeBtn, _backBtn, _elevateBtn, _tabControl, _pickSensorsBtn, _settingsPanel, _sensorPickerPanel]);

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
            if (_suppressDeactivateCount > 0) return;
            _lastDeactivatedUtc = DateTime.UtcNow;
            Hide();
        };
        MouseMove += OnFormMouseMove;
        MouseLeave += (_, _) => { if (_hoveredCardIndex != -1) { _hoveredCardIndex = -1; Invalidate(); } };
        MouseWheel += OnFormMouseWheel;
        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Escape) return;
            if (_inSensorPicker)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                if (_sensorPickerPanel.FilterBoxFocused)
                    _sensorPickerPanel.ClearFilterFocus();
                else
                    CloseSensorPicker();
            }
            else
            {
                Hide();
            }
        };
    }

    public void SwitchTab(int tab)
    {
        if (tab is < 0 or > 2) return;
        if (_activeTab == tab && !_inSensorPicker) return;
        _inSensorPicker = false;
        _activeTab = tab;
        _tabControl.SelectedIndex = tab;
        _hoveredCardIndex = -1;
        _sensorsScrollOffset = 0;
        if (tab is 0 or 1)
        {
            _settings.ActiveFlyoutTab = tab;
            _settings.Save();
        }
        if (tab == 2)
            _settingsPanel.RefreshFromSettings();
        ApplyScaledSize();
        if (Visible) PositionNearTaskbar();
        Invalidate();
    }

    public void ShowSettingsNearTaskbar()
    {
        _inSensorPicker = false;
        _activeTab = 2;
        _tabControl.SelectedIndex = 2;
        _settingsPanel.RefreshFromSettings();
        ShowNearTaskbar();
    }

    private void OpenSensorPicker(int returnTab)
    {
        _pickerReturnTab = returnTab;
        _inSensorPicker = true;
        ApplyScaledSize();
        _sensorPickerPanel.LoadSensors();
        Invalidate();
    }

    private void CloseSensorPicker()
    {
        if (!_inSensorPicker) return;
        _inSensorPicker = false;
        _activeTab = _pickerReturnTab;
        _tabControl.SelectedIndex = _activeTab;
        if (_activeTab == 2)
            _settingsPanel.RefreshFromSettings();
        ApplyScaledSize();
        Invalidate();
    }

    private void OnFormMouseWheel(object? sender, MouseEventArgs e)
    {
        if (_activeTab != 1) return;
        int total = _settings.GetPinnedSensors().Count;
        int maxOffset = Math.Max(0, total - GetVisibleSlotCount());
        if (maxOffset <= 0) return;

        int delta = e.Delta > 0 ? -1 : 1;
        int next = Math.Clamp(_sensorsScrollOffset + delta, 0, maxOffset);
        if (next != _sensorsScrollOffset)
        {
            _sensorsScrollOffset = next;
            Invalidate();
        }
    }

    private AppleButton CreateHeaderButton(string text, string tooltip, int tabIndex, AppleButtonVariant variant, Action onClick)
    {
        var btn = new AppleButton
        {
            Text = text,
            Variant = variant,
            TabIndex = tabIndex,
            TabStop = true,
            AccessibleName = tooltip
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
        AppleTheme.CreateFont(basePx, style, s);

    private bool NeedsAdminBanner() =>
        _snap is not null && !_snap.IsElevated && !_snap.LibreHardwareActive;

    private int GetCardCount() =>
        _snap is null
            ? 3
            : 2 + (_snap.HasBattery ? 1 : 0)
                + (_snap.IgpuName is not null || _snap.IgpuPowerW.HasValue || _snap.IgpuTempC.HasValue ? 1 : 0)
                + (_snap.DgpuName is not null || _snap.DgpuPowerW.HasValue || _snap.DgpuTempC.HasValue ? 1 : 0);

    private int GetVisibleSlotCount() => Math.Max(4, GetCardCount());

    private void ApplyScaledSize(float? explicitScale = null)
    {
        float s = explicitScale ?? ScaleFactor;
        int bannerH = NeedsAdminBanner() ? 34 : 0;
        int tabBarH = 34;
        int contentH = GetVisibleSlotCount() * 92;

        int targetWidth = (int)Math.Round(396 * s);
        int targetHeight = (int)Math.Round((44 + tabBarH + bannerH + contentH + 30) * s);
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
        int btnY = (int)Math.Round(10 * s);
        int gap = (int)Math.Round(6 * s);
        int margin = (int)Math.Round(14 * s);

        int closeW = (int)Math.Round(28 * s);
        int resetW = (int)Math.Round(56 * s);
        int backW = (int)Math.Round(64 * s);

        _closeBtn.Bounds = new Rectangle(Width - margin - closeW, btnY, closeW, btnH);
        _resetBtn.Bounds = new Rectangle(_closeBtn.Left - gap - resetW, btnY, resetW, btnH);
        _backBtn.Bounds = new Rectangle(margin, btnY, backW, btnH);

        _backBtn.Visible = _inSensorPicker;
        _resetBtn.Visible = !_inSensorPicker && _activeTab != 2;
        _tabControl.Visible = !_inSensorPicker;

        int tabY = (int)Math.Round(42 * s);
        int tabH = (int)Math.Round(28 * s);
        _tabControl.Bounds = new Rectangle(margin, tabY, Width - margin * 2, tabH);
        int pinnedCount = _settings.GetPinnedSensors().Count;
        _tabControl.SetSegmentLabel(1, pinnedCount > 0 ? $"Sensors ({pinnedCount})" : "Sensors");

        bool showAdminBanner = !_inSensorPicker && _activeTab != 2 && NeedsAdminBanner();
        if (showAdminBanner)
        {
            int bannerMargin = (int)Math.Round(20 * s);
            int elevW = (int)Math.Round(118 * s);
            int elevH = (int)Math.Round(22 * s);
            _elevateBtn.Bounds = new Rectangle(Width - bannerMargin - elevW, (int)Math.Round(81 * s), elevW, elevH);
            _elevateBtn.Visible = true;
        }
        else
        {
            _elevateBtn.Visible = false;
        }

        if (!_inSensorPicker && _activeTab == 1 && pinnedCount == 0)
        {
            int pickW = (int)Math.Round(140 * s);
            int pickH = (int)Math.Round(30 * s);
            float contentTop = (showAdminBanner ? 112f : 78f) * s;
            float contentH = GetVisibleSlotCount() * 92f * s;
            int pickY = (int)Math.Round(contentTop + contentH * 0.5f + 6f * s);
            _pickSensorsBtn.Bounds = new Rectangle((Width - pickW) / 2, pickY, pickW, pickH);
            _pickSensorsBtn.Visible = true;
        }
        else
        {
            _pickSensorsBtn.Visible = false;
        }

        int footerTop = Height - (int)Math.Round(30 * s);
        int panelTop = _inSensorPicker ? (int)Math.Round(46 * s) : (int)Math.Round(78 * s);
        int panelH = Math.Max(40, footerTop - panelTop - (int)Math.Round(4 * s));

        _settingsPanel.Visible = !_inSensorPicker && _activeTab == 2;
        if (_settingsPanel.Visible)
            _settingsPanel.Bounds = new Rectangle(0, panelTop, Width, panelH);

        _sensorPickerPanel.Visible = _inSensorPicker;
        if (_sensorPickerPanel.Visible)
            _sensorPickerPanel.Bounds = new Rectangle(0, panelTop, Width, panelH);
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
        int hovered = -1;
        for (int i = 0; i < _cardRects.Count; i++)
        {
            if (_cardRects[i].Contains(e.Location))
            {
                hovered = i;
                break;
            }
        }
        if (hovered != _hoveredCardIndex)
        {
            _hoveredCardIndex = hovered;
            Invalidate();
        }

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
        _cardRects.Clear();
        g.DrawRectangle(_borderPen, 0, 0, Width - 1, Height - 1);

        DrawHeader(g, s);
        if (_inSensorPicker || _activeTab == 2)
        {
            DrawFooter(g, s);
            return;
        }

        if (_snap is null) return;

        float y = 78 * s;
        if (NeedsAdminBanner())
        {
            DrawAdminBanner(g, s, y);
            y += 34 * s;
        }

        if (_activeTab == 1)
        {
            DrawCustomSensorsTab(g, s, y);
            DrawFooter(g, s);
            return;
        }

        float rowH = 84 * s;
        float rowGap = 8 * s;

        // 1. CPU
        DrawMetricRow(
            g, s, y, rowH,
            "CPU",
            CleanHardwareName(_snap.CpuName),
            PowerCalculator.FormatWatts(_snap.CpuPowerW),
            _snap.CpuTempC.HasValue ? PowerCalculator.FormatTemp(_snap.CpuTempC, _settings.UseFahrenheit) : null,
            GetTempColor(_snap.CpuTempC),
            _histories.GetValueOrDefault("cpuW"),
            AppleTheme.AccentBlue,
            FormatTempRange(_histories.GetValueOrDefault("cpuC"), _settings.UseFahrenheit));
        y += rowH + rowGap;

        // 2. iGPU
        if (_snap.IgpuName is not null || _snap.IgpuPowerW.HasValue || _snap.IgpuTempC.HasValue)
        {
            DrawMetricRow(
                g, s, y, rowH,
                "iGPU",
                CleanHardwareName(_snap.IgpuName ?? "Integrated GPU"),
                PowerCalculator.FormatWatts(_snap.IgpuPowerW),
                _snap.IgpuTempC.HasValue ? PowerCalculator.FormatTemp(_snap.IgpuTempC, _settings.UseFahrenheit) : null,
                GetTempColor(_snap.IgpuTempC),
                _histories.GetValueOrDefault("igpuW"),
                AppleTheme.TextMuted,
                FormatTempRange(_histories.GetValueOrDefault("igpuC"), _settings.UseFahrenheit));
            y += rowH + rowGap;
        }

        // 3. dGPU (if applicable)
        if (_snap.DgpuName is not null || _snap.DgpuPowerW.HasValue || _snap.DgpuTempC.HasValue)
        {
            DrawMetricRow(
                g, s, y, rowH,
                "dGPU",
                CleanHardwareName(_snap.DgpuName ?? "Discrete GPU"),
                PowerCalculator.FormatWatts(_snap.DgpuPowerW),
                _snap.DgpuTempC.HasValue ? PowerCalculator.FormatTemp(_snap.DgpuTempC, _settings.UseFahrenheit) : null,
                GetTempColor(_snap.DgpuTempC),
                _histories.GetValueOrDefault("dgpuW"),
                AppleTheme.AccentPurple,
                FormatTempRange(_histories.GetValueOrDefault("dgpuC"), _settings.UseFahrenheit));
            y += rowH + rowGap;
        }

        // 4. Battery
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
                ? AppleTheme.AccentGreen
                : _snap.IsDischarging == true
                    ? AppleTheme.AccentBlue
                    : AppleTheme.TextTertiary;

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
            ? AppleTheme.AccentAmber
            : AppleTheme.TextTertiary;

        DrawMetricRow(
            g, s, y, rowH,
            "Wall Power",
            wallSub,
            wallVal,
            wallBadge,
            wallColor,
            _histories.GetValueOrDefault("wallW"),
            AppleTheme.AccentAmber,
            null,
            wallBreakdown: _snap.PowerOnline != false ? _snap : null,
            restBase: restBase);

        DrawFooter(g, s);
    }

    private void DrawHeader(Graphics g, float s)
    {
        float headerTop = 10f * s;
        float headerH = 26f * s;

        if (_inSensorPicker)
        {
            using var pickerTitleFont = PxFont(13.5f, FontStyle.Bold, s);
            int titleX = _backBtn.Right + (int)Math.Round(10 * s);
            var titleRect = new Rectangle(titleX, (int)Math.Round(headerTop), Math.Max(40, _closeBtn.Left - titleX - (int)Math.Round(8 * s)), (int)Math.Round(headerH));
            TextRenderer.DrawText(
                g,
                "System Sensors",
                pickerTitleFont,
                titleRect,
                TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            _badgeRect = RectangleF.Empty;
            return;
        }

        using var titleFont = PxFont(14.5f, FontStyle.Bold, s);
        using var verFont = PxFont(10.5f, FontStyle.Regular, s);
        using var badgeFont = PxFont(9.2f, FontStyle.Bold, s);

        int titleStart = (int)Math.Round(14 * s);
        int headY = (int)Math.Round(headerTop);
        int headH = (int)Math.Round(headerH);

        Size titleSz = TextRenderer.MeasureText(g, "WattMeter", titleFont, Size.Empty, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(
            g,
            "WattMeter",
            titleFont,
            new Rectangle(titleStart, headY, titleSz.Width + 2, headH),
            TextPrimary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        string ver = $"v{AppVersion}";
        int verX = titleStart + titleSz.Width + (int)Math.Round(6 * s);
        Size verSz = TextRenderer.MeasureText(g, ver, verFont, Size.Empty, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(
            g,
            ver,
            verFont,
            new Rectangle(verX, headY + (int)Math.Round(1 * s), verSz.Width + 2, headH),
            AppleTheme.TextTertiary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        bool hasCpu = _snap?.CpuPowerW.HasValue == true || _snap?.CpuTempC.HasValue == true;
        bool hasGpu = _snap?.IgpuPowerW.HasValue == true || _snap?.IgpuTempC.HasValue == true || _snap?.DgpuPowerW.HasValue == true || _snap?.DgpuTempC.HasValue == true;
        string modeLabel = (hasCpu && hasGpu) || (hasCpu && _snap?.IgpuName is null && _snap?.DgpuName is null)
            ? "LIVE"
            : (hasCpu || hasGpu)
                ? "PARTIAL"
                : "WMI";
        Color modeColor = modeLabel == "LIVE"
            ? AppleTheme.AccentGreen
            : modeLabel == "PARTIAL"
                ? AppleTheme.AccentBlue
                : AppleTheme.AccentAmber;

        _badgeTooltip = modeLabel switch
        {
            "LIVE" => "Hardware CPU & GPU sensors active",
            "PARTIAL" => "Some hardware sensors unavailable (check Admin privileges)",
            _ => "WMI battery only — run as Admin for CPU/GPU sensors"
        };

        float pillX = verX + verSz.Width + 8 * s;
        float rightLimit = (_resetBtn.Visible ? _resetBtn.Left : _closeBtn.Left) - 8 * s;
        float maxPillW = rightLimit - pillX;
        float pillH = 18f * s;
        float pillY = headerTop + (headerH - pillH) / 2f;
        _badgeRect = maxPillW > 32 * s
            ? DrawPill(g, s, modeLabel, badgeFont, modeColor, pillX, pillY, maxPillW, pillH)
            : RectangleF.Empty;
    }

    private void DrawCustomSensorsTab(Graphics g, float s, float y)
    {
        IReadOnlyList<CustomSensorConfig> pinned = _settings.GetPinnedSensors();
        int visibleSlots = GetVisibleSlotCount();
        if (pinned.Count == 0)
        {
            using var emptyFont = PxFont(11.5f, FontStyle.Regular, s);
            using var sf = new StringFormat { Alignment = StringAlignment.Center };
            float emptyY = y + visibleSlots * 92f * s * 0.5f - 24f * s;
            g.DrawString(
                "No custom system sensors pinned yet.",
                emptyFont,
                _mutedBrush,
                new RectangleF(18 * s, emptyY, Width - 36 * s, 24 * s),
                sf);
            return;
        }

        float rowH = 84 * s;
        float rowGap = 8 * s;
        int maxStart = Math.Max(0, pinned.Count - visibleSlots);
        int start = Math.Clamp(_sensorsScrollOffset, 0, maxStart);
        int end = Math.Min(pinned.Count, start + visibleSlots);

        for (int i = start; i < end; i++)
        {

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

        if (pinned.Count > visibleSlots)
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
        "Power" => AppleTheme.AccentBlue,
        "Fan" => AppleTheme.AccentGreen,
        "Clock" => AppleTheme.AccentPurple,
        "Throughput" => AppleTheme.AccentAmber,
        _ => AppleTheme.AccentBlueText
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
        var bannerRect = new RectangleF(14 * s, y, Width - 28 * s, 28 * s);
        using var bg = new SolidBrush(AppleTheme.AccentAmberTint);
        using var pen = new Pen(AppleTheme.AccentAmberBorder, 1f);
        using var path = RoundedRect(bannerRect, 12f * s);
        g.FillPath(bg, path);
        g.DrawPath(pen, path);

        using var font = PxFont(10.5f, FontStyle.Regular, s);
        using var textBrush = new SolidBrush(AppleTheme.AccentAmberText);
        g.DrawString("Sensors limited (no Admin)", font, textBrush, bannerRect.X + 10 * s, bannerRect.Y + 6 * s);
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
        float cardX = 14 * s;
        float cardW = Width - cardX * 2;
        var cardRect = new RectangleF(cardX, y, cardW, h);
        int cardIdx = _cardRects.Count;
        _cardRects.Add(cardRect);
        bool hovered = cardIdx == _hoveredCardIndex;

        using (var cardPath = RoundedRect(cardRect, 12f * s))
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

        using var titleFont = PxFont(12.5f, FontStyle.Bold, s);
        using var subFont = PxFont(10.2f, FontStyle.Regular, s);
        using var valFont = PxFont(14.5f, FontStyle.Bold, s);
        using var pillFont = PxFont(10.2f, FontStyle.Bold, s);
        using var statFont = PxFont(9.8f, FontStyle.Regular, s);

        // Row 1: Title + Tabular-like Right Value + Status Pill (all centered on y + 16 * s)
        int row1Y = (int)Math.Round(y + 6 * s);
        int row1H = (int)Math.Round(20 * s);
        float pillH = 19f * s;

        if (!string.IsNullOrEmpty(pillText))
        {
            Size pillSz = TextRenderer.MeasureText(g, pillText, pillFont, Size.Empty, TextFormatFlags.NoPadding);
            float pillW = pillSz.Width + 12 * s;
            float pillX = rightEdge - pillW;
            DrawPill(g, s, pillText, pillFont, pillColor, pillX, y + 6.5f * s, pillW + 2, pillH);

            int valRight = (int)Math.Round(pillX - 6 * s);
            TextRenderer.DrawText(g, primaryValue, valFont, new Rectangle((int)Math.Round(padX), row1Y, Math.Max(20, valRight - (int)Math.Round(padX)), row1H),
                TextPrimary, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, title, titleFont, new Rectangle((int)Math.Round(padX), row1Y, Math.Max(20, valRight - (int)Math.Round(padX) - 70), row1H),
                TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }
        else
        {
            var r1 = new Rectangle((int)Math.Round(padX), row1Y, Math.Max(20, (int)Math.Round(rightEdge - padX)), row1H);
            TextRenderer.DrawText(g, primaryValue, valFont, r1, TextPrimary,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, title, titleFont, new Rectangle(r1.X, r1.Y, Math.Max(20, r1.Width - (int)Math.Round(80 * s)), r1.Height),
                TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }

        // Row 2: Subtitle
        var subRect = new Rectangle((int)Math.Round(padX), (int)Math.Round(y + 26 * s), Math.Max(20, (int)Math.Round(rightEdge - padX)), (int)Math.Round(15 * s));
        TextRenderer.DrawText(g, subtitle, subFont, subRect, TextMuted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        bool hasBar = batteryPercent.HasValue || wallBreakdown is not null;
        if (batteryPercent.HasValue)
        {
            DrawBatteryBar(g, s, padX, y + 42 * s, rightEdge - padX, batteryPercent.Value, pillColor);
        }
        else if (wallBreakdown is not null)
        {
            _wallBarRect = new RectangleF(padX, y + 42 * s, rightEdge - padX, 16 * s);
            DrawWallShareBar(g, s, padX, y + 42 * s, rightEdge - padX, wallBreakdown, restBase);
        }

        // Row 3: Sparkline + Min/Avg/Max (dynamic sparkline width based on stat text length & DPI scale)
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
        TextRenderer.DrawText(g, statText, statFont, statRect, TextMuted,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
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

        Color cCpu = AppleTheme.AccentBlue;
        Color cDgpu = AppleTheme.AccentPurple;
        Color cBase = AppleTheme.TextTertiary;
        Color cChg = AppleTheme.AccentGreen;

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
        using var bgBrush = new SolidBrush(AppleTheme.BgInput);
        using var bgPen = new Pen(AppleTheme.BorderSubtle, 1f);
        using var bgPath = RoundedRect(area, 6f);
        g.FillPath(bgBrush, bgPath);
        g.DrawPath(bgPen, bgPath);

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
        int footerTop = Height - (int)Math.Round(28 * s);
        int footerH = Height - footerTop;
        int margin = (int)Math.Round(14 * s);
        g.DrawLine(_dividerPen, margin, footerTop, Width - margin, footerTop);

        using var footerFont = PxFont(9.8f, FontStyle.Regular, s);
        string unit = _settings.UseFahrenheit ? "°F" : "°C";
        string smooth = _settings.SmoothingEnabled ? "EMA" : "Raw";
        string left = $"Poll {_settings.PollIntervalMs / 1000}s · {smooth} · {unit} · 60s";
        string auto = _autostartCached ? "Autostart: On" : "Autostart: Off";

        var footerRect = new Rectangle(margin, footerTop, Math.Max(20, Width - margin * 2), footerH);
        TextRenderer.DrawText(g, left, footerFont, footerRect, AppleTheme.TextTertiary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, auto, footerFont, footerRect, AppleTheme.TextTertiary,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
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
        null => AppleTheme.TextTertiary,
        >= 85 => AppleTheme.AccentRed,
        >= 68 => AppleTheme.AccentAmber,
        _ => AppleTheme.AccentGreen
    };

    private static RectangleF DrawPill(Graphics g, float s, string text, Font font, Color color, float x, float y, float maxWidth, float? fixedHeight = null)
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
        using var path = RoundedRect(rect, 8f * s);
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

    private static GraphicsPath RoundedRect(RectangleF rect, float radius) =>
        AppleTheme.RoundedRect(rect, radius);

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
}
