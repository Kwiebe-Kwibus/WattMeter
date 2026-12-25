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

    private readonly record struct SparkHitTarget(RectangleF Rect);
    private readonly record struct RemoveHitTarget(RectangleF Rect, string SensorId);

    private TelemetrySnapshot? _snap;
    private AppSettings _settings;
    private Dictionary<string, MetricHistory> _histories = [];
    private readonly Action _onResetStats;
    private readonly Func<bool> _onRestartAsAdmin;
    private readonly Action _onSettingsChangedCallback;
    private DateTime _lastDeactivatedUtc = DateTime.MinValue;
    private bool _autostartCached;

    private readonly ToolTip _toolTip = AppleTheme.CreateToolTip(3000);
    private readonly AppleButton _resetBtn;
    private readonly AppleButton _addSensorBtn;
    private readonly AppleButton _closeBtn;
    private readonly AppleButton _backBtn;
    private readonly AppleButton _elevateBtn;
    private readonly AppleSegmentedControl _tabControl;
    private readonly AppleButton _pickSensorsBtn;
    private readonly SettingsPanel _settingsPanel;
    private readonly SensorPickerPanel _sensorPickerPanel;
    private readonly List<RectangleF> _cardRects = [];
    private readonly List<SparkHitTarget> _sparkTargets = [];
    private readonly List<RemoveHitTarget> _removeTargets = [];
    private int _hoveredCardIndex = -1;
    private int _hoveredSparkIndex = -1;
    private float _hoveredSparkRelX;
    private int _hoveredRemoveIndex = -1;
    private int _activeTab; // 0 = Power, 1 = Sensors, 2 = Settings
    private bool _inSensorPicker;
    private int _pickerReturnTab = 2;
    private int _suppressDeactivateCount;
    private bool _isDisposing;
    private int _sensorsScrollOffset;
    private bool _pendingRepaintAfterAnim;
    private RectangleF _badgeRect;
    private string _badgeTooltip = "";
    private RectangleF _wallBarRect;
    private string _wallBarTooltip = "";

    private IDisposable? _openAnimHandle;
    private long _openAnimStartTs;
    private int _openAnimTargetTop;
    private int _openAnimOffsetPx;

    private readonly Dictionary<string, float> _sensorHoverProgress = new(StringComparer.Ordinal);
    private readonly List<string?> _cardSensorIds = [];
    private IDisposable? _sensorHoverAnimHandle;
    private long _sensorHoverLastTs;

    private static readonly double TargetOpacity = 0.97;

    public static string AppVersion =>
        typeof(FlyoutForm).Assembly.GetName().Version is Version v
            ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}"
            : "0.9.0";

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            if (Application.MessageLoop)
                cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW
            return cp;
        }
    }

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
        _addSensorBtn = CreateHeaderButton("+ Add", "Add or manage system sensors", 0, AppleButtonVariant.Default, () => OpenSensorPicker(returnTab: 1));
        _addSensorBtn.Visible = false;
        _closeBtn = CreateHeaderButton("✕", "Close WattMeter flyout (Esc)", 1, AppleButtonVariant.Ghost, HideFlyout);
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

        _onSettingsChangedCallback = () =>
        {
            _autostartCached = StartupManager.GetCachedAutostartEnabled();
            onSettingsChanged?.Invoke();
            ApplyScaledSize();
            Invalidate();
        };

        _settingsPanel = new SettingsPanel(
            _settings,
            isElevated,
            _onSettingsChangedCallback,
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
            _onSettingsChangedCallback)
        {
            Visible = false
        };

        Controls.AddRange([_resetBtn, _addSensorBtn, _closeBtn, _backBtn, _elevateBtn, _tabControl, _pickSensorsBtn, _settingsPanel, _sensorPickerPanel]);

        float s = ScaleFactor;
        Width = (int)Math.Round(396 * s);
        Height = (int)Math.Round(480 * s);
        LayoutControls(s);

        AppleTheme.AllAnimationsCompleted += OnAllAnimationsCompleted;

        DpiChanged += (_, _) =>
        {
            ApplyScaledSize();
            Invalidate();
        };
        Deactivate += (_, _) =>
        {
            if (!Visible || _isDisposing || Disposing || IsDisposed || _suppressDeactivateCount > 0) return;
            _lastDeactivatedUtc = DateTime.UtcNow;
            HideFlyout();
        };
        MouseMove += OnFormMouseMove;
        MouseDown += OnFormMouseDown;
        MouseLeave += (_, _) =>
        {
            if (!string.IsNullOrEmpty(_toolTip.GetToolTip(this)))
            {
                _toolTip.SetToolTip(this, "");
                if (IsHandleCreated)
                {
                    try { _toolTip.Hide(this); } catch { }
                }
            }
            if (_hoveredCardIndex != -1 || _hoveredSparkIndex != -1 || _hoveredRemoveIndex != -1)
            {
                _hoveredCardIndex = -1;
                _hoveredSparkIndex = -1;
                _hoveredRemoveIndex = -1;
                Cursor = Cursors.Default;
                if (_activeTab == 1 && !_inSensorPicker)
                    SyncSensorHoverAnimation();
                Invalidate();
            }
        };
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
                HideFlyout();
            }
        };
    }

    private void OnAllAnimationsCompleted()
    {
        if (!_pendingRepaintAfterAnim || IsDisposed || !IsHandleCreated) return;
        _pendingRepaintAfterAnim = false;
        try
        {
            BeginInvoke(() =>
            {
                if (!IsDisposed && Visible)
                    Invalidate();
            });
        }
        catch { }
    }

    private void StopOpenAnimation()
    {
        _openAnimHandle?.Dispose();
        _openAnimHandle = null;
    }

    private void HideFormTooltips()
    {
        _settingsPanel.HideTooltips();
        if (!IsHandleCreated) return;
        try { _toolTip.Hide(this); } catch { }
        Control[] headerButtons = [_resetBtn, _addSensorBtn, _closeBtn, _backBtn, _elevateBtn, _pickSensorsBtn];
        foreach (Control btn in headerButtons)
        {
            if (btn.IsHandleCreated)
            {
                try { _toolTip.Hide(btn); } catch { }
            }
        }
    }

    private string? GetHoveredRemovableSensorId() =>
        _activeTab == 1 && !_inSensorPicker && _hoveredCardIndex >= 0 && _hoveredCardIndex < _cardSensorIds.Count
            ? _cardSensorIds[_hoveredCardIndex]
            : null;

    private void StopSensorHoverAnimation()
    {
        _sensorHoverAnimHandle?.Dispose();
        _sensorHoverAnimHandle = null;
    }

    private void SyncSensorHoverAnimation()
    {
        string? targetId = GetHoveredRemovableSensorId();
        if (!AppleTheme.ShouldAnimate())
        {
            StopSensorHoverAnimation();
            _sensorHoverProgress.Clear();
            if (targetId is not null)
                _sensorHoverProgress[targetId] = 1f;
            Invalidate();
            return;
        }

        if (targetId is not null && !_sensorHoverProgress.ContainsKey(targetId))
            _sensorHoverProgress[targetId] = 0f;

        bool needsAnim = false;
        foreach (var kv in _sensorHoverProgress)
        {
            float goal = kv.Key == targetId ? 1f : 0f;
            if (Math.Abs(kv.Value - goal) > 0.001f)
            {
                needsAnim = true;
                break;
            }
        }

        if (!needsAnim)
        {
            StopSensorHoverAnimation();
            return;
        }

        if (_sensorHoverAnimHandle is null)
        {
            _sensorHoverLastTs = System.Diagnostics.Stopwatch.GetTimestamp();
            _sensorHoverAnimHandle = AppleTheme.StartAnimation(this, OnSensorHoverAnimFrame);
        }
    }

    private bool OnSensorHoverAnimFrame()
    {
        if (_isDisposing || Disposing || IsDisposed || !Visible || _activeTab != 1 || _inSensorPicker)
        {
            _sensorHoverAnimHandle = null;
            return false;
        }

        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        float dtSec = (float)(now - _sensorHoverLastTs) / System.Diagnostics.Stopwatch.Frequency;
        _sensorHoverLastTs = now;
        float step = Math.Clamp(dtSec, 0.001f, 0.05f) / 0.15f;

        string? targetId = GetHoveredRemovableSensorId();
        bool stillAnimating = false;
        List<string>? toRemove = null;

        foreach (var key in _sensorHoverProgress.Keys.ToList())
        {
            float current = _sensorHoverProgress[key];
            float goal = key == targetId ? 1f : 0f;
            float next = current < goal
                ? Math.Min(goal, current + step)
                : Math.Max(goal, current - step);

            if (next <= 0.001f && goal == 0f)
            {
                toRemove ??= [];
                toRemove.Add(key);
            }
            else
            {
                _sensorHoverProgress[key] = next;
                if (Math.Abs(next - goal) > 0.001f)
                    stillAnimating = true;
            }
        }

        if (toRemove is not null)
        {
            foreach (string key in toRemove)
                _sensorHoverProgress.Remove(key);
        }

        Invalidate();
        Update();
        if (!stillAnimating)
        {
            _sensorHoverAnimHandle = null;
            return false;
        }
        return true;
    }

    private void HideFlyout()
    {
        StopOpenAnimation();
        StopSensorHoverAnimation();
        _sensorHoverProgress.Clear();
        HideFormTooltips();
        if (_isDisposing || Disposing || IsDisposed) return;
        Hide();
    }

    private void TrySetOpacity(double value)
    {
        if (_isDisposing || Disposing || IsDisposed) return;
        try
        {
            Opacity = value;
        }
        catch (System.ComponentModel.Win32Exception) { }
    }

    public void SwitchTab(int tab)
    {
        if (tab is < 0 or > 2) return;
        if (_activeTab == tab && !_inSensorPicker) return;
        StopSensorHoverAnimation();
        _sensorHoverProgress.Clear();
        HideFormTooltips();
        _inSensorPicker = false;
        _activeTab = tab;
        _tabControl.SelectedIndex = tab;
        _hoveredCardIndex = -1;
        _hoveredSparkIndex = -1;
        _hoveredRemoveIndex = -1;
        _sensorsScrollOffset = 0;
        if (tab is 0 or 1)
        {
            _settings.ActiveFlyoutTab = tab;
            _settings.SaveDeferred();
        }
        if (tab == 2)
        {
            _settingsPanel.UpdatePreviewSnapshot(_snap);
            _settingsPanel.RefreshFromSettings();
        }
        ApplyScaledSize();
        if (Visible) PositionNearTaskbar();
        Invalidate();
    }

    public void ShowSettingsNearTaskbar()
    {
        _inSensorPicker = false;
        _activeTab = 2;
        _tabControl.SelectedIndex = 2;
        _settingsPanel.UpdatePreviewSnapshot(_snap);
        _settingsPanel.RefreshFromSettings();
        ShowNearTaskbar();
    }

    private void OpenSensorPicker(int returnTab)
    {
        StopSensorHoverAnimation();
        _sensorHoverProgress.Clear();
        HideFormTooltips();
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
        {
            _settingsPanel.UpdatePreviewSnapshot(_snap);
            _settingsPanel.RefreshFromSettings();
        }
        ApplyScaledSize();
        Invalidate();
    }

    private void OnFormMouseWheel(object? sender, MouseEventArgs e)
    {
        if (_activeTab != 1) return;
        int total = _settings.GetPinnedSensors().Count;
        int maxOffset = Math.Max(0, total - GetVisibleSensorSlots());
        if (maxOffset <= 0) return;

        int delta = e.Delta > 0 ? -1 : 1;
        int next = Math.Clamp(_sensorsScrollOffset + delta, 0, maxOffset);
        if (next != _sensorsScrollOffset)
        {
            _sensorsScrollOffset = next;
            _hoveredCardIndex = -1;
            _hoveredSparkIndex = -1;
            _hoveredRemoveIndex = -1;
            SyncSensorHoverAnimation();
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

    private int GetComponentCardCount() =>
        _snap is null
            ? 2
            : 1 + (_snap.HasBattery ? 1 : 0)
                + (_snap.IgpuName is not null || _snap.IgpuPowerW.HasValue || _snap.IgpuTempC.HasValue ? 1 : 0)
                + (_snap.DgpuName is not null || _snap.DgpuPowerW.HasValue || _snap.DgpuTempC.HasValue ? 1 : 0);

    private int GetContentBaseHeight() => Math.Max(372, 120 + GetComponentCardCount() * 84);
    private int GetVisibleSensorSlots() => Math.Max(4, GetContentBaseHeight() / 84);

    private void ApplyScaledSize(float? explicitScale = null)
    {
        float s = explicitScale ?? ScaleFactor;
        int bannerH = NeedsAdminBanner() ? 34 : 0;
        int tabBarH = 34;
        int contentH = GetContentBaseHeight();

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
        int addW = (int)Math.Round(56 * s);
        int backW = (int)Math.Round(64 * s);

        _closeBtn.Bounds = new Rectangle(Width - margin - closeW, btnY, closeW, btnH);
        _resetBtn.Bounds = new Rectangle(_closeBtn.Left - gap - resetW, btnY, resetW, btnH);
        _backBtn.Bounds = new Rectangle(margin, btnY, backW, btnH);

        int pinnedCount = _settings.GetPinnedSensors().Count;
        bool showAddBtn = !_inSensorPicker && _activeTab == 1 && pinnedCount > 0;
        _addSensorBtn.Visible = showAddBtn;
        if (showAddBtn)
            _addSensorBtn.Bounds = new Rectangle(_resetBtn.Left - gap - addW, btnY, addW, btnH);

        _backBtn.Visible = _inSensorPicker;
        _resetBtn.Visible = !_inSensorPicker && _activeTab != 2;
        _tabControl.Visible = !_inSensorPicker;

        int tabY = (int)Math.Round(42 * s);
        int tabH = (int)Math.Round(28 * s);
        _tabControl.Bounds = new Rectangle(margin, tabY, Width - margin * 2, tabH);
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
            float contentH = GetContentBaseHeight() * s;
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

        int panelX = 1;
        int panelW = Math.Max(1, Width - 2);
        _settingsPanel.Visible = !_inSensorPicker && _activeTab == 2;
        if (_settingsPanel.Visible)
            _settingsPanel.Bounds = new Rectangle(panelX, panelTop, panelW, panelH);

        _sensorPickerPanel.Visible = _inSensorPicker;
        if (_sensorPickerPanel.Visible)
            _sensorPickerPanel.Bounds = new Rectangle(panelX, panelTop, panelW, panelH);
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
        if (!Application.MessageLoop)
            return;

        try
        {
            int dark = 1; // DWMWA_USE_IMMERSIVE_DARK_MODE
            DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
            int corner = 2; // DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND
            DwmSetWindowAttribute(Handle, 33, ref corner, sizeof(int));
            int borderColor = 0x0036363A; // DWMWA_BORDER_COLOR (COLORREF BGR)
            DwmSetWindowAttribute(Handle, 34, ref borderColor, sizeof(int));
            int backdrop = 3; // DWMWA_SYSTEMBACKDROP_TYPE = DWMSBT_TRANSIENTWINDOW (Acrylic)
            DwmSetWindowAttribute(Handle, 38, ref backdrop, sizeof(int));
        }
        catch { }
    }

    public void UpdateData(TelemetrySnapshot snap, AppSettings settings, Dictionary<string, MetricHistory> histories)
    {
        _snap = snap;
        _settings = settings;
        _histories = histories;

        UpdateAccessibleSummary(snap);
        if (_activeTab == 2 && !_inSensorPicker)
            _settingsPanel.UpdatePreviewSnapshot(snap);

        int prevW = Width;
        int prevH = Height;
        ApplyScaledSize();
        if ((Width != prevW || Height != prevH) && Visible && _openAnimHandle is null)
            PositionNearTaskbar();

        if (!Visible) return;
        if (AppleTheme.HasActiveAnimations)
        {
            _pendingRepaintAfterAnim = true;
            return;
        }
        Invalidate();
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
            HideFlyout();
            return;
        }
        if (ShouldSuppressToggleAfterDeactivate(_lastDeactivatedUtc, DateTime.UtcNow))
            return;

        ShowNearTaskbar();
    }

    public void ShowNearTaskbar()
    {
        bool wasHidden = !Visible;
        _autostartCached = StartupManager.GetCachedAutostartEnabled();
        float targetScale = GetCursorMonitorScaleFactor();
        ApplyScaledSize(targetScale);
        PositionNearTaskbar(targetScale);

        if (wasHidden && AppleTheme.ShouldAnimate())
        {
            StopOpenAnimation();
            _openAnimTargetTop = Top;
            _openAnimOffsetPx = Math.Max(4, (int)Math.Round(8 * targetScale));
            TrySetOpacity(0.0);
            Top = _openAnimTargetTop + _openAnimOffsetPx;
            Show();
            ApplyScaledSize();
            PositionNearTaskbar();
            _openAnimTargetTop = Top;
            Top = _openAnimTargetTop + _openAnimOffsetPx;
            _openAnimStartTs = System.Diagnostics.Stopwatch.GetTimestamp();
            _openAnimHandle = AppleTheme.StartAnimation(this, OnOpenAnimFrame);
        }
        else
        {
            TrySetOpacity(TargetOpacity);
            if (!Visible) Show();
            ApplyScaledSize();
            PositionNearTaskbar();
        }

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

    private bool OnOpenAnimFrame()
    {
        if (_isDisposing || Disposing || IsDisposed || !Visible)
        {
            _openAnimHandle = null;
            return false;
        }

        double elapsedMs = (double)(System.Diagnostics.Stopwatch.GetTimestamp() - _openAnimStartTs) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        double t = elapsedMs / 130.0;
        if (t >= 1.0)
        {
            TrySetOpacity(TargetOpacity);
            Top = _openAnimTargetTop;
            _openAnimHandle = null;
            return false;
        }

        double eased = AppleTheme.EaseOutCubic(t);
        TrySetOpacity(TargetOpacity * eased);
        Top = _openAnimTargetTop + (int)Math.Round(_openAnimOffsetPx * (1.0 - eased));
        return true;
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
        int hoveredCard = -1;
        for (int i = 0; i < _cardRects.Count; i++)
        {
            if (_cardRects[i].Contains(e.Location))
            {
                hoveredCard = i;
                break;
            }
        }

        int hoveredSpark = -1;
        float relX = 0f;
        for (int i = 0; i < _sparkTargets.Count; i++)
        {
            RectangleF sr = _sparkTargets[i].Rect;
            if (sr.Contains(e.Location))
            {
                hoveredSpark = i;
                relX = Math.Clamp((e.X - sr.X) / Math.Max(1f, sr.Width), 0f, 1f);
                break;
            }
        }

        int hoveredRemove = -1;
        for (int i = 0; i < _removeTargets.Count; i++)
        {
            if (_removeTargets[i].Rect.Contains(e.Location))
            {
                hoveredRemove = i;
                break;
            }
        }

        bool cardChanged = hoveredCard != _hoveredCardIndex;
        bool needsPaint = cardChanged
                       || hoveredSpark != _hoveredSparkIndex
                       || (hoveredSpark != -1 && Math.Abs(relX - _hoveredSparkRelX) > 0.01f)
                       || hoveredRemove != _hoveredRemoveIndex;

        _hoveredCardIndex = hoveredCard;
        _hoveredSparkIndex = hoveredSpark;
        _hoveredSparkRelX = relX;
        _hoveredRemoveIndex = hoveredRemove;
        Cursor = hoveredRemove != -1 ? Cursors.Hand : Cursors.Default;

        if (cardChanged && _activeTab == 1 && !_inSensorPicker)
            SyncSensorHoverAnimation();

        if (needsPaint)
            Invalidate();

        string tip = "";
        if (_badgeRect.Contains(e.Location))
            tip = _badgeTooltip;
        else if (_wallBarRect.Contains(e.Location))
            tip = _wallBarTooltip;
        else if (hoveredRemove != -1)
            tip = "Unpin sensor";

        if (_toolTip.GetToolTip(this) != tip)
        {
            _toolTip.SetToolTip(this, tip);
            if (tip.Length == 0 && IsHandleCreated)
            {
                try { _toolTip.Hide(this); } catch { }
            }
        }
    }

    private void OnFormMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || _activeTab != 1 || _inSensorPicker) return;

        for (int i = 0; i < _removeTargets.Count; i++)
        {
            if (!_removeTargets[i].Rect.Contains(e.Location)) continue;
            string removeId = _removeTargets[i].SensorId;
            _sensorHoverProgress.Remove(removeId);
            var remaining = _settings.GetPinnedSensors().Where(s => s.Id != removeId).ToList();
            _settings.SetPinnedSensors(remaining);
            _settings.SaveDeferred();
            _hoveredRemoveIndex = -1;
            _hoveredSparkIndex = -1;
            _hoveredCardIndex = -1;
            SyncSensorHoverAnimation();
            _onSettingsChangedCallback();
            return;
        }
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
        _cardSensorIds.Clear();
        _sparkTargets.Clear();
        _removeTargets.Clear();
        g.DrawRectangle(AppleTheme.GetPen(AppleTheme.BorderStrong, 1f), 0, 0, Width - 1, Height - 1);

        int rightActionLeft = _addSensorBtn.Visible
            ? _addSensorBtn.Left
            : (_resetBtn.Visible ? _resetBtn.Left : _closeBtn.Left);
        _badgeRect = TelemetryCardRenderer.DrawHeader(
            g, s, _inSensorPicker,
            _backBtn.Right, rightActionLeft, _closeBtn.Left,
            AppVersion, _snap, out _badgeTooltip);

        if (_inSensorPicker || _activeTab == 2)
        {
            TelemetryCardRenderer.DrawFooter(g, s, Width, Height, _settings, _autostartCached);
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
            TelemetryCardRenderer.DrawFooter(g, s, Width, Height, _settings, _autostartCached);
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
            TelemetryCardRenderer.DrawFooter(g, s, Width, Height, _settings, _autostartCached);
            return;
        }

        // 1. Hero Summary Card (Wall Power on AC/Desktop, System Power on Battery)
        double restBase = _settings.EffectiveRestOfSystemWatts(_snap.HasBattery);
        bool onBattery = _snap.PowerOnline == false;
        string heroTitle = onBattery ? "System Power" : "Wall Power";
        string wallPrefix = !_snap.HasBattery ? "Desktop · " : "";
        string heroSub = onBattery
            ? "Unplugged (Running on battery)"
            : _snap.WallPowerIsEstimated
                ? string.Create(CultureInfo.InvariantCulture, $"{wallPrefix}Est. {_settings.AdapterEfficiency * 100:F0}% eff · +{restBase:F0}W base")
                : _snap.HardwareWallPowerW.HasValue
                    ? "Hardware ACPI Power Meter"
                    : "Plugged in";
        string heroVal = onBattery
            ? PowerCalculator.FormatWatts(_snap.TotalSystemPowerW ?? _snap.BatteryPowerW)
            : PowerCalculator.FormatWatts(_snap.WallPowerW, estimated: _snap.WallPowerIsEstimated);
        string? heroBadge = onBattery ? "BAT" : "AC";
        Color heroColor = onBattery ? AppleTheme.AccentBlue : AppleTheme.AccentAmber;
        MetricHistory? heroHist = onBattery
            ? _histories.GetValueOrDefault("sysW") ?? _histories.GetValueOrDefault("battW")
            : _histories.GetValueOrDefault("wallW");

        float heroH = 112 * s;
        float rowH = 76 * s;
        float rowGap = 8 * s;
        int heroIdx = _cardRects.Count;
        float? heroScrub = _hoveredSparkIndex == heroIdx ? _hoveredSparkRelX : null;

        RectangleF heroRect = TelemetryCardRenderer.DrawHeroPowerCard(
            g, s, Width, y, heroH, heroIdx == _hoveredCardIndex,
            heroTitle, heroSub, heroVal, heroBadge, heroColor,
            heroHist, heroColor,
            onBattery ? null : _snap, restBase,
            heroScrub,
            out RectangleF heroSparkRect,
            out _wallBarRect,
            out _wallBarTooltip);
        _cardRects.Add(heroRect);
        _cardSensorIds.Add(null);
        _sparkTargets.Add(new SparkHitTarget(heroSparkRect));
        y += heroH + rowGap;

        // 2. CPU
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

        // 3. iGPU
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

        // 4. dGPU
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

        // 5. Battery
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
        }

        TelemetryCardRenderer.DrawFooter(g, s, Width, Height, _settings, _autostartCached);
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
        string? statsOverride = null,
        string? customSensorType = null,
        string? removableSensorId = null)
    {
        int cardIdx = _cardRects.Count;
        bool hovered = cardIdx == _hoveredCardIndex;
        float? scrubRelX = _hoveredSparkIndex == cardIdx ? _hoveredSparkRelX : null;
        float rawRemove = removableSensorId is not null && _sensorHoverProgress.TryGetValue(removableSensorId, out float rp) ? rp : 0f;
        float easedRemove = rawRemove > 0f ? (float)AppleTheme.EaseOutCubic(rawRemove) : 0f;
        int removeSlot = _removeTargets.Count;
        bool removeHovered = easedRemove > 0.05f && _hoveredRemoveIndex == removeSlot;

        RectangleF rect = TelemetryCardRenderer.DrawMetricRow(
            g, s, Width, y, h, hovered,
            title, subtitle, primaryValue, pillText, pillColor,
            history, sparkColor, extraStat,
            scrubRelX,
            out RectangleF sparkRect,
            out RectangleF removeRect,
            signedStats, batteryPercent, statsOverride,
            customSensorType, _settings.UseFahrenheit,
            easedRemove, removeHovered);

        _cardRects.Add(rect);
        _cardSensorIds.Add(removableSensorId);
        _sparkTargets.Add(new SparkHitTarget(sparkRect));
        if (removableSensorId is not null && !removeRect.IsEmpty)
            _removeTargets.Add(new RemoveHitTarget(removeRect, removableSensorId));
    }

    private void DrawCustomSensorsTab(Graphics g, float s, float y)
    {
        IReadOnlyList<CustomSensorConfig> pinned = _settings.GetPinnedSensors();
        int visibleSlots = GetVisibleSensorSlots();
        if (pinned.Count == 0)
        {
            Font emptyFont = AppleTheme.GetFont(11.5f, FontStyle.Regular, s);
            float emptyY = y + GetContentBaseHeight() * s * 0.5f - 24f * s;
            TextRenderer.DrawText(
                g,
                "No custom system sensors pinned yet.",
                emptyFont,
                new Rectangle((int)Math.Round(18 * s), (int)Math.Round(emptyY), Width - (int)Math.Round(36 * s), (int)Math.Round(24 * s)),
                AppleTheme.TextMuted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            return;
        }

        float rowH = 76 * s;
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
                statsOverride: stats,
                customSensorType: sensorType,
                removableSensorId: cfg.Id);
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
        _isDisposing = true;
        if (disposing)
        {
            AppleTheme.AllAnimationsCompleted -= OnAllAnimationsCompleted;
            StopOpenAnimation();
            StopSensorHoverAnimation();
            _toolTip.Dispose();
        }
        base.Dispose(disposing);
    }
}
