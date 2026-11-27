using System.Runtime.InteropServices;

namespace WattMeter;

public sealed class SettingsForm : Form
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly AppSettings _settings;
    private readonly bool _isElevated;
    private readonly Action _onApplied;
    private readonly Func<bool> _onRestartElevated;

    private readonly ComboBox _topCombo;
    private readonly ComboBox _bottomCombo;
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

    private sealed record MetricChoice(TrayMetric Value, string Label)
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

    public SettingsForm(AppSettings settings, bool isElevated, Action onApplied, Func<bool> onRestartElevated)
    {
        _settings = settings;
        _isElevated = isElevated;
        _onApplied = onApplied;
        _onRestartElevated = onRestartElevated;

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
        (TrayMetric top, TrayMetric bottom) = _settings.GetEffectiveTrayMetrics();
        SelectMetric(_topCombo, top);
        SelectMetric(_bottomCombo, bottom);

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
        if (_topCombo.SelectedItem is MetricChoice top && _bottomCombo.SelectedItem is MetricChoice bottom)
            _settings.SetTrayMetrics(top.Value, bottom.Value);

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

    private static void SelectMetric(ComboBox combo, TrayMetric target)
    {
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is MetricChoice mc && mc.Value == target)
            {
                combo.SelectedIndex = i;
                return;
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
}
