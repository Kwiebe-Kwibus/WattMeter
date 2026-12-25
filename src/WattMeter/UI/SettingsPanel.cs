using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace WattMeter;

public sealed class SettingsPanel : Control
{
    private sealed record MetricChoice(TrayMetric Value, string Label, string? CustomSensorId = null)
    {
        public override string ToString() => Label;
    }

    private sealed record RowInfo(string Label, int Y, int Height, bool IsLastInCard, Control? PrimaryControl);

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

    private readonly OverlayScrollbar _scrollbar = new();
    private readonly List<(RectangleF Rect, int RowCount)> _cards = [];
    private readonly List<RowInfo> _rows = [];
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
            _autostartToggle.Checked = StartupManager.GetCachedAutostartEnabled();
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
        if (_scrollbar.HandleWheel(e.Delta, 48, Height, ScaleFactor))
        {
            LayoutRows();
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button != MouseButtons.Left) return;

        if (_scrollbar.HandleMouseDown(e.Location, Width, Height, ScaleFactor, this))
        {
            LayoutRows();
            Invalidate();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_scrollbar.HandleMouseMove(e.Location, Height, ScaleFactor))
        {
            LayoutRows();
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_scrollbar.HandleMouseUp(this))
            Invalidate();
    }

    private void LayoutRows()
    {
        if (Width <= 20) return;

        float s = ScaleFactor;
        int rowH = (int)Math.Round(36 * s);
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
        _scrollbar.TotalHeight = (4 + 4 + powerRows) * rowH + cardGap * 2 + (int)Math.Round(4 * s);
        _scrollbar.Clamp(Height);

        int cardW = Width - padX * 2 - (_scrollbar.MaxScrollY(Height) > 0 ? sbReserve : 0);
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
            _cards.Add((new RectangleF(padX, startY - _scrollbar.ScrollY, cardW, rowCount * rowH), rowCount));
            y += cardGap;
        }

        void AddRow(string label, Control ctrl, int ctrlW, int ctrlHeight, bool isLast = false)
        {
            int cy = y - _scrollbar.ScrollY + (rowH - ctrlHeight) / 2;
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
        Font labelFont = AppleTheme.GetFont(11.5f, FontStyle.Regular, s);
        Font metaFont = AppleTheme.GetFont(10.5f, FontStyle.Regular, s);

        foreach (var row in _rows)
        {
            int sy = row.Y - _scrollbar.ScrollY;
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

        _scrollbar.Paint(g, Width, Height, s);
    }
}
