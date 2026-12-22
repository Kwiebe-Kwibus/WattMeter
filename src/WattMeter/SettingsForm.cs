using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace WattMeter;

public sealed class SettingsPanel : Control
{
    private sealed record MetricChoice(TrayMetric Value, string Label, string? CustomSensorId = null)
    {
        public override string ToString() => Label;
    }

    private sealed record RowInfo(string Label, int Y, int Height, bool IsLastInCard, Control? PrimaryControl, Control? SecondaryControl = null);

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
    private readonly AppleButton _manageSensorsBtn;
    private readonly AppleSegmentedControl _pollSeg;
    private readonly AppleSegmentedControl _unitSeg;
    private readonly AppleToggleSwitch _smoothToggle;
    private readonly AppleToggleSwitch _autostartToggle;
    private readonly AppleStepper _efficiencyStepper;
    private readonly AppleToggleSwitch _autoRestToggle;
    private readonly AppleStepper _restStepper;

    private readonly List<(RectangleF Rect, int RowCount)> _cards = [];
    private readonly List<RowInfo> _rows = [];
    private int _scrollY;
    private int _totalHeight;
    private bool _loading;
    private bool _draggingThumb;
    private int _dragStartMouseY;
    private int _dragStartScrollY;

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
            SaveAndNotify();
        };

        _transparentToggle = new AppleToggleSwitch { AccessibleName = "Transparent tray background" };
        _transparentToggle.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            _settings.TransparentTrayIcon = _transparentToggle.Checked;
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
            _manageSensorsBtn, _pollSeg, _unitSeg, _smoothToggle,
            _autostartToggle, _efficiencyStepper, _autoRestToggle, _restStepper
        ]);

        RefreshFromSettings();
    }

    private float ScaleFactor => Math.Max(1.0f, DeviceDpi / 96f);
    private int MaxScrollY => Math.Max(0, _totalHeight - Height);
    private int ScrollbarWidth => (int)Math.Round(10 * ScaleFactor);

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
            _pollSeg.SelectedIndex = _settings.PollIntervalMs switch { 1000 => 0, 5000 => 2, _ => 1 };
            _unitSeg.SelectedIndex = _settings.UseFahrenheit ? 1 : 0;
            _smoothToggle.Checked = _settings.SmoothingEnabled;
            _autostartToggle.Checked = StartupManager.IsSilentAutostartEnabled();
            _efficiencyStepper.Value = Math.Round(_settings.AdapterEfficiency * 100.0);
            _autoRestToggle.Checked = !_settings.RestOfSystemWatts.HasValue;
            _restStepper.Value = _settings.RestOfSystemWatts ?? 8.0;
        }
        finally
        {
            _loading = false;
        }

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
            SaveAndNotify();
        }
    }

    private void OnAutostartToggled()
    {
        if (_loading) return;
        bool target = _autostartToggle.Checked;
        bool current = StartupManager.IsSilentAutostartEnabled();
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
        _settings.Save();
        _onSettingsChanged();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        LayoutRows();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (MaxScrollY <= 0) return;
        int deltaPx = (int)Math.Round(-e.Delta / 120.0 * 48.0 * ScaleFactor);
        int next = Math.Clamp(_scrollY + deltaPx, 0, MaxScrollY);
        if (next != _scrollY)
        {
            _scrollY = next;
            LayoutRows();
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button != MouseButtons.Left || MaxScrollY <= 0) return;

        if (e.X >= Width - ScrollbarWidth - 4)
        {
            (int thumbY, int thumbH) = GetThumbMetrics();
            if (e.Y >= thumbY && e.Y <= thumbY + thumbH)
            {
                _draggingThumb = true;
                _dragStartMouseY = e.Y;
                _dragStartScrollY = _scrollY;
                Capture = true;
                return;
            }

            double ratio = Math.Clamp((double)(e.Y - thumbH / 2) / Math.Max(1, Height - thumbH), 0.0, 1.0);
            _scrollY = (int)Math.Round(ratio * MaxScrollY);
            LayoutRows();
            Invalidate();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_draggingThumb && MaxScrollY > 0)
        {
            (_, int thumbH) = GetThumbMetrics();
            int trackRange = Math.Max(1, Height - thumbH);
            int dy = e.Y - _dragStartMouseY;
            _scrollY = Math.Clamp(_dragStartScrollY + (int)Math.Round((double)dy / trackRange * MaxScrollY), 0, MaxScrollY);
            LayoutRows();
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_draggingThumb)
        {
            _draggingThumb = false;
            Capture = false;
        }
    }

    private (int Y, int Height) GetThumbMetrics()
    {
        int total = Math.Max(1, _totalHeight);
        int thumbH = Math.Max((int)Math.Round(24 * ScaleFactor), (int)Math.Round((double)Height / total * Height));
        int maxThumbY = Math.Max(1, Height - thumbH);
        int thumbY = MaxScrollY > 0 ? (int)Math.Round((double)_scrollY / MaxScrollY * maxThumbY) : 0;
        return (thumbY, thumbH);
    }

    private void LayoutRows()
    {
        if (Width <= 20) return;

        float s = ScaleFactor;
        int rowH = (int)Math.Round(36 * s);
        int cardGap = (int)Math.Round(8 * s);
        int padX = (int)Math.Round(14 * s);
        int cardPad = (int)Math.Round(12 * s);
        int sbReserve = (int)Math.Round(10 * s);

        int dropW = (int)Math.Round(178 * s);
        int ctrlH = (int)Math.Round(26 * s);
        int toggleW = (int)Math.Round(42 * s);
        int toggleH = (int)Math.Round(24 * s);
        int segPollW = (int)Math.Round(132 * s);
        int segUnitW = (int)Math.Round(96 * s);
        int stepperW = (int)Math.Round(108 * s);
        int manageW = (int)Math.Round(88 * s);

        // Compute total content height first so we know if scrollbar space is needed.
        int powerRows = _autoRestToggle.Checked ? 3 : 4;
        _totalHeight = (4 + 4 + powerRows) * rowH + cardGap * 2 + (int)Math.Round(4 * s);
        _scrollY = Math.Clamp(_scrollY, 0, MaxScrollY);

        int cardW = Width - padX * 2 - (MaxScrollY > 0 ? sbReserve : 0);
        int rightEdge = padX + cardW - cardPad;

        _cards.Clear();
        _rows.Clear();

        int y = 0;

        void AddCard(Action populate)
        {
            int startY = y;
            int countBefore = _rows.Count;
            populate();
            int rowCount = _rows.Count - countBefore;
            _cards.Add((new RectangleF(padX, startY - _scrollY, cardW, rowCount * rowH), rowCount));
            y += cardGap;
        }

        void AddRow(string label, Control ctrl, int ctrlW, int ctrlHeight, bool isLast = false)
        {
            int cy = y - _scrollY + (rowH - ctrlHeight) / 2;
            ctrl.Bounds = new Rectangle(rightEdge - ctrlW, cy, ctrlW, ctrlHeight);
            _rows.Add(new RowInfo(label, y, rowH, isLast, ctrl));
            y += rowH;
        }

        AddCard(() =>
        {
            AddRow("Top tray line", _topDrop, dropW, ctrlH);
            AddRow("Bottom tray line", _bottomDrop, dropW, ctrlH);
            AddRow("Hide tray units", _hideUnitsToggle, toggleW, toggleH);
            AddRow("Transparent tray", _transparentToggle, toggleW, toggleH, isLast: true);
        });

        AddCard(() =>
        {
            AddRow("System sensors", _manageSensorsBtn, manageW, ctrlH);
            AddRow("Poll interval", _pollSeg, segPollW, ctrlH);
            AddRow("Temperature unit", _unitSeg, segUnitW, ctrlH);
            AddRow("Smooth readings (EMA)", _smoothToggle, toggleW, toggleH, isLast: true);
        });

        AddCard(() =>
        {
            AddRow("Start with Windows", _autostartToggle, toggleW, toggleH);
            AddRow("Adapter efficiency", _efficiencyStepper, stepperW, ctrlH);
            bool autoRest = _autoRestToggle.Checked;
            AddRow("Auto base power", _autoRestToggle, toggleW, toggleH, isLast: autoRest);
            _restStepper.Visible = !autoRest;
            if (!autoRest)
                AddRow("Base power", _restStepper, stepperW, ctrlH, isLast: true);
        });
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(AppleTheme.BgWindow);
        if (Width <= 4 || Height <= 4) return;

        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = ScaleFactor;
        float radius = 12f * s;
        using var cardBrush = new SolidBrush(AppleTheme.BgCard);
        using var borderPen = new Pen(AppleTheme.BorderSubtle, 1f);
        using var divPen = new Pen(AppleTheme.DividerRow, 1f);

        foreach (var (rect, _) in _cards)
        {
            if (rect.Bottom < 0 || rect.Top > Height) continue;
            using var path = AppleTheme.RoundedRect(rect, radius);
            g.FillPath(cardBrush, path);
            g.DrawPath(borderPen, path);
        }

        int padX = (int)Math.Round(14 * s);
        int cardPad = (int)Math.Round(12 * s);
        using var labelFont = AppleTheme.CreateFont(11.5f, FontStyle.Regular, s);
        using var metaFont = AppleTheme.CreateFont(10.5f, FontStyle.Regular, s);

        foreach (var row in _rows)
        {
            int sy = row.Y - _scrollY;
            if (sy + row.Height < 0 || sy > Height) continue;

            if (!row.IsLastInCard && _cards.Count > 0)
            {
                float cardRight = _cards[0].Rect.Right - cardPad;
                g.DrawLine(divPen, padX + cardPad, sy + row.Height - 1, cardRight, sy + row.Height - 1);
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

        if (MaxScrollY > 0)
        {
            (int thumbY, int thumbH) = GetThumbMetrics();
            float thumbW = Math.Max(4f, 6f * s);
            float thumbX = Width - thumbW - 4f * s;
            var thumbRect = new RectangleF(thumbX, thumbY + 2f, thumbW, Math.Max(12f, thumbH - 4f));
            using var thumbPath = AppleTheme.RoundedRect(thumbRect, 3f * s);
            using var thumbBrush = new SolidBrush(_draggingThumb ? AppleTheme.TextTertiary : Color.FromArgb(90, 255, 255, 255));
            g.FillPath(thumbBrush, thumbPath);
        }
    }
}

public sealed class SensorPickerPanel : Control
{
    private readonly AppSettings _settings;
    private readonly Func<IReadOnlyList<DiscoveredSensorInfo>> _discover;
    private readonly Action _onPinnedChanged;
    private readonly Panel _searchWrap;
    private readonly TextBox _filterBox;
    private readonly AppleButton _rescanBtn;
    private readonly Panel _listWrap;
    private readonly SensorListControl _listControl;
    private readonly Dictionary<string, CustomSensorConfig> _selected = new(StringComparer.Ordinal);
    private IReadOnlyList<DiscoveredSensorInfo> _allSensors = [];

    public bool FilterBoxFocused => _filterBox.Focused;
    public void ClearFilterFocus() => _listControl.Focus();

    public SensorPickerPanel(
        AppSettings settings,
        Func<IReadOnlyList<DiscoveredSensorInfo>> discover,
        Action onPinnedChanged)
    {
        _settings = settings;
        _discover = discover;
        _onPinnedChanged = onPinnedChanged;

        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = AppleTheme.BgWindow;

        _searchWrap = new Panel
        {
            BackColor = AppleTheme.BgInput
        };
        _searchWrap.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float s = ScaleFactor;
            using var path = AppleTheme.RoundedRect(new RectangleF(0.5f, 0.5f, _searchWrap.Width - 1.5f, _searchWrap.Height - 1.5f), 8f * s);
            using var pen = new Pen(AppleTheme.BorderInput, 1f);
            e.Graphics.DrawPath(pen, path);
        };

        _filterBox = new TextBox
        {
            BackColor = AppleTheme.BgInput,
            ForeColor = AppleTheme.TextPrimary,
            BorderStyle = BorderStyle.None,
            Font = AppleTheme.CreateUiFont(9.5f),
            PlaceholderText = "Filter sensors (Fan, NVMe, Clock, Core)...",
            AccessibleName = "Filter system sensors"
        };
        _filterBox.TextChanged += (_, _) => PopulateList();
        _searchWrap.Controls.Add(_filterBox);

        _rescanBtn = new AppleButton
        {
            Text = "Rescan",
            Variant = AppleButtonVariant.Default,
            AccessibleName = "Rescan all hardware sensors"
        };
        _rescanBtn.Click += (_, _) => LoadSensors();

        _listWrap = new Panel
        {
            BackColor = AppleTheme.BgSurface,
            Padding = new Padding(1)
        };
        _listWrap.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float s = ScaleFactor;
            using var path = AppleTheme.RoundedRect(new RectangleF(0.5f, 0.5f, _listWrap.Width - 1.5f, _listWrap.Height - 1.5f), 10f * s);
            using var pen = new Pen(AppleTheme.BorderSubtle, 1f);
            e.Graphics.DrawPath(pen, path);
        };

        _listControl = new SensorListControl(_selected, () => _settings.UseFahrenheit, OnSelectionChanged)
        {
            Dock = DockStyle.Fill,
            AccessibleName = "System sensors list"
        };
        _listWrap.Controls.Add(_listControl);

        Controls.AddRange([_searchWrap, _rescanBtn, _listWrap]);
        MouseDown += (_, _) => _listControl.Focus();
    }

    private float ScaleFactor => Math.Max(1.0f, DeviceDpi / 96f);

    public void LoadSensors()
    {
        _selected.Clear();
        foreach (var cfg in _settings.GetPinnedSensors())
            _selected[cfg.Id] = cfg;

        Cursor = Cursors.WaitCursor;
        try
        {
            _allSensors = _discover();
            PopulateList();
        }
        finally
        {
            Cursor = Cursors.Default;
        }
        _listControl.Focus();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (Width <= 20 || Height <= 20) return;

        float s = ScaleFactor;
        int padX = (int)Math.Round(14 * s);
        int topH = (int)Math.Round(30 * s);
        int rescanW = (int)Math.Round(66 * s);
        int gap = (int)Math.Round(8 * s);
        int statusH = (int)Math.Round(22 * s);

        _rescanBtn.Bounds = new Rectangle(Width - padX - rescanW, 0, rescanW, topH);
        _searchWrap.Bounds = new Rectangle(padX, 0, Math.Max(40, _rescanBtn.Left - gap - padX), topH);

        int tbH = _filterBox.PreferredHeight;
        int tbPadX = (int)Math.Round(10 * s);
        _filterBox.Bounds = new Rectangle(tbPadX, Math.Max(2, (topH - tbH) / 2), Math.Max(20, _searchWrap.Width - tbPadX * 2), tbH);

        int listTop = topH + (int)Math.Round(8 * s);
        _listWrap.Bounds = new Rectangle(padX, listTop, Width - padX * 2, Math.Max(40, Height - listTop - statusH));
        Invalidate();
    }

    private void PopulateList()
    {
        string filter = _filterBox.Text.Trim();
        var filtered = new List<DiscoveredSensorInfo>(_allSensors.Count);

        foreach (var s in _allSensors)
        {
            if (!string.IsNullOrEmpty(filter) &&
                !s.Label.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                !s.HardwareName.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                !s.SensorType.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            filtered.Add(s);
        }

        _listControl.SetItems(filtered, !string.IsNullOrEmpty(filter));
        Invalidate(new Rectangle(0, Math.Max(0, Height - (int)Math.Round(24 * ScaleFactor)), Width, (int)Math.Round(24 * ScaleFactor)));
    }

    private void OnSelectionChanged()
    {
        _settings.SetPinnedSensors(_selected.Values);
        _settings.Save();
        _onPinnedChanged();
        Invalidate(new Rectangle(0, Math.Max(0, Height - (int)Math.Round(24 * ScaleFactor)), Width, (int)Math.Round(24 * ScaleFactor)));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width <= 10 || Height <= 10) return;

        float s = ScaleFactor;
        int padX = (int)Math.Round(14 * s);
        int statusH = (int)Math.Round(22 * s);
        string status = $"{_selected.Count} selected · {_listControl.SensorCount} of {_allSensors.Count} sensors";
        using var font = AppleTheme.CreateFont(10f, FontStyle.Regular, s);
        var rect = new Rectangle(padX, Height - statusH, Width - padX * 2, statusH);
        TextRenderer.DrawText(
            e.Graphics,
            status,
            font,
            rect,
            AppleTheme.TextTertiary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }

    private sealed class SensorListControl : Control
    {
        private sealed record SensorGroup(string Key, string Title, string Category, List<DiscoveredSensorInfo> Sensors);
        private readonly record struct RowEntry(bool IsHeader, SensorGroup? Group, DiscoveredSensorInfo? Sensor, int Y, int Height);

        private readonly Dictionary<string, CustomSensorConfig> _selected;
        private readonly Func<bool> _useFahrenheit;
        private readonly Action _onChanged;
        private readonly HashSet<string> _collapsedGroups = new(StringComparer.Ordinal);
        private List<SensorGroup> _groups = [];
        private List<RowEntry> _rows = [];
        private int _totalHeight;
        private int _scrollY;
        private int _hoverIndex = -1;
        private bool _draggingThumb;
        private int _dragStartMouseY;
        private int _dragStartScrollY;
        private bool _forceExpandAll;

        public int SensorCount { get; private set; }

        public SensorListControl(Dictionary<string, CustomSensorConfig> selected, Func<bool> useFahrenheit, Action onChanged)
        {
            _selected = selected;
            _useFahrenheit = useFahrenheit;
            _onChanged = onChanged;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = AppleTheme.BgSurface;
        }

        private float ScaleFactor => Math.Max(1.0f, DeviceDpi / 96f);
        private int HeaderHeight => (int)Math.Round(32 * ScaleFactor);
        private int SensorRowHeight => (int)Math.Round(48 * ScaleFactor);
        private int ScrollbarWidth => (int)Math.Round(10 * ScaleFactor);
        private int MaxScrollY => Math.Max(0, _totalHeight - Height);

        public void SetItems(IReadOnlyList<DiscoveredSensorInfo> items, bool forceExpandAll)
        {
            _forceExpandAll = forceExpandAll;
            SensorCount = items.Count;

            var byGroup = new Dictionary<string, SensorGroup>(StringComparer.Ordinal);
            foreach (var s in items)
            {
                string cat = FriendlyCategory(s.HardwareType);
                string key = $"{s.HardwareType}|{s.HardwareName}";
                if (!byGroup.TryGetValue(key, out var grp))
                {
                    grp = new SensorGroup(key, $"{s.HardwareName} · {cat}", cat, []);
                    byGroup[key] = grp;
                }
                grp.Sensors.Add(s);
            }

            _groups = [.. byGroup.Values.OrderBy(g => GroupSortOrder(g.Sensors[0].HardwareType)).ThenBy(g => g.Title, StringComparer.OrdinalIgnoreCase)];
            foreach (var grp in _groups)
            {
                grp.Sensors.Sort((a, b) =>
                {
                    int t = SensorTypeOrder(a.SensorType).CompareTo(SensorTypeOrder(b.SensorType));
                    return t != 0 ? t : StringComparer.OrdinalIgnoreCase.Compare(a.Label, b.Label);
                });
            }

            RebuildRows();
        }

        private void RebuildRows()
        {
            int hdrH = HeaderHeight;
            int rowH = SensorRowHeight;
            var rows = new List<RowEntry>(_groups.Count + SensorCount);
            int y = 0;

            foreach (var grp in _groups)
            {
                rows.Add(new RowEntry(true, grp, null, y, hdrH));
                y += hdrH;

                if (_forceExpandAll || !_collapsedGroups.Contains(grp.Key))
                {
                    foreach (var s in grp.Sensors)
                    {
                        rows.Add(new RowEntry(false, grp, s, y, rowH));
                        y += rowH;
                    }
                }
            }

            _rows = rows;
            _totalHeight = y;
            _scrollY = Math.Clamp(_scrollY, 0, MaxScrollY);
            _hoverIndex = -1;
            Invalidate();
        }

        private static string FriendlyCategory(string hwType) => hwType switch
        {
            "WattMeter" => "Core",
            "Cpu" => "CPU",
            "GpuNvidia" or "GpuAmd" or "GpuIntel" => "GPU",
            "Motherboard" or "SuperIO" => "Motherboard",
            "Memory" => "Memory",
            "Storage" => "Storage",
            "Network" => "Network",
            "Cooler" or "EmbeddedController" => "Controller",
            "Psu" => "PSU",
            "Battery" => "Battery",
            _ => hwType
        };

        private static int GroupSortOrder(string hwType) => hwType switch
        {
            "Cpu" => 0,
            "GpuNvidia" or "GpuAmd" or "GpuIntel" => 1,
            "Battery" => 2,
            "System" => 3,
            "Memory" => 4,
            "Storage" => 5,
            "Network" => 6,
            "Motherboard" or "SuperIO" => 7,
            "Cooler" or "EmbeddedController" => 8,
            "Psu" => 9,
            _ => 10
        };

        private static int SensorTypeOrder(string sensorType) => sensorType switch
        {
            "Power" => 0,
            "Temperature" => 1,
            "Load" => 2,
            "Clock" => 3,
            "Fan" => 4,
            "Throughput" => 5,
            "Data" or "SmallData" => 6,
            "Voltage" or "Current" => 7,
            _ => 8
        };

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            RebuildRows();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (MaxScrollY <= 0) return;

            int deltaPx = (int)Math.Round(-e.Delta / 120.0 * 64.0 * ScaleFactor);
            int next = Math.Clamp(_scrollY + deltaPx, 0, MaxScrollY);
            if (next != _scrollY)
            {
                _scrollY = next;
                UpdateHoverFromPoint(PointToClient(Cursor.Position));
                Invalidate();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_draggingThumb && MaxScrollY > 0)
            {
                (_, int thumbH) = GetThumbMetrics();
                int trackRange = Math.Max(1, Height - thumbH);
                int dy = e.Y - _dragStartMouseY;
                _scrollY = Math.Clamp(_dragStartScrollY + (int)Math.Round((double)dy / trackRange * MaxScrollY), 0, MaxScrollY);
                Invalidate();
                return;
            }

            if (UpdateHoverFromPoint(e.Location))
                Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverIndex != -1) { _hoverIndex = -1; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Button != MouseButtons.Left) return;

            if (MaxScrollY > 0 && e.X >= Width - ScrollbarWidth - 4)
            {
                (int thumbY, int thumbH) = GetThumbMetrics();
                if (e.Y >= thumbY && e.Y <= thumbY + thumbH)
                {
                    _draggingThumb = true;
                    _dragStartMouseY = e.Y;
                    _dragStartScrollY = _scrollY;
                    Capture = true;
                    return;
                }

                double ratio = Math.Clamp((double)(e.Y - thumbH / 2) / Math.Max(1, Height - thumbH), 0.0, 1.0);
                _scrollY = (int)Math.Round(ratio * MaxScrollY);
                Invalidate();
                return;
            }

            int idx = HitTestRow(e.Location);
            if (idx < 0) return;

            RowEntry row = _rows[idx];
            if (row.IsHeader && row.Group is not null)
            {
                if (!_forceExpandAll)
                {
                    if (!_collapsedGroups.Add(row.Group.Key))
                        _collapsedGroups.Remove(row.Group.Key);
                    RebuildRows();
                }
            }
            else if (row.Sensor is not null)
            {
                ToggleSensor(row.Sensor);
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_draggingThumb) { _draggingThumb = false; Capture = false; }
        }

        private bool UpdateHoverFromPoint(Point pt)
        {
            int next = HitTestRow(pt);
            if (next == _hoverIndex) return false;
            _hoverIndex = next;
            return true;
        }

        private int HitTestRow(Point pt)
        {
            if (pt.X < 0 || pt.Y < 0 || pt.Y >= Height) return -1;
            if (MaxScrollY > 0 && pt.X >= Width - ScrollbarWidth - 4) return -1;
            int targetY = pt.Y + _scrollY;
            for (int i = 0; i < _rows.Count; i++)
            {
                RowEntry r = _rows[i];
                if (targetY >= r.Y && targetY < r.Y + r.Height)
                    return i;
            }
            return -1;
        }

        private (int Y, int Height) GetThumbMetrics()
        {
            int total = Math.Max(1, _totalHeight);
            int thumbH = Math.Max((int)Math.Round(24 * ScaleFactor), (int)Math.Round((double)Height / total * Height));
            int maxThumbY = Math.Max(1, Height - thumbH);
            int thumbY = MaxScrollY > 0 ? (int)Math.Round((double)_scrollY / MaxScrollY * maxThumbY) : 0;
            return (thumbY, thumbH);
        }

        private void ToggleSensor(DiscoveredSensorInfo s)
        {
            if (_selected.ContainsKey(s.Id))
            {
                _selected.Remove(s.Id);
            }
            else
            {
                _selected[s.Id] = new CustomSensorConfig
                {
                    Id = s.Id,
                    Label = s.Label,
                    HardwareName = s.HardwareName,
                    HardwareType = s.HardwareType,
                    SensorType = s.SensorType
                };
            }
            _onChanged();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(AppleTheme.BgSurface);
            if (_rows.Count == 0 || Width <= 4 || Height <= 4) return;

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float scale = ScaleFactor;
            int sbSpace = MaxScrollY > 0 ? ScrollbarWidth + 4 : 0;
            int contentW = Width - sbSpace;

            using var hdrFont = AppleTheme.CreateFont(10.5f, FontStyle.Bold, scale);
            using var hdrCountFont = AppleTheme.CreateFont(10f, FontStyle.Regular, scale);
            using var titleFont = AppleTheme.CreateFont(12f, FontStyle.Bold, scale);
            using var subFont = AppleTheme.CreateFont(10f, FontStyle.Regular, scale);
            using var valFont = AppleTheme.CreateFont(11.5f, FontStyle.Bold, scale);
            using var hdrBgBrush = new SolidBrush(AppleTheme.BgCard);
            using var hdrHoverBrush = new SolidBrush(AppleTheme.BgCardHover);
            using var divPen = new Pen(AppleTheme.DividerRow, 1f);
            using var boxPen = new Pen(AppleTheme.BorderStrong, Math.Max(1f, 1.5f * scale));
            using var accentBrush = new SolidBrush(AppleTheme.AccentBlue);
            using var checkPen = new Pen(Color.White, Math.Max(1.5f, 2f * scale));

            int padX = (int)Math.Round(10 * scale);
            int boxSize = (int)Math.Round(16 * scale);
            int valW = (int)Math.Round(82 * scale);
            bool useF = _useFahrenheit();

            for (int i = 0; i < _rows.Count; i++)
            {
                RowEntry row = _rows[i];
                int y = row.Y - _scrollY;
                if (y + row.Height < 0) continue;
                if (y > Height) break;

                var rowRect = new Rectangle(0, y, contentW, row.Height);

                if (row.IsHeader && row.Group is not null)
                {
                    g.FillRectangle(i == _hoverIndex ? hdrHoverBrush : hdrBgBrush, rowRect);
                    g.DrawLine(divPen, 0, rowRect.Bottom - 1, contentW, rowRect.Bottom - 1);

                    bool collapsed = !_forceExpandAll && _collapsedGroups.Contains(row.Group.Key);
                    string chevron = collapsed ? "▸" : "▾";
                    int selInGroup = 0;
                    foreach (var gs in row.Group.Sensors)
                        if (_selected.ContainsKey(gs.Id)) selInGroup++;

                    string countText = selInGroup > 0
                        ? $"{selInGroup}/{row.Group.Sensors.Count} selected"
                        : row.Group.Sensors.Count == 1 ? "1 sensor" : $"{row.Group.Sensors.Count} sensors";

                    int countW = (int)Math.Round(90 * scale);
                    TextRenderer.DrawText(
                        g,
                        $"{chevron}  {row.Group.Title}",
                        hdrFont,
                        new Rectangle(padX, y, Math.Max(20, contentW - padX * 2 - countW), row.Height),
                        AppleTheme.TextPrimary,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                    TextRenderer.DrawText(
                        g,
                        countText,
                        hdrCountFont,
                        new Rectangle(contentW - countW - padX, y, countW, row.Height),
                        selInGroup > 0 ? AppleTheme.AccentBlueText : AppleTheme.TextMuted,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                    continue;
                }

                if (row.Sensor is not { } s) continue;

                bool isChecked = _selected.ContainsKey(s.Id);
                bool isHovered = i == _hoverIndex;
                Color bg = isChecked
                    ? (isHovered ? Color.FromArgb(62, 0x0A, 0x84, 0xFF) : AppleTheme.AccentBlueTint)
                    : (isHovered ? AppleTheme.HoverRow : AppleTheme.BgSurface);

                if (bg != AppleTheme.BgSurface)
                {
                    using var bgBrush = new SolidBrush(bg);
                    g.FillRectangle(bgBrush, rowRect);
                }

                g.DrawLine(divPen, padX, rowRect.Bottom - 1, contentW - padX, rowRect.Bottom - 1);

                int boxX = padX + (int)Math.Round(4 * scale);
                int boxY = y + (row.Height - boxSize) / 2;
                var boxRect = new RectangleF(boxX, boxY, boxSize, boxSize);

                using (var boxPath = AppleTheme.RoundedRect(boxRect, 5f * scale))
                {
                    if (isChecked)
                    {
                        g.FillPath(accentBrush, boxPath);
                        g.DrawLines(checkPen, new Point[]
                        {
                            new(boxX + (int)Math.Round(3 * scale), boxY + (int)Math.Round(8 * scale)),
                            new(boxX + (int)Math.Round(7 * scale), boxY + (int)Math.Round(12 * scale)),
                            new(boxX + (int)Math.Round(13 * scale), boxY + (int)Math.Round(4 * scale))
                        });
                    }
                    else
                    {
                        g.DrawPath(boxPen, boxPath);
                    }
                }

                string valText = PowerCalculator.FormatSensorValue(s.Value, s.SensorType, useF);
                if (s.IsEstimated && s.Value.HasValue)
                    valText = "~" + valText;
                int textX = (int)Math.Round(boxRect.Right) + padX;
                int textW = Math.Max(40, contentW - textX - valW - padX);
                string subText = s.IsEstimated
                    ? $"{s.SensorType} · Estimation (no sensor detected)"
                    : (s.IsTrackedByDefault ? $"{s.SensorType} · Tracked in Power tab" : s.SensorType);
                Color subCol = s.IsEstimated
                    ? AppleTheme.AccentAmberText
                    : (s.IsTrackedByDefault ? AppleTheme.AccentBlueText : AppleTheme.TextMuted);
                Color valCol = !s.Value.HasValue
                    ? AppleTheme.TextMuted
                    : (s.IsEstimated ? AppleTheme.AccentAmberText : AppleTheme.AccentBlueText);

                TextRenderer.DrawText(
                    g,
                    s.Label,
                    titleFont,
                    new Rectangle(textX, y + (int)Math.Round(6 * scale), textW, (int)Math.Round(19 * scale)),
                    AppleTheme.TextPrimary,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                TextRenderer.DrawText(
                    g,
                    subText,
                    subFont,
                    new Rectangle(textX, y + (int)Math.Round(25 * scale), textW, (int)Math.Round(17 * scale)),
                    subCol,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
                TextRenderer.DrawText(
                    g,
                    valText,
                    valFont,
                    new Rectangle(contentW - valW - padX, y, valW, row.Height),
                    valCol,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            }

            if (MaxScrollY > 0)
            {
                (int thumbY, int thumbH) = GetThumbMetrics();
                float thumbW = Math.Max(4f, 6f * scale);
                float thumbX = Width - thumbW - 3f * scale;
                var thumbRect = new RectangleF(thumbX, thumbY + 2f, thumbW, Math.Max(12f, thumbH - 4f));
                using var thumbPath = AppleTheme.RoundedRect(thumbRect, 3f * scale);
                using var thumbBrush = new SolidBrush(_draggingThumb ? AppleTheme.TextTertiary : Color.FromArgb(90, 255, 255, 255));
                g.FillPath(thumbBrush, thumbPath);
            }
        }
    }
}
