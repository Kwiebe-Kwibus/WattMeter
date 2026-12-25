using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace WattMeter;

public sealed class SettingsPanel : Control
{
    [DllImport("user32.dll")]
    private static extern IntPtr BeginDeferWindowPos(int nNumWindows);

    [DllImport("user32.dll")]
    private static extern IntPtr DeferWindowPos(IntPtr hWinPosInfo, IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EndDeferWindowPos(IntPtr hWinPosInfo);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint RDW_UPDATENOW = 0x0100;
    private const uint RDW_ALLCHILDREN = 0x0080;

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.Style |= 0x02000000; // WS_CLIPCHILDREN
            return cp;
        }
    }

    private sealed record MetricChoice(TrayMetric Value, string Label, string? CustomSensorId = null)
    {
        public override string ToString() => Label;
    }

    private sealed record RowInfo(string Label, int Y, int Height, bool IsLastInCard, Control? PrimaryControl, string? Tooltip = null);
    private sealed record SectionHeader(string Title, int Y);

    private static readonly MetricChoice[] MetricChoices =
    [
        new(TrayMetric.SystemWatts, "System Power (W)"),
        new(TrayMetric.BatteryWatts, "Battery Drain / Gain (±W)"),
        new(TrayMetric.WallWatts, "Wall Power (W)"),
        new(TrayMetric.CpuWatts, "CPU Power (W)"),
        new(TrayMetric.GpuWatts, "GPU Power (dGPU / iGPU W)"),
        new(TrayMetric.IgpuWatts, "iGPU Power (W)"),
        new(TrayMetric.DgpuWatts, "dGPU Power (W)"),
        new(TrayMetric.CpuTemp, "CPU Temperature (°)"),
        new(TrayMetric.GpuTemp, "GPU Temperature (°)"),
        new(TrayMetric.BatteryPercent, "Battery Charge (%)"),
        new(TrayMetric.None, "Blank / Hide Line")
    ];

    private static readonly TelemetrySnapshot SamplePreviewSnapshot = new()
    {
        CpuPowerW = 18.4,
        CpuTempC = 64,
        IgpuPowerW = 2.1,
        IgpuTempC = 58,
        TotalSystemPowerW = 28.5,
        WallPowerW = 32.4,
        WallPowerIsEstimated = true,
        HasBattery = true,
        BatteryChargePercent = 84,
        BatteryPowerW = -18.0
    };

    private readonly AppSettings _settings;
    private readonly bool _isElevated;
    private readonly Action _onSettingsChanged;
    private readonly Action _onOpenSensorPicker;
    private readonly Func<bool> _onRestartElevated;
    private readonly Action<bool> _onSuppressDeactivate;

    private readonly AppleDropdown _topDrop;
    private readonly AppleDropdown _bottomDrop;
    private readonly AppleToggleSwitch _hideUnitsToggle;
    private readonly AppleToggleSwitch _transparentToggle;
    private readonly AppleToggleSwitch _condensedFontToggle;
    private readonly AppleToggleSwitch _microBarToggle;
    private readonly AppleButton _manageSensorsBtn;
    private readonly AppleSegmentedControl _pollSeg;
    private readonly AppleSegmentedControl _unitSeg;
    private readonly AppleToggleSwitch _smoothToggle;
    private readonly AppleToggleSwitch _autostartToggle;
    private readonly AppleStepper _efficiencyStepper;
    private readonly AppleToggleSwitch _autoRestToggle;
    private readonly AppleStepper _restStepper;

    private readonly OverlayScrollbar _scrollbar = new();
    private readonly ToolTip _toolTip = AppleTheme.CreateToolTip(3000);
    private string _activeRowTooltip = "";
    private readonly List<(RectangleF Rect, int RowCount)> _cards = [];
    private readonly List<RowInfo> _rows = [];
    private readonly List<SectionHeader> _headers = [];
    private RectangleF _previewAreaRect;
    private TelemetrySnapshot? _previewSnap;
    private Bitmap? _previewDark;
    private Bitmap? _previewLight;
    private int _previewCacheKey;
    private bool _loading;

    public SettingsPanel(
        AppSettings settings,
        bool isElevated,
        Action onSettingsChanged,
        Action onOpenSensorPicker,
        Func<bool> onRestartElevated,
        Action<bool> onSuppressDeactivate)
    {
        _settings = settings;
        _isElevated = isElevated;
        _onSettingsChanged = onSettingsChanged;
        _onOpenSensorPicker = onOpenSensorPicker;
        _onRestartElevated = onRestartElevated;
        _onSuppressDeactivate = onSuppressDeactivate;

        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = AppleTheme.BgWindow;

        _topDrop = new AppleDropdown { AccessibleName = "Tray icon top line metric" };
        _bottomDrop = new AppleDropdown { AccessibleName = "Tray icon bottom line metric" };
        _topDrop.MenuOpened += (_, _) => _onSuppressDeactivate(true);
        _topDrop.MenuClosed += (_, _) => _onSuppressDeactivate(false);
        _bottomDrop.MenuOpened += (_, _) => _onSuppressDeactivate(true);
        _bottomDrop.MenuClosed += (_, _) => _onSuppressDeactivate(false);
        _topDrop.SelectedIndexChanged += (_, _) => ApplyTrayMetrics();
        _bottomDrop.SelectedIndexChanged += (_, _) => ApplyTrayMetrics();

        _hideUnitsToggle = new AppleToggleSwitch { AccessibleName = "Hide unit suffixes in tray" };
        _hideUnitsToggle.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            _settings.HideTrayUnits = _hideUnitsToggle.Checked;
            InvalidatePreview();
            SaveAndNotify();
        };

        _transparentToggle = new AppleToggleSwitch { AccessibleName = "Transparent tray background" };
        _transparentToggle.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            _settings.TransparentTrayIcon = _transparentToggle.Checked;
            InvalidatePreview();
            SaveAndNotify();
        };

        _condensedFontToggle = new AppleToggleSwitch { AccessibleName = "Use narrow condensed digits in tray icon" };
        _condensedFontToggle.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            _settings.CondensedTrayFont = _condensedFontToggle.Checked;
            InvalidatePreview();
            SaveAndNotify();
        };

        _microBarToggle = new AppleToggleSwitch { AccessibleName = "Single-value status bar in tray" };
        _microBarToggle.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            _settings.ShowTrayMicroBar = _microBarToggle.Checked;
            InvalidatePreview();
            SaveAndNotify();
        };

        _manageSensorsBtn = new AppleButton
        {
            Text = "Manage ›",
            Variant = AppleButtonVariant.Default,
            AccessibleName = "Manage custom system sensors"
        };
        _manageSensorsBtn.Click += (_, _) => _onOpenSensorPicker();

        _pollSeg = new AppleSegmentedControl { AccessibleName = "Sensor polling interval" };
        _pollSeg.SetSegments("1s", "2s", "5s");
        _pollSeg.SelectedIndexChanged += (_, _) =>
        {
            if (_loading) return;
            _settings.PollIntervalMs = _pollSeg.SelectedIndex switch { 0 => 1000, 2 => 5000, _ => 2000 };
            SaveAndNotify();
        };

        _unitSeg = new AppleSegmentedControl { AccessibleName = "Temperature unit" };
        _unitSeg.SetSegments("°C", "°F");
        _unitSeg.SelectedIndexChanged += (_, _) =>
        {
            if (_loading) return;
            _settings.UseFahrenheit = _unitSeg.SelectedIndex == 1;
            InvalidatePreview();
            SaveAndNotify();
        };

        _smoothToggle = new AppleToggleSwitch { AccessibleName = "Smooth readings (3-sample EMA)" };
        _smoothToggle.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            _settings.SmoothingEnabled = _smoothToggle.Checked;
            SaveAndNotify();
        };

        _autostartToggle = new AppleToggleSwitch { AccessibleName = "Start with Windows without UAC" };
        _autostartToggle.CheckedChanged += (_, _) => OnAutostartToggled();

        _efficiencyStepper = new AppleStepper
        {
            Minimum = 50,
            Maximum = 100,
            Step = 1,
            Suffix = "%",
            AccessibleName = "Adapter efficiency percentage"
        };
        _efficiencyStepper.ValueChanged += (_, _) =>
        {
            if (_loading) return;
            _settings.AdapterEfficiency = _efficiencyStepper.Value / 100.0;
            SaveAndNotify();
        };

        _autoRestToggle = new AppleToggleSwitch { AccessibleName = "Auto system base power" };
        _autoRestToggle.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            _settings.RestOfSystemWatts = _autoRestToggle.Checked ? null : (_restStepper?.Value ?? 8.0);
            LayoutRows();
            SaveAndNotify();
        };

        _restStepper = new AppleStepper
        {
            Minimum = 0,
            Maximum = 150,
            Step = 1,
            Suffix = "W",
            AccessibleName = "System base power in watts"
        };
        _restStepper.ValueChanged += (_, _) =>
        {
            if (_loading || _autoRestToggle.Checked) return;
            _settings.RestOfSystemWatts = _restStepper.Value;
            SaveAndNotify();
        };

        Controls.AddRange([
            _topDrop, _bottomDrop, _hideUnitsToggle, _transparentToggle,
            _condensedFontToggle, _microBarToggle,
            _manageSensorsBtn, _pollSeg, _unitSeg, _smoothToggle,
            _autostartToggle, _efficiencyStepper, _autoRestToggle, _restStepper
        ]);
        foreach (Control child in Controls)
            child.BackColor = AppleTheme.BgCard;

        _toolTip.SetToolTip(_hideUnitsToggle, "Hide W and ° suffixes in the tray icon for larger digits");
        _toolTip.SetToolTip(_transparentToggle, "Remove the dark tile behind the tray icon so numbers fill the full icon");
        _toolTip.SetToolTip(_condensedFontToggle, "Use a tall, narrow font so 3-digit tray numbers (e.g. 145W) stay easier to read");
        _toolTip.SetToolTip(_microBarToggle, "Show a thin CPU temp or battery bar along the bottom edge when showing only one tray value");
        _toolTip.SetToolTip(_smoothToggle, "Apply a 3-sample exponential moving average to reduce sensor jitter");
        _toolTip.SetToolTip(_efficiencyStepper, "AC adapter efficiency used when estimating wall power draw");
        _toolTip.SetToolTip(_autoRestToggle, "Estimate non-CPU/GPU platform draw automatically (8W laptop / 25W desktop)");
        _toolTip.SetToolTip(_restStepper, "Manual non-CPU/GPU platform base draw (display, RAM, SSD, fans, motherboard)");

        RefreshFromSettings();
    }

    private float ScaleFactor => Math.Max(1.0f, DeviceDpi / 96f);

    public void UpdatePreviewSnapshot(TelemetrySnapshot? snap)
    {
        _previewSnap = snap;
        if (Visible && EnsurePreviewBitmaps())
            Invalidate(Rectangle.Ceiling(_previewAreaRect));
    }

    private void InvalidatePreview()
    {
        _previewCacheKey = 0;
        if (Visible)
        {
            EnsurePreviewBitmaps();
            Invalidate(Rectangle.Ceiling(_previewAreaRect));
        }
    }

    private bool EnsurePreviewBitmaps()
    {
        TelemetrySnapshot snap = _previewSnap ?? SamplePreviewSnapshot;
        int key = HashCode.Combine(
            _settings.GetEffectiveTrayMetrics(),
            _settings.HideTrayUnits,
            _settings.TransparentTrayIcon,
            _settings.CondensedTrayFont,
            _settings.ShowTrayMicroBar,
            _settings.UseFahrenheit,
            snap.CpuTempC.HasValue ? (int)Math.Round(snap.CpuTempC.Value) : -1,
            snap.TotalSystemPowerW.HasValue ? (int)Math.Round(snap.TotalSystemPowerW.Value) : -1);

        if (_previewDark is not null && _previewLight is not null && key == _previewCacheKey)
            return false;

        _previewDark?.Dispose();
        _previewLight?.Dispose();
        int sz = Math.Clamp((int)Math.Round(40 * ScaleFactor), 32, 64);
        _previewDark = TrayIconRenderer.RenderPreviewBitmap(snap, _settings, sz, lightTaskbar: false);
        _previewLight = TrayIconRenderer.RenderPreviewBitmap(snap, _settings, sz, lightTaskbar: true);
        _previewCacheKey = key;
        return true;
    }

    public void RefreshFromSettings()
    {
        _loading = true;
        try
        {
            RebuildDropdown(_topDrop);
            RebuildDropdown(_bottomDrop);

            (TrayMetric top, TrayMetric bottom) = _settings.GetEffectiveTrayMetrics();
            SelectDropdownMetric(_topDrop, top, _settings.TrayTopCustomSensorId);
            SelectDropdownMetric(_bottomDrop, bottom, _settings.TrayBottomCustomSensorId);

            _hideUnitsToggle.Checked = _settings.HideTrayUnits;
            _transparentToggle.Checked = _settings.TransparentTrayIcon;
            _condensedFontToggle.Checked = _settings.CondensedTrayFont;
            _microBarToggle.Checked = _settings.ShowTrayMicroBar;
            _pollSeg.SelectedIndex = _settings.PollIntervalMs switch { 1000 => 0, 5000 => 2, _ => 1 };
            _unitSeg.SelectedIndex = _settings.UseFahrenheit ? 1 : 0;
            _smoothToggle.Checked = _settings.SmoothingEnabled;
            _autostartToggle.Checked = StartupManager.GetCachedAutostartEnabled();
            _efficiencyStepper.Value = Math.Round(_settings.AdapterEfficiency * 100.0);
            _autoRestToggle.Checked = !_settings.RestOfSystemWatts.HasValue;
            _restStepper.Value = _settings.RestOfSystemWatts ?? 8.0;
        }
        finally
        {
            _loading = false;
        }

        InvalidatePreview();
        LayoutRows();
        Invalidate();
    }

    private void RebuildDropdown(AppleDropdown drop)
    {
        var items = new List<object>(MetricChoices);
        foreach (var cs in _settings.GetPinnedSensors())
        {
            string hw = string.IsNullOrWhiteSpace(cs.HardwareName) ? "" : $" ({cs.HardwareName})";
            items.Add(new MetricChoice(TrayMetric.Custom, $"Custom: {cs.Label}{hw}", cs.Id));
        }
        drop.SetItems(items);
    }

    private static void SelectDropdownMetric(AppleDropdown drop, TrayMetric target, string? customSensorId)
    {
        for (int i = 0; i < drop.Items.Count; i++)
        {
            if (drop.Items[i] is MetricChoice mc && mc.Value == target)
            {
                if (target != TrayMetric.Custom || mc.CustomSensorId == customSensorId)
                {
                    drop.SelectedIndex = i;
                    return;
                }
            }
        }
        if (drop.Items.Count > 0) drop.SelectedIndex = 0;
    }

    private void ApplyTrayMetrics()
    {
        if (_loading) return;
        if (_topDrop.SelectedItem is MetricChoice top && _bottomDrop.SelectedItem is MetricChoice bottom)
        {
            _settings.SetTrayMetrics(top.Value, bottom.Value, top.CustomSensorId, bottom.CustomSensorId);
            InvalidatePreview();
            SaveAndNotify();
        }
    }

    private void OnAutostartToggled()
    {
        if (_loading) return;
        bool target = _autostartToggle.Checked;
        bool current = StartupManager.GetCachedAutostartEnabled();
        if (target == current) return;

        if (!StartupManager.SetSilentAutostart(target, out string err))
        {
            _loading = true;
            _autostartToggle.Checked = current;
            _loading = false;

            _onSuppressDeactivate(true);
            try
            {
                if (!_isElevated)
                {
                    var res = MessageBox.Show(
                        "Silent Windows autostart requires Administrator privileges.\nRestart WattMeter as Administrator now?",
                        "WattMeter Startup",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Information);
                    if (res == DialogResult.Yes)
                        _onRestartElevated();
                }
                else
                {
                    MessageBox.Show(err, "WattMeter Startup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            finally
            {
                _onSuppressDeactivate(false);
            }
            return;
        }

        _onSettingsChanged();
    }

    private void SaveAndNotify()
    {
        _settings.SaveDeferred();
        _onSettingsChanged();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        LayoutRows();
    }

    public void HideTooltips()
    {
        if (_activeRowTooltip.Length > 0)
        {
            _activeRowTooltip = "";
            _toolTip.SetToolTip(this, "");
        }
        if (!IsHandleCreated) return;
        try { _toolTip.Hide(this); } catch { }
        foreach (Control c in Controls)
        {
            if (c.IsHandleCreated)
            {
                try { _toolTip.Hide(c); } catch { }
            }
        }
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible)
            HideTooltips();
    }

    private void CommitScroll()
    {
        HideTooltips();
        LayoutRows(invalidateEdgeChildren: true);
        Invalidate(false);
        if (Visible && IsHandleCreated && Application.MessageLoop)
            RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, RDW_UPDATENOW | RDW_ALLCHILDREN);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_scrollbar.HandleWheel(e.Delta, 48, Height, ScaleFactor))
            CommitScroll();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        HideTooltips();
        Focus();
        if (e.Button != MouseButtons.Left) return;

        if (_scrollbar.HandleMouseDown(e.Location, Width, Height, ScaleFactor, this))
            CommitScroll();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_scrollbar.HandleMouseMove(e.Location, Height, ScaleFactor))
        {
            CommitScroll();
            return;
        }

        string tip = "";
        foreach (var row in _rows)
        {
            int sy = row.Y - _scrollbar.ScrollY;
            if (e.Y >= sy && e.Y < sy + row.Height)
            {
                tip = row.Tooltip ?? "";
                break;
            }
        }
        if (tip != _activeRowTooltip)
        {
            _activeRowTooltip = tip;
            _toolTip.SetToolTip(this, tip);
            if (tip.Length == 0 && IsHandleCreated)
            {
                try { _toolTip.Hide(this); } catch { }
            }
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_activeRowTooltip.Length > 0)
        {
            _activeRowTooltip = "";
            _toolTip.SetToolTip(this, "");
        }
        if (IsHandleCreated)
        {
            try { _toolTip.Hide(this); } catch { }
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_scrollbar.HandleMouseUp(this))
            Invalidate();
    }

    private void LayoutRows(bool invalidateEdgeChildren = false)
    {
        if (Width <= 20) return;

        float s = ScaleFactor;
        int rowH = (int)Math.Round(35 * s);
        int hdrH = (int)Math.Round(22 * s);
        int previewH = (int)Math.Round(56 * s);
        int cardGap = (int)Math.Round(8 * s);
        int padX = (int)Math.Round(14 * s);
        int cardPad = (int)Math.Round(12 * s);
        int sbReserve = _scrollbar.TrackReserve(s);

        int dropW = (int)Math.Round(178 * s);
        int ctrlH = (int)Math.Round(26 * s);
        int toggleW = (int)Math.Round(42 * s);
        int toggleH = (int)Math.Round(24 * s);
        int segPollW = (int)Math.Round(132 * s);
        int segUnitW = (int)Math.Round(96 * s);
        int stepperW = (int)Math.Round(108 * s);
        int manageW = (int)Math.Round(88 * s);

        int powerRows = _autoRestToggle.Checked ? 3 : 4;
        _scrollbar.TotalHeight = hdrH * 3 + previewH + (6 + 4 + powerRows) * rowH + cardGap * 2 + (int)Math.Round(8 * s);
        _scrollbar.Clamp(Height);

        int cardW = Width - padX * 2 - (_scrollbar.MaxScrollY(Height) > 0 ? sbReserve : 0);
        int rightEdge = padX + cardW - cardPad;

        _cards.Clear();
        _rows.Clear();
        _headers.Clear();
        var pendingBounds = new List<(Control Ctrl, Rectangle Bounds)>(14);

        int y = 0;

        void AddCard(string sectionTitle, bool hasPreview, Action populate)
        {
            _headers.Add(new SectionHeader(sectionTitle, y));
            y += hdrH;
            int cardTop = y;
            if (hasPreview)
            {
                _previewAreaRect = new RectangleF(padX, cardTop - _scrollbar.ScrollY, cardW, previewH);
                y += previewH;
            }
            int countBefore = _rows.Count;
            populate();
            int rowCount = _rows.Count - countBefore;
            int totalCardH = (hasPreview ? previewH : 0) + rowCount * rowH;
            _cards.Add((new RectangleF(padX, cardTop - _scrollbar.ScrollY, cardW, totalCardH), rowCount));
            y += cardGap;
        }

        void AddRow(string label, Control ctrl, int ctrlW, int ctrlHeight, bool isLast = false, string? tooltip = null)
        {
            int cy = y - _scrollbar.ScrollY + (rowH - ctrlHeight) / 2;
            pendingBounds.Add((ctrl, new Rectangle(rightEdge - ctrlW, cy, ctrlW, ctrlHeight)));
            _rows.Add(new RowInfo(label, y, rowH, isLast, ctrl, tooltip));
            y += rowH;
        }

        AddCard("TRAY ICON", hasPreview: true, () =>
        {
            AddRow("Top tray line", _topDrop, dropW, ctrlH);
            AddRow("Bottom tray line", _bottomDrop, dropW, ctrlH);
            AddRow("Hide tray units", _hideUnitsToggle, toggleW, toggleH, tooltip: "Hide W and ° suffixes in the tray icon for larger digits");
            AddRow("Transparent tray", _transparentToggle, toggleW, toggleH, tooltip: "Remove the dark tile behind the tray icon so numbers fill the full icon");
            AddRow("Narrow tray digits", _condensedFontToggle, toggleW, toggleH, tooltip: "Use a tall, narrow font so 3-digit tray numbers (e.g. 145W) stay easier to read");
            AddRow("Single-value bar", _microBarToggle, toggleW, toggleH, isLast: true, tooltip: "Show a thin CPU temp or battery bar along the bottom edge when showing only one tray value");
        });

        AddCard("TELEMETRY", hasPreview: false, () =>
        {
            AddRow("System sensors", _manageSensorsBtn, manageW, ctrlH);
            AddRow("Poll interval", _pollSeg, segPollW, ctrlH);
            AddRow("Temperature unit", _unitSeg, segUnitW, ctrlH);
            AddRow("Smooth readings (EMA)", _smoothToggle, toggleW, toggleH, isLast: true, tooltip: "Apply a 3-sample exponential moving average to reduce sensor jitter");
        });

        AddCard("POWER & SYSTEM", hasPreview: false, () =>
        {
            AddRow("Start with Windows", _autostartToggle, toggleW, toggleH);
            AddRow("Adapter efficiency", _efficiencyStepper, stepperW, ctrlH, tooltip: "AC adapter efficiency used when estimating wall power draw");
            bool autoRest = _autoRestToggle.Checked;
            AddRow("Auto base power", _autoRestToggle, toggleW, toggleH, isLast: autoRest, tooltip: "Estimate non-CPU/GPU platform draw automatically (8W laptop / 25W desktop)");
            _restStepper.Visible = !autoRest;
            if (!autoRest)
                AddRow("Base power", _restStepper, stepperW, ctrlH, isLast: true, tooltip: "Manual non-CPU/GPU platform base draw (display, RAM, SSD, fans, motherboard)");
        });

        ApplyBoundsBatched(pendingBounds, invalidateEdgeChildren);
    }

    private void ApplyBoundsBatched(List<(Control Ctrl, Rectangle Bounds)> pendingBounds, bool invalidateEdgeChildren)
    {
        var changed = new List<(Control Ctrl, Rectangle Bounds, bool TouchesEdge)>(pendingBounds.Count);
        foreach (var (ctrl, b) in pendingBounds)
        {
            Rectangle prev = ctrl.Bounds;
            if (prev == b) continue;
            bool touchesEdge = prev.Top < 0 || prev.Bottom > Height || b.Top < 0 || b.Bottom > Height;
            changed.Add((ctrl, b, touchesEdge));
        }

        if (changed.Count == 0) return;

        if (Application.MessageLoop && IsHandleCreated && changed.All(p => p.Ctrl.IsHandleCreated))
        {
            IntPtr hdwp = BeginDeferWindowPos(changed.Count);
            if (hdwp != IntPtr.Zero)
            {
                foreach (var (ctrl, b, _) in changed)
                {
                    if (hdwp == IntPtr.Zero) break;
                    hdwp = DeferWindowPos(hdwp, ctrl.Handle, IntPtr.Zero, b.X, b.Y, b.Width, b.Height, SWP_NOZORDER | SWP_NOACTIVATE);
                }
                if (hdwp != IntPtr.Zero)
                {
                    EndDeferWindowPos(hdwp);
                    if (invalidateEdgeChildren)
                    {
                        foreach (var (ctrl, _, touchesEdge) in changed)
                        {
                            if (touchesEdge)
                                ctrl.Invalidate();
                        }
                    }
                    return;
                }
            }
        }

        SuspendLayout();
        try
        {
            foreach (var (ctrl, b, _) in changed)
                ctrl.Bounds = b;
        }
        finally
        {
            ResumeLayout(false);
        }

        if (invalidateEdgeChildren)
        {
            foreach (var (ctrl, _, touchesEdge) in changed)
            {
                if (touchesEdge)
                    ctrl.Invalidate();
            }
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(AppleTheme.BgWindow);
        if (Width <= 4 || Height <= 4) return;

        EnsurePreviewBitmaps();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = ScaleFactor;
        float radius = 12f * s;
        int padX = (int)Math.Round(14 * s);
        int cardPad = (int)Math.Round(12 * s);

        Font hdrFont = AppleTheme.GetFont(9.5f, FontStyle.Bold, s);
        foreach (var hdr in _headers)
        {
            int hy = hdr.Y - _scrollbar.ScrollY;
            if (hy + (int)Math.Round(22 * s) < 0 || hy > Height) continue;
            TextRenderer.DrawText(
                g,
                hdr.Title,
                hdrFont,
                new Rectangle(padX + (int)Math.Round(4 * s), hy + (int)Math.Round(4 * s), Width - padX * 2, (int)Math.Round(18 * s)),
                AppleTheme.TextTertiary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        foreach (var (rect, _) in _cards)
        {
            if (rect.Bottom < 0 || rect.Top > Height) continue;
            using var path = AppleTheme.RoundedRect(rect, radius);
            g.FillPath(AppleTheme.GetBrush(AppleTheme.BgCard), path);
            g.DrawPath(AppleTheme.GetPen(AppleTheme.BorderSubtle, 1f), path);
        }

        // 3x Live Tray Icon Preview strip inside TRAY ICON card
        if (_previewAreaRect.Bottom >= 0 && _previewAreaRect.Top <= Height && _previewDark is not null && _previewLight is not null)
        {
            int px = (int)Math.Round(_previewAreaRect.X + cardPad);
            int py = (int)Math.Round(_previewAreaRect.Y);
            int ph = (int)Math.Round(_previewAreaRect.Height);

            Font labelFontPreview = AppleTheme.GetFont(10.5f, FontStyle.Regular, s);
            TextRenderer.DrawText(
                g,
                "Live preview",
                labelFontPreview,
                new Rectangle(px, py, (int)Math.Round(90 * s), ph),
                AppleTheme.TextMuted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

            int tileH = (int)Math.Round(40 * s);
            int tileW = (int)Math.Round(56 * s);
            int tileGap = (int)Math.Round(8 * s);
            int tileY = py + (ph - tileH) / 2;
            int rightEdge = (int)Math.Round(_previewAreaRect.Right - cardPad);

            DrawPreviewTile(g, s, new RectangleF(rightEdge - tileW, tileY, tileW, tileH), Color.FromArgb(0xE6, 0xE8, 0xEC), Color.FromArgb(40, 0, 0, 0), _previewLight, "Light");
            DrawPreviewTile(g, s, new RectangleF(rightEdge - tileW * 2 - tileGap, tileY, tileW, tileH), Color.FromArgb(0x18, 0x18, 0x1C), AppleTheme.BorderStrong, _previewDark, "Dark");

            g.DrawLine(AppleTheme.GetPen(AppleTheme.DividerRow, 1f), px, _previewAreaRect.Bottom - 1, rightEdge, _previewAreaRect.Bottom - 1);
        }

        Font labelFont = AppleTheme.GetFont(11.5f, FontStyle.Regular, s);
        Font metaFont = AppleTheme.GetFont(10.5f, FontStyle.Regular, s);

        foreach (var row in _rows)
        {
            int sy = row.Y - _scrollbar.ScrollY;
            if (sy + row.Height < 0 || sy > Height) continue;

            if (!row.IsLastInCard && _cards.Count > 0)
            {
                float cardRight = _cards[0].Rect.Right - cardPad;
                g.DrawLine(AppleTheme.GetPen(AppleTheme.DividerRow, 1f), padX + cardPad, sy + row.Height - 1, cardRight, sy + row.Height - 1);
            }

            int ctrlLeft = row.PrimaryControl?.Left ?? (Width - padX - cardPad);
            var labelRect = new Rectangle(padX + cardPad, sy, Math.Max(40, ctrlLeft - (padX + cardPad) - (int)Math.Round(8 * s)), row.Height);
            TextRenderer.DrawText(
                g,
                row.Label,
                labelFont,
                labelRect,
                AppleTheme.TextPrimary,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

            if (row.PrimaryControl == _manageSensorsBtn)
            {
                int count = _settings.GetPinnedSensors().Count;
                string badge = count == 0 ? "None" : $"{count} pinned";
                var badgeRect = new Rectangle(padX + cardPad, sy, Math.Max(20, _manageSensorsBtn.Left - (padX + cardPad) - (int)Math.Round(10 * s)), row.Height);
                TextRenderer.DrawText(
                    g,
                    badge,
                    metaFont,
                    badgeRect,
                    count > 0 ? AppleTheme.AccentBlueText : AppleTheme.TextTertiary,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            }
        }

        _scrollbar.Paint(g, Width, Height, s);
    }

    private static void DrawPreviewTile(Graphics g, float s, RectangleF rect, Color bg, Color border, Bitmap iconBmp, string caption)
    {
        using var path = AppleTheme.RoundedRect(rect, 8f * s);
        g.FillPath(AppleTheme.GetBrush(bg), path);
        g.DrawPath(AppleTheme.GetPen(border, 1f), path);

        float iconSz = Math.Min(rect.Height - 6 * s, rect.Width - 10 * s);
        float ix = rect.X + (rect.Width - iconSz) / 2f;
        float iy = rect.Y + (rect.Height - iconSz) / 2f;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.DrawImage(iconBmp, ix, iy, iconSz, iconSz);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _toolTip.Dispose();
            _previewDark?.Dispose();
            _previewDark = null;
            _previewLight?.Dispose();
            _previewLight = null;
        }
        base.Dispose(disposing);
    }
}
