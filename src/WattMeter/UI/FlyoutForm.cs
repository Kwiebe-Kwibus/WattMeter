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

    private readonly Pen _borderPen = new(AppleTheme.BorderStrong, 1f);
    private readonly Pen _dividerPen = new(AppleTheme.DividerRow, 1f);
    private readonly SolidBrush _mutedBrush = new(AppleTheme.TextMuted);

    public static string AppVersion =>
        typeof(FlyoutForm).Assembly.GetName().Version is Version v
            ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}"
            : "0.9.0";

    public FlyoutForm(
        AppSettings settings,
        Action onResetStats,
        Func<bool> onRestartAsAdmin,
        bool isElevated = false,
        Func<IReadOnlyList<DiscoveredSensorInfo>>? discoverSensors = null,
        Action? onSettingsChanged = null)
    {
        _settings = settings;
        _activeTab = settings.ActiveFlyoutTab is 0 or 1 ? settings.ActiveFlyoutTab : 0;
        _onResetStats = onResetStats;
        _onRestartAsAdmin = onRestartAsAdmin;
        _autostartCached = StartupManager.GetCachedAutostartEnabled();

        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = AppleTheme.BgWindow;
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
            _autostartCached = StartupManager.GetCachedAutostartEnabled();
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
        bool next = StartupManager.GetCachedAutostartEnabled();
        if (_autostartCached == next) return;
        _autostartCached = next;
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
        _autostartCached = StartupManager.GetCachedAutostartEnabled();
        float targetScale = GetCursorMonitorScaleFactor();
        ApplyScaledSize(targetScale);
        PositionNearTaskbar(targetScale);
        if (!Visible) Show();
        ApplyScaledSize();
        PositionNearTaskbar();
        Activate();
        Invalidate();

        _ = Task.Run(() =>
        {
            bool prev = _autostartCached;
            bool curr = StartupManager.RefreshAutostartCache();
            if (curr != prev && !IsDisposed && IsHandleCreated)
            {
                try
                {
                    BeginInvoke(() =>
                    {
                        _autostartCached = curr;
                        if (_activeTab == 2 && !_inSensorPicker)
                            _settingsPanel.RefreshFromSettings();
                        Invalidate();
                    });
                }
                catch { }
            }
        });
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

        _badgeRect = TelemetryCardRenderer.DrawHeader(
            g, s, Width, _inSensorPicker,
            _backBtn.Right, _resetBtn.Left, _resetBtn.Visible, _closeBtn.Left,
            AppVersion, _snap, out _badgeTooltip);

        if (_inSensorPicker || _activeTab == 2)
        {
            TelemetryCardRenderer.DrawFooter(g, s, Width, Height, _dividerPen, _settings, _autostartCached);
            return;
        }

        if (_snap is null)
        {
            Font loadingFont = AppleTheme.GetFont(11.5f, FontStyle.Regular, s);
            TextRenderer.DrawText(
                g,
                "Reading hardware sensors...",
                loadingFont,
                new Rectangle(0, (int)Math.Round(78 * s), Width, Math.Max(40, Height - (int)Math.Round(108 * s))),
                AppleTheme.TextMuted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            TelemetryCardRenderer.DrawFooter(g, s, Width, Height, _dividerPen, _settings, _autostartCached);
            return;
        }

        float y = 78 * s;
        if (NeedsAdminBanner())
        {
            TelemetryCardRenderer.DrawAdminBanner(g, s, Width, y);
            y += 34 * s;
        }

        if (_activeTab == 1)
        {
            DrawCustomSensorsTab(g, s, y);
            TelemetryCardRenderer.DrawFooter(g, s, Width, Height, _dividerPen, _settings, _autostartCached);
            return;
        }

        float rowH = 84 * s;
        float rowGap = 8 * s;

        AddCard(g, s, y, rowH,
            "CPU",
            TelemetryCardRenderer.CleanHardwareName(_snap.CpuName),
            PowerCalculator.FormatWatts(_snap.CpuPowerW),
            _snap.CpuTempC.HasValue ? PowerCalculator.FormatTemp(_snap.CpuTempC, _settings.UseFahrenheit) : null,
            TelemetryCardRenderer.GetTempColor(_snap.CpuTempC),
            _histories.GetValueOrDefault("cpuW"),
            AppleTheme.AccentBlue,
            TelemetryCardRenderer.FormatTempRange(_histories.GetValueOrDefault("cpuC"), _settings.UseFahrenheit));
        y += rowH + rowGap;

        if (_snap.IgpuName is not null || _snap.IgpuPowerW.HasValue || _snap.IgpuTempC.HasValue)
        {
            AddCard(g, s, y, rowH,
                "iGPU",
                TelemetryCardRenderer.CleanHardwareName(_snap.IgpuName ?? "Integrated GPU"),
                PowerCalculator.FormatWatts(_snap.IgpuPowerW),
                _snap.IgpuTempC.HasValue ? PowerCalculator.FormatTemp(_snap.IgpuTempC, _settings.UseFahrenheit) : null,
                TelemetryCardRenderer.GetTempColor(_snap.IgpuTempC),
                _histories.GetValueOrDefault("igpuW"),
                AppleTheme.TextMuted,
                TelemetryCardRenderer.FormatTempRange(_histories.GetValueOrDefault("igpuC"), _settings.UseFahrenheit));
            y += rowH + rowGap;
        }

        if (_snap.DgpuName is not null || _snap.DgpuPowerW.HasValue || _snap.DgpuTempC.HasValue)
        {
            AddCard(g, s, y, rowH,
                "dGPU",
                TelemetryCardRenderer.CleanHardwareName(_snap.DgpuName ?? "Discrete GPU"),
                PowerCalculator.FormatWatts(_snap.DgpuPowerW),
                _snap.DgpuTempC.HasValue ? PowerCalculator.FormatTemp(_snap.DgpuTempC, _settings.UseFahrenheit) : null,
                TelemetryCardRenderer.GetTempColor(_snap.DgpuTempC),
                _histories.GetValueOrDefault("dgpuW"),
                AppleTheme.AccentPurple,
                TelemetryCardRenderer.FormatTempRange(_histories.GetValueOrDefault("dgpuC"), _settings.UseFahrenheit));
            y += rowH + rowGap;
        }

        if (_snap.HasBattery)
        {
            string battSub = _snap.IsCharging == true
                ? $"Charging · {TelemetryCardRenderer.FormatBattMeta(_snap)}"
                : _snap.IsDischarging == true
                    ? $"Draining · {TelemetryCardRenderer.FormatBattMeta(_snap)}"
                    : $"Idle · {TelemetryCardRenderer.FormatBattMeta(_snap)}";
            string battVal = PowerCalculator.FormatWatts(_snap.BatteryPowerW, signed: true);
            string? battBadge = _snap.BatteryChargePercent.HasValue
                ? $"{_snap.BatteryChargePercent.Value:F0}%"
                : null;
            Color battColor = _snap.IsCharging == true
                ? AppleTheme.AccentGreen
                : _snap.IsDischarging == true
                    ? AppleTheme.AccentBlue
                    : AppleTheme.TextTertiary;

            AddCard(g, s, y, rowH,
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

        AddCard(g, s, y, rowH,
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

        TelemetryCardRenderer.DrawFooter(g, s, Width, Height, _dividerPen, _settings, _autostartCached);
    }

    private void AddCard(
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
        bool hovered = _cardRects.Count == _hoveredCardIndex;
        RectangleF rect = TelemetryCardRenderer.DrawMetricRow(
            g, s, Width, y, h, hovered, _mutedBrush,
            title, subtitle, primaryValue, pillText, pillColor,
            history, sparkColor, extraStat,
            out RectangleF barRect, out string barTip,
            signedStats, batteryPercent, wallBreakdown, restBase, statsOverride);
        _cardRects.Add(rect);
        if (!barRect.IsEmpty)
        {
            _wallBarRect = barRect;
            _wallBarTooltip = barTip;
        }
    }

    private void DrawCustomSensorsTab(Graphics g, float s, float y)
    {
        IReadOnlyList<CustomSensorConfig> pinned = _settings.GetPinnedSensors();
        int visibleSlots = GetVisibleSlotCount();
        if (pinned.Count == 0)
        {
            Font emptyFont = AppleTheme.GetFont(11.5f, FontStyle.Regular, s);
            float emptyY = y + visibleSlots * 92f * s * 0.5f - 24f * s;
            TextRenderer.DrawText(
                g,
                "No custom system sensors pinned yet.",
                emptyFont,
                new Rectangle((int)Math.Round(18 * s), (int)Math.Round(emptyY), Width - (int)Math.Round(36 * s), (int)Math.Round(24 * s)),
                AppleTheme.TextMuted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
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
            string hwName = TelemetryCardRenderer.CleanHardwareName(reading?.HardwareName ?? cfg.HardwareName);
            string label = string.IsNullOrWhiteSpace(cfg.Label) ? (reading?.Label ?? cfg.Id) : cfg.Label;
            string valText = PowerCalculator.FormatSensorValue(reading?.Value, sensorType, _settings.UseFahrenheit);
            MetricHistory? hist = _histories.GetValueOrDefault("custom:" + cfg.Id);
            Color accent = TelemetryCardRenderer.GetCustomSensorColor(sensorType, reading?.Value);
            string stats = TelemetryCardRenderer.FormatCustomHistoryStats(hist, sensorType, _settings.UseFahrenheit);

            AddCard(g, s, y, rowH,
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
            Font hintFont = AppleTheme.GetFont(8.8f, FontStyle.Regular, s);
            TextRenderer.DrawText(
                g,
                $"Scroll ({start + 1}–{end} of {pinned.Count})",
                hintFont,
                new Rectangle((int)Math.Round(14 * s), Height - (int)Math.Round(44 * s), Width - (int)Math.Round(28 * s), (int)Math.Round(14 * s)),
                AppleTheme.TextMuted,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _toolTip.Dispose();
            _borderPen.Dispose();
            _dividerPen.Dispose();
            _mutedBrush.Dispose();
        }
        base.Dispose(disposing);
    }
}
