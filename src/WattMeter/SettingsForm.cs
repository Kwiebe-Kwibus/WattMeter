using System.Runtime.InteropServices;

namespace WattMeter;

public sealed class SettingsForm : Form
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly AppSettings _settings;
    private readonly bool _isElevated;
    private readonly Func<IReadOnlyList<DiscoveredSensorInfo>> _discoverSensors;
    private readonly Action _onApplied;
    private readonly Func<bool> _onRestartElevated;
    private List<CustomSensorConfig> _pendingPinned;

    private readonly ComboBox _topCombo;
    private readonly ComboBox _bottomCombo;
    private readonly Label _pinnedSummaryLabel;
    private readonly CheckBox _hideUnitsCheck;
    private readonly CheckBox _transparentTrayCheck;
    private readonly ComboBox _pollCombo;
    private readonly ComboBox _unitCombo;
    private readonly CheckBox _smoothingCheck;
    private readonly CheckBox _autostartCheck;
    private readonly NumericUpDown _efficiencyNum;
    private readonly CheckBox _autoRestCheck;
    private readonly NumericUpDown _restNum;

    private static readonly Color BgColor = Color.FromArgb(18, 21, 28);
    private static readonly Color InputBg = Color.FromArgb(28, 34, 46);
    private static readonly Color AccentBlue = Color.FromArgb(37, 99, 235);
    private static readonly Color TextPrimary = Color.FromArgb(241, 245, 249);
    private static readonly Color TextMuted = Color.FromArgb(148, 163, 184);

    private sealed record MetricChoice(TrayMetric Value, string Label, string? CustomSensorId = null)
    {
        public override string ToString() => Label;
    }

    private sealed record IntChoice(int Value, string Label)
    {
        public override string ToString() => Label;
    }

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

    public SettingsForm(
        AppSettings settings,
        bool isElevated,
        Func<IReadOnlyList<DiscoveredSensorInfo>> discoverSensors,
        Action onApplied,
        Func<bool> onRestartElevated)
    {
        _settings = settings;
        _isElevated = isElevated;
        _discoverSensors = discoverSensors;
        _onApplied = onApplied;
        _onRestartElevated = onRestartElevated;
        _pendingPinned = [.. settings.GetPinnedSensors()];

        Text = $"WattMeter v{FlyoutForm.AppVersion} — Settings";
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = BgColor;
        ForeColor = TextPrimary;
        Font = new Font("Segoe UI", 9.5f);
        Padding = new Padding(16);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var layout = new TableLayoutPanel
        {
            ColumnCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _topCombo = CreateDarkCombo(MetricChoices, "Tray icon top line metric");
        _bottomCombo = CreateDarkCombo(MetricChoices, "Tray icon bottom line metric");
        _pinnedSummaryLabel = new Label
        {
            AutoSize = true,
            ForeColor = TextMuted,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(8, 6, 0, 6)
        };
        var pickSensorsBtn = CreateButton("Manage System Sensors...", InputBg, TextPrimary, "Pick additional hardware sensors");
        pickSensorsBtn.Margin = new Padding(0, 4, 0, 4);
        pickSensorsBtn.Click += (_, _) => OpenSensorPicker();
        var sensorsPanel = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = new Padding(0, 2, 0, 2)
        };
        sensorsPanel.Controls.Add(pickSensorsBtn);
        sensorsPanel.Controls.Add(_pinnedSummaryLabel);
        _hideUnitsCheck = CreateCheck("Hide unit suffixes in tray (e.g. 17 instead of 17W)", "Hide unit suffixes in tray");
        _transparentTrayCheck = CreateCheck("Transparent tray background (larger numbers)", "Transparent tray background");
        _pollCombo = CreateDarkCombo(new IntChoice[]
        {
            new(1000, "1 second"),
            new(2000, "2 seconds (Default)"),
            new(5000, "5 seconds")
        }, "Sensor polling interval");
        _unitCombo = CreateDarkCombo(new[] { "Celsius (°C)", "Fahrenheit (°F)" }, "Temperature unit");

        _smoothingCheck = CreateCheck("Smooth readings (3-sample EMA)", "Smooth readings");
        _autostartCheck = CreateCheck("Start with Windows (Silent / No UAC)", "Start with Windows without UAC");

        _efficiencyNum = new NumericUpDown
        {
            Minimum = 50,
            Maximum = 100,
            AutoSize = true,
            MinimumSize = new Size(90, 0),
            BackColor = InputBg,
            ForeColor = TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            AccessibleName = "Adapter efficiency percentage"
        };

        _autoRestCheck = CreateCheck("Auto (8W laptop / 25W desktop)", "Auto system base power");
        _restNum = new NumericUpDown
        {
            Minimum = 0,
            Maximum = 150,
            DecimalPlaces = 1,
            Increment = 1,
            AutoSize = true,
            MinimumSize = new Size(90, 0),
            BackColor = InputBg,
            ForeColor = TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            AccessibleName = "System base power in watts"
        };
        _autoRestCheck.CheckedChanged += (_, _) => _restNum.Visible = !_autoRestCheck.Checked;

        int row = 0;
        AddRow(layout, row++, "Tray Icon — Top Line:", _topCombo);
        AddRow(layout, row++, "Tray Icon — Bottom Line:", _bottomCombo);
        AddRow(layout, row++, "System Sensors:", sensorsPanel);
        AddRow(layout, row++, "Tray Readability:", _hideUnitsCheck);
        AddRow(layout, row++, "Tray Style:", _transparentTrayCheck);
        AddRow(layout, row++, "Poll Interval:", _pollCombo);
        AddRow(layout, row++, "Temperature Unit:", _unitCombo);
        AddRow(layout, row++, "Smoothing:", _smoothingCheck);
        AddRow(layout, row++, "Startup:", _autostartCheck);
        AddRow(layout, row++, "Adapter Efficiency (%):", _efficiencyNum);

        var restPanel = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, 4, 0, 4)
        };
        restPanel.Controls.Add(_autoRestCheck);
        restPanel.Controls.Add(_restNum);
        AddRow(layout, row++, "System Base Power (W):", restPanel);

        if (!_isElevated)
        {
            var warn = new Label
            {
                Text = "Running without Admin: enabling Windows autostart requires Administrator.",
                ForeColor = Color.FromArgb(251, 191, 36),
                AutoSize = true,
                Margin = new Padding(0, 6, 0, 2)
            };
            layout.Controls.Add(warn, 0, row);
            layout.SetColumnSpan(warn, 2);
            row++;
        }

        // Action Buttons
        var btnBar = new TableLayoutPanel
        {
            ColumnCount = 3,
            Dock = DockStyle.Fill,
            AutoSize = true,
            Margin = new Padding(0, 14, 0, 0)
        };
        btnBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        btnBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        btnBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var jsonBtn = CreateButton("Open settings.json", InputBg, TextMuted, "Open raw settings JSON file");
        jsonBtn.Anchor = AnchorStyles.Left;
        jsonBtn.Click += (_, _) => StartupManager.OpenSettingsFile(_settings);

        var cancelBtn = CreateButton("Cancel", InputBg, TextPrimary, "Cancel changes");
        cancelBtn.Click += (_, _) => Close();

        var saveBtn = CreateButton("Save & Apply", AccentBlue, Color.White, "Save and apply settings");
        saveBtn.Margin = new Padding(8, 0, 0, 0);
        saveBtn.Click += (_, _) => SaveAndApply();

        btnBar.Controls.Add(jsonBtn, 0, 0);
        btnBar.Controls.Add(cancelBtn, 1, 0);
        btnBar.Controls.Add(saveBtn, 2, 0);

        layout.Controls.Add(btnBar, 0, row);
        layout.SetColumnSpan(btnBar, 2);

        Controls.Add(layout);
        AcceptButton = saveBtn;
        CancelButton = cancelBtn;

        LoadFromSettings();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            int dark = 1;
            DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
        }
        catch { }
    }

    private void LoadFromSettings()
    {
        RebuildMetricCombos();
        (TrayMetric top, TrayMetric bottom) = _settings.GetEffectiveTrayMetrics();
        SelectMetric(_topCombo, top, _settings.TrayTopCustomSensorId);
        SelectMetric(_bottomCombo, bottom, _settings.TrayBottomCustomSensorId);
        UpdatePinnedSummary();

        for (int i = 0; i < _pollCombo.Items.Count; i++)
        {
            if (_pollCombo.Items[i] is IntChoice ic && ic.Value == _settings.PollIntervalMs)
            {
                _pollCombo.SelectedIndex = i;
                break;
            }
        }

        _unitCombo.SelectedIndex = _settings.UseFahrenheit ? 1 : 0;
        _hideUnitsCheck.Checked = _settings.HideTrayUnits;
        _transparentTrayCheck.Checked = _settings.TransparentTrayIcon;
        _smoothingCheck.Checked = _settings.SmoothingEnabled;
        _autostartCheck.Checked = StartupManager.IsSilentAutostartEnabled();
        _efficiencyNum.Value = (decimal)Math.Round(_settings.AdapterEfficiency * 100);
        _autoRestCheck.Checked = !_settings.RestOfSystemWatts.HasValue;
        _restNum.Value = (decimal)(_settings.RestOfSystemWatts ?? 8.0);
        _restNum.Visible = !_autoRestCheck.Checked;
    }

    private void SaveAndApply()
    {
        _settings.SetPinnedSensors(_pendingPinned);
        if (_topCombo.SelectedItem is MetricChoice top && _bottomCombo.SelectedItem is MetricChoice bottom)
            _settings.SetTrayMetrics(top.Value, bottom.Value, top.CustomSensorId, bottom.CustomSensorId);

        if (_pollCombo.SelectedItem is IntChoice poll)
            _settings.PollIntervalMs = poll.Value;

        _settings.UseFahrenheit = _unitCombo.SelectedIndex == 1;
        _settings.HideTrayUnits = _hideUnitsCheck.Checked;
        _settings.TransparentTrayIcon = _transparentTrayCheck.Checked;
        _settings.SmoothingEnabled = _smoothingCheck.Checked;
        _settings.AdapterEfficiency = (double)_efficiencyNum.Value / 100.0;
        _settings.RestOfSystemWatts = _autoRestCheck.Checked ? null : (double)_restNum.Value;
        _settings.Save();

        bool currentAuto = StartupManager.IsSilentAutostartEnabled();
        if (_autostartCheck.Checked != currentAuto)
        {
            if (!StartupManager.SetSilentAutostart(_autostartCheck.Checked, out string err))
            {
                if (!_isElevated)
                {
                    var res = MessageBox.Show(
                        "Silent Windows autostart requires Administrator privileges.\nRestart WattMeter as Administrator now?",
                        "WattMeter Startup",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Information);
                    if (res == DialogResult.Yes && _onRestartElevated())
                        return;
                    _autostartCheck.Checked = currentAuto;
                }
                else
                {
                    MessageBox.Show(err, "WattMeter Startup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    _autostartCheck.Checked = currentAuto;
                }
            }
        }

        _onApplied();
        Close();
    }

    private void OpenSensorPicker()
    {
        using var picker = new SensorPickerForm(_discoverSensors, _pendingPinned, _settings.UseFahrenheit);
        if (picker.ShowDialog(this) != DialogResult.OK)
            return;

        _pendingPinned = [.. picker.SelectedSensors];
        UpdatePinnedSummary();

        var curTop = _topCombo.SelectedItem as MetricChoice;
        var curBot = _bottomCombo.SelectedItem as MetricChoice;
        RebuildMetricCombos();
        SelectMetric(_topCombo, curTop?.Value ?? TrayMetric.SystemWatts, curTop?.CustomSensorId);
        SelectMetric(_bottomCombo, curBot?.Value ?? TrayMetric.CpuTemp, curBot?.CustomSensorId);
    }

    private void UpdatePinnedSummary()
    {
        _pinnedSummaryLabel.Text = _pendingPinned.Count == 0
            ? "None pinned (zero extra polling)"
            : $"{_pendingPinned.Count} pinned";
    }

    private void RebuildMetricCombos()
    {
        RebuildCombo(_topCombo);
        RebuildCombo(_bottomCombo);
    }

    private void RebuildCombo(ComboBox combo)
    {
        combo.Items.Clear();
        foreach (var mc in MetricChoices)
            combo.Items.Add(mc);
        foreach (var cs in _pendingPinned)
        {
            string hw = string.IsNullOrWhiteSpace(cs.HardwareName) ? "" : $" ({cs.HardwareName})";
            combo.Items.Add(new MetricChoice(TrayMetric.Custom, $"Custom: {cs.Label}{hw}", cs.Id));
        }
    }

    private static void SelectMetric(ComboBox combo, TrayMetric target, string? customSensorId)
    {
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is MetricChoice mc && mc.Value == target)
            {
                if (target != TrayMetric.Custom || mc.CustomSensorId == customSensorId)
                {
                    combo.SelectedIndex = i;
                    return;
                }
            }
        }
        combo.SelectedIndex = 0;
    }

    private static ComboBox CreateDarkCombo<T>(IEnumerable<T> items, string accessibleName) where T : notnull
    {
        var cb = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            DrawMode = DrawMode.OwnerDrawFixed,
            BackColor = InputBg,
            ForeColor = TextPrimary,
            FlatStyle = FlatStyle.Flat,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            MinimumSize = new Size(220, 0),
            Margin = new Padding(0, 4, 0, 4),
            AccessibleName = accessibleName
        };
        foreach (var item in items) cb.Items.Add(item);

        cb.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            using var bg = new SolidBrush(selected ? AccentBlue : InputBg);
            e.Graphics.FillRectangle(bg, e.Bounds);
            string text = cb.Items[e.Index]?.ToString() ?? "";
            var padded = new Rectangle(e.Bounds.X + 4, e.Bounds.Y, Math.Max(1, e.Bounds.Width - 4), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, text, cb.Font, padded, TextPrimary, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
            if ((e.State & DrawItemState.Focus) != 0)
                ControlPaint.DrawFocusRectangle(e.Graphics, e.Bounds);
        };

        return cb;
    }

    private static CheckBox CreateCheck(string text, string accessibleName) => new()
    {
        Text = text,
        AutoSize = true,
        ForeColor = TextPrimary,
        Margin = new Padding(0, 6, 8, 6),
        AccessibleName = accessibleName
    };

    private static Button CreateButton(string text, Color bg, Color fg, string accessibleName)
    {
        var btn = new Button
        {
            Text = text,
            AutoSize = true,
            FlatStyle = FlatStyle.Flat,
            BackColor = bg,
            ForeColor = fg,
            Padding = new Padding(10, 4, 10, 4),
            AccessibleName = accessibleName
        };
        btn.FlatAppearance.BorderColor = Color.FromArgb(48, 56, 74);
        btn.FlatAppearance.BorderSize = 1;
        btn.FlatAppearance.MouseOverBackColor = ControlPaint.Light(bg, 0.15f);
        btn.FlatAppearance.MouseDownBackColor = ControlPaint.Dark(bg, 0.1f);
        return btn;
    }

    private static void AddRow(TableLayoutPanel layout, int row, string labelText, Control control)
    {
        var label = new Label
        {
            Text = labelText,
            AutoSize = true,
            ForeColor = TextMuted,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 6, 14, 6)
        };
        layout.Controls.Add(label, 0, row);
        layout.Controls.Add(control, 1, row);
    }

    private sealed class SensorPickerForm : Form
    {
        private readonly Func<IReadOnlyList<DiscoveredSensorInfo>> _discover;
        private readonly bool _useFahrenheit;
        private readonly TextBox _filterBox;
        private readonly SensorListControl _listControl;
        private readonly Label _statusLabel;
        private readonly Dictionary<string, CustomSensorConfig> _selected = new(StringComparer.Ordinal);
        private IReadOnlyList<DiscoveredSensorInfo> _allSensors = [];

        private static readonly Color PickerBg = Color.FromArgb(15, 18, 24);
        private static readonly Color RowHoverBg = Color.FromArgb(26, 32, 44);
        private static readonly Color RowSelectedBg = Color.FromArgb(24, 38, 64);
        private static readonly Color DividerCol = Color.FromArgb(34, 41, 56);
        private static readonly Color BorderCol = Color.FromArgb(46, 56, 76);

        public IReadOnlyList<CustomSensorConfig> SelectedSensors => [.. _selected.Values];

        public SensorPickerForm(
            Func<IReadOnlyList<DiscoveredSensorInfo>> discover,
            IEnumerable<CustomSensorConfig> initialSelected,
            bool useFahrenheit)
        {
            _discover = discover;
            _useFahrenheit = useFahrenheit;
            foreach (var cfg in initialSelected)
                _selected[cfg.Id] = cfg;

            Text = "WattMeter — System Sensors";
            AutoScaleMode = AutoScaleMode.Dpi;
            FormBorderStyle = FormBorderStyle.Sizable;
            Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            float initScale = Math.Max(1.0f, DeviceDpi / 96f);
            MinimumSize = new Size((int)Math.Round(600 * initScale), (int)Math.Round(460 * initScale));
            Size = new Size(
                Math.Min((int)Math.Round(wa.Width * 0.85), (int)Math.Round(820 * initScale)),
                Math.Min((int)Math.Round(wa.Height * 0.85), (int)Math.Round(680 * initScale)));
            StartPosition = FormStartPosition.CenterParent;
            BackColor = PickerBg;
            ForeColor = TextPrimary;
            Font = new Font("Segoe UI", 9.5f);
            Padding = new Padding(14);

            var topBar = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Top, AutoSize = true, Margin = new Padding(0, 0, 0, 10) };
            topBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            topBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            var searchWrap = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = InputBg,
                Padding = new Padding(8, 6, 8, 6),
                AutoSize = true
            };
            searchWrap.Paint += (_, e) =>
            {
                using var pen = new Pen(BorderCol, 1f);
                e.Graphics.DrawRectangle(pen, 0, 0, searchWrap.Width - 1, searchWrap.Height - 1);
            };

            _filterBox = new TextBox
            {
                Dock = DockStyle.Fill,
                BackColor = InputBg,
                ForeColor = TextPrimary,
                BorderStyle = BorderStyle.None,
                PlaceholderText = "Filter sensors (e.g. Fan, NVMe, Clock, Core, Network)...",
                AccessibleName = "Filter system sensors"
            };
            _filterBox.TextChanged += (_, _) => PopulateList();
            searchWrap.Controls.Add(_filterBox);

            var rescanBtn = CreateButton("Rescan", InputBg, TextPrimary, "Rescan all hardware sensors");
            rescanBtn.Margin = new Padding(8, 0, 0, 0);
            rescanBtn.Click += (_, _) => LoadSensors();

            topBar.Controls.Add(searchWrap, 0, 0);
            topBar.Controls.Add(rescanBtn, 1, 0);

            var listWrap = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = PickerBg,
                Padding = new Padding(1)
            };
            listWrap.Paint += (_, e) =>
            {
                using var pen = new Pen(BorderCol, 1f);
                e.Graphics.DrawRectangle(pen, 0, 0, listWrap.Width - 1, listWrap.Height - 1);
            };

            _listControl = new SensorListControl(_selected, _useFahrenheit, OnSelectionChanged)
            {
                Dock = DockStyle.Fill,
                AccessibleName = "System sensors list"
            };
            DpiChanged += (_, _) => _listControl.Invalidate();
            listWrap.Controls.Add(_listControl);

            var bottomBar = new TableLayoutPanel { ColumnCount = 3, Dock = DockStyle.Bottom, AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
            bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _statusLabel = new Label { AutoSize = true, ForeColor = TextMuted, Anchor = AnchorStyles.Left };
            var cancelBtn = CreateButton("Cancel", InputBg, TextPrimary, "Cancel sensor selection");
            cancelBtn.DialogResult = DialogResult.Cancel;
            var okBtn = CreateButton("Use Selected", AccentBlue, Color.White, "Apply selected sensors");
            okBtn.Margin = new Padding(8, 0, 0, 0);
            okBtn.DialogResult = DialogResult.OK;

            bottomBar.Controls.Add(_statusLabel, 0, 0);
            bottomBar.Controls.Add(cancelBtn, 1, 0);
            bottomBar.Controls.Add(okBtn, 2, 0);

            Controls.Add(listWrap);
            Controls.Add(topBar);
            Controls.Add(bottomBar);
            AcceptButton = okBtn;
            CancelButton = cancelBtn;

            LoadSensors();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int dark = 1;
                DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
            }
            catch { }
        }

        private void LoadSensors()
        {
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
            UpdateStatus();
        }

        private void OnSelectionChanged() => UpdateStatus();

        private void UpdateStatus() =>
            _statusLabel.Text = $"{_selected.Count} selected · showing {_listControl.SensorCount} of {_allSensors.Count} sensors";

        private sealed class SensorListControl : Control
        {
            private sealed record SensorGroup(string Key, string Title, string Category, List<DiscoveredSensorInfo> Sensors);
            private readonly record struct RowEntry(bool IsHeader, SensorGroup? Group, DiscoveredSensorInfo? Sensor, int Y, int Height);

            private readonly Dictionary<string, CustomSensorConfig> _selected;
            private readonly bool _useFahrenheit;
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

            public SensorListControl(Dictionary<string, CustomSensorConfig> selected, bool useFahrenheit, Action onChanged)
            {
                _selected = selected;
                _useFahrenheit = useFahrenheit;
                _onChanged = onChanged;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
                BackColor = PickerBg;
            }

            private float ScaleFactor => Math.Max(1.0f, DeviceDpi / 96f);
            private int HeaderHeight => (int)Math.Round(34 * ScaleFactor);
            private int SensorRowHeight => (int)Math.Round(50 * ScaleFactor);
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
                        string title = $"{s.HardwareName} · {cat}";
                        grp = new SensorGroup(key, title, cat, []);
                        byGroup[key] = grp;
                    }
                    grp.Sensors.Add(s);
                }

                _groups = [.. byGroup.Values.OrderBy(g => GroupSortOrder(g.Sensors[0].HardwareType)).ThenBy(g => g.Title, StringComparer.OrdinalIgnoreCase)];
                foreach (var grp in _groups)
                    grp.Sensors.Sort((a, b) =>
                    {
                        int t = SensorTypeOrder(a.SensorType).CompareTo(SensorTypeOrder(b.SensorType));
                        return t != 0 ? t : StringComparer.OrdinalIgnoreCase.Compare(a.Label, b.Label);
                    });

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

                // Proportional pixel scroll works smoothly for both discrete mouse wheels and precision touchpads.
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
                if (_hoverIndex != -1)
                {
                    _hoverIndex = -1;
                    Invalidate();
                }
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
                if (_draggingThumb)
                {
                    _draggingThumb = false;
                    Capture = false;
                }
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
                int thumbH = Math.Max((int)Math.Round(28 * ScaleFactor), (int)Math.Round((double)Height / total * Height));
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
                g.Clear(PickerBg);
                if (_rows.Count == 0 || Width <= 4 || Height <= 4) return;

                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

                float scale = ScaleFactor;
                int sbSpace = MaxScrollY > 0 ? ScrollbarWidth + 4 : 0;
                int contentW = Width - sbSpace;

                using var hdrFont = new Font("Segoe UI", 11f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
                using var hdrCountFont = new Font("Segoe UI", 10f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
                using var titleFont = new Font("Segoe UI", 12.5f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
                using var subFont = new Font("Segoe UI", 10.5f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
                using var valFont = new Font("Segoe UI", 12.5f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
                using var titleBrush = new SolidBrush(TextPrimary);
                using var subBrush = new SolidBrush(TextMuted);
                using var hdrBgBrush = new SolidBrush(Color.FromArgb(22, 27, 37));
                using var hdrHoverBrush = new SolidBrush(Color.FromArgb(30, 37, 50));
                using var liveValBrush = new SolidBrush(Color.FromArgb(56, 189, 248));
                using var divPen = new Pen(DividerCol, 1f);
                using var boxPen = new Pen(BorderCol, Math.Max(1f, 1.5f * scale));
                using var accentBrush = new SolidBrush(AccentBlue);
                using var checkPen = new Pen(Color.White, Math.Max(1.5f, 2f * scale));
                using var rightFmt = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
                using var leftCenterFmt = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
                using var trimFmt = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

                int padX = (int)Math.Round(12 * scale);
                int boxSize = (int)Math.Round(16 * scale);
                int valW = (int)Math.Round(110 * scale);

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
                            : $"{row.Group.Sensors.Count}";

                        g.DrawString($"{chevron}  {row.Group.Title}", hdrFont, titleBrush, new RectangleF(padX, y, contentW - padX * 2 - 95 * scale, row.Height), leftCenterFmt);
                        g.DrawString(countText, hdrCountFont, selInGroup > 0 ? liveValBrush : subBrush, new RectangleF(contentW - 105 * scale, y, 95 * scale - padX + 10 * scale, row.Height), rightFmt);
                        continue;
                    }

                    if (row.Sensor is not { } s) continue;

                    bool isChecked = _selected.ContainsKey(s.Id);
                    bool isHovered = i == _hoverIndex;
                    Color bg = isChecked
                        ? (isHovered ? Color.FromArgb(30, 48, 82) : RowSelectedBg)
                        : (isHovered ? RowHoverBg : PickerBg);

                    if (bg != PickerBg)
                    {
                        using var bgBrush = new SolidBrush(bg);
                        g.FillRectangle(bgBrush, rowRect);
                    }

                    g.DrawLine(divPen, padX, rowRect.Bottom - 1, contentW - padX, rowRect.Bottom - 1);

                    int boxX = padX + (int)Math.Round(6 * scale);
                    int boxY = y + (row.Height - boxSize) / 2;
                    var boxRect = new Rectangle(boxX, boxY, boxSize, boxSize);

                    if (isChecked)
                    {
                        g.FillRectangle(accentBrush, boxRect);
                        g.DrawLines(checkPen, new Point[]
                        {
                            new(boxX + (int)Math.Round(3 * scale), boxY + (int)Math.Round(8 * scale)),
                            new(boxX + (int)Math.Round(7 * scale), boxY + (int)Math.Round(12 * scale)),
                            new(boxX + (int)Math.Round(13 * scale), boxY + (int)Math.Round(4 * scale))
                        });
                    }
                    else
                    {
                        g.DrawRectangle(boxPen, boxRect);
                    }

                    string valText = PowerCalculator.FormatSensorValue(s.Value, s.SensorType, _useFahrenheit);
                    int textX = boxRect.Right + padX;
                    int textW = Math.Max(40, contentW - textX - valW - padX);
                    string subText = s.IsTrackedByDefault ? $"{s.SensorType} · Tracked in Power tab" : s.SensorType;

                    g.DrawString(s.Label, titleFont, titleBrush, new RectangleF(textX, y + 6f * scale, textW, 20f * scale), trimFmt);
                    g.DrawString(subText, subFont, s.IsTrackedByDefault ? liveValBrush : subBrush, new RectangleF(textX, y + 26f * scale, textW, 18f * scale), trimFmt);
                    g.DrawString(valText, valFont, s.Value.HasValue ? liveValBrush : subBrush, new RectangleF(contentW - valW - padX, y, valW, row.Height), rightFmt);
                }

                if (MaxScrollY > 0)
                {
                    (int thumbY, int thumbH) = GetThumbMetrics();
                    int thumbW = Math.Max(4, (int)Math.Round(6 * scale));
                    int thumbX = Width - thumbW - (int)Math.Round(3 * scale);
                    using var thumbBrush = new SolidBrush(_draggingThumb ? Color.FromArgb(100, 116, 139) : Color.FromArgb(62, 74, 96));
                    g.FillRectangle(thumbBrush, thumbX, thumbY + 2, thumbW, Math.Max(12, thumbH - 4));
                }
            }
        }
    }
}
