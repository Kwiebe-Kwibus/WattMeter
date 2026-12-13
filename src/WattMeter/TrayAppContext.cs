using System.Diagnostics;

namespace WattMeter;

public sealed class TrayAppContext : ApplicationContext
{
    private readonly AppSettings _settings;
    private readonly SensorMonitor _monitor;
    private readonly TrayIconRenderer _iconRenderer;
    private readonly NotifyIcon _notifyIcon;
    private readonly FlyoutForm _flyout;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly bool _isElevated;
    private readonly EventWaitHandle _showSignal;
    private readonly CancellationTokenSource _signalCts = new();

    private readonly Dictionary<string, EmaSmoother> _smoothers = new()
    {
        ["cpuW"] = new EmaSmoother(0.5),
        ["cpuC"] = new EmaSmoother(0.5),
        ["igpuW"] = new EmaSmoother(0.5),
        ["igpuC"] = new EmaSmoother(0.5),
        ["dgpuW"] = new EmaSmoother(0.5),
        ["dgpuC"] = new EmaSmoother(0.5),
        ["battW"] = new EmaSmoother(0.5),
        ["wallW"] = new EmaSmoother(0.5),
        ["sysW"] = new EmaSmoother(0.5)
    };

    private readonly Dictionary<string, MetricHistory> _histories = new()
    {
        ["cpuW"] = new MetricHistory(),
        ["cpuC"] = new MetricHistory(),
        ["igpuW"] = new MetricHistory(),
        ["igpuC"] = new MetricHistory(),
        ["dgpuW"] = new MetricHistory(),
        ["dgpuC"] = new MetricHistory(),
        ["battW"] = new MetricHistory(),
        ["wallW"] = new MetricHistory()
    };

    private readonly Dictionary<string, EmaSmoother> _customSmoothers = new(StringComparer.Ordinal);

    private ToolStripMenuItem _autostartItem = null!;
    private ToolStripMenuItem _smoothingItem = null!;
    private ToolStripMenuItem _modeMenu = null!;
    private ToolStripMenuItem _pollMenu = null!;
    private ToolStripMenuItem _cItem = null!;
    private ToolStripMenuItem _fItem = null!;
    private SettingsForm? _settingsForm;
    private string? _lastTooltip;

    public TrayAppContext(bool isElevated)
    {
        _isElevated = isElevated;
        _settings = AppSettings.Load();
        _monitor = new SensorMonitor(isElevated, _settings);
        _iconRenderer = new TrayIconRenderer();

        _flyout = new FlyoutForm(
            _settings,
            ResetMinMax,
            OpenSettingsDialog,
            () => RestartAsAdmin());

        // Ensure window handle exists before background listeners call BeginInvoke.
        _ = _flyout.Handle;

        _notifyIcon = new NotifyIcon
        {
            Visible = true,
            Text = $"WattMeter v{FlyoutForm.AppVersion} — Initializing...",
            ContextMenuStrip = BuildContextMenu()
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                _flyout.ToggleNearTaskbar();
        };

        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\WattMeter_ShowFlyout");
        StartSignalListener();

        _timer = new System.Windows.Forms.Timer { Interval = _settings.PollIntervalMs };
        _timer.Tick += (_, _) => SampleAndRefresh();
        _timer.Start();

        // Prime baseline off the UI thread so launch is instant, then publish first delta ~160ms later.
        _ = Task.Run(async () =>
        {
            try
            {
                StartupManager.RefreshExistingTaskIfNeeded(_isElevated);
                _ = _monitor.Read(_settings);
                await Task.Delay(160, _signalCts.Token);
                if (!_signalCts.IsCancellationRequested)
                    _flyout.BeginInvoke(SampleAndRefresh);
            }
            catch { }
        });
    }

    private void StartSignalListener()
    {
        _ = Task.Run(() =>
        {
            WaitHandle[] handles = [_showSignal, _signalCts.Token.WaitHandle];
            while (!_signalCts.IsCancellationRequested)
            {
                int idx = WaitHandle.WaitAny(handles);
                if (idx == 0 && !_signalCts.IsCancellationRequested)
                {
                    try
                    {
                        _flyout.BeginInvoke(_flyout.ShowNearTaskbar);
                    }
                    catch { }
                }
            }
        });
    }

    private void SampleAndRefresh()
    {
        TelemetrySnapshot raw = _monitor.Read(_settings);
        bool smooth = _settings.SmoothingEnabled;

        CustomSensorReading[] smoothedCustom = raw.CustomSensors.Count > 0
            ? new CustomSensorReading[raw.CustomSensors.Count]
            : [];
        for (int i = 0; i < raw.CustomSensors.Count; i++)
        {
            CustomSensorReading cs = raw.CustomSensors[i];
            if (!_customSmoothers.TryGetValue(cs.Id, out var smoother))
            {
                smoother = new EmaSmoother(0.5);
                _customSmoothers[cs.Id] = smoother;
            }
            double? smoothedVal = smoother.Update(cs.Value, smooth);
            smoothedCustom[i] = cs with { Value = smoothedVal };
        }

        TelemetrySnapshot snap = raw with
        {
            CpuPowerW = _smoothers["cpuW"].Update(raw.CpuPowerW, smooth),
            CpuTempC = _smoothers["cpuC"].Update(raw.CpuTempC, smooth),
            IgpuPowerW = _smoothers["igpuW"].Update(raw.IgpuPowerW, smooth),
            IgpuTempC = _smoothers["igpuC"].Update(raw.IgpuTempC, smooth),
            DgpuPowerW = _smoothers["dgpuW"].Update(raw.DgpuPowerW, smooth),
            DgpuTempC = _smoothers["dgpuC"].Update(raw.DgpuTempC, smooth),
            BatteryPowerW = _smoothers["battW"].Update(raw.BatteryPowerW, smooth),
            WallPowerW = _smoothers["wallW"].Update(raw.WallPowerW, smooth),
            TotalSystemPowerW = _smoothers["sysW"].Update(raw.TotalSystemPowerW, smooth),
            CustomSensors = smoothedCustom
        };

        DateTime now = snap.Timestamp;
        _histories["cpuW"].Add(now, snap.CpuPowerW);
        _histories["cpuC"].Add(now, snap.CpuTempC);
        _histories["igpuW"].Add(now, snap.IgpuPowerW);
        _histories["igpuC"].Add(now, snap.IgpuTempC);
        _histories["dgpuW"].Add(now, snap.DgpuPowerW);
        _histories["dgpuC"].Add(now, snap.DgpuTempC);
        _histories["battW"].Add(now, snap.BatteryPowerW);
        _histories["wallW"].Add(now, snap.WallPowerW);
        for (int i = 0; i < smoothedCustom.Length; i++)
        {
            CustomSensorReading cs = smoothedCustom[i];
            string key = "custom:" + cs.Id;
            if (!_histories.TryGetValue(key, out var hist))
            {
                hist = new MetricHistory();
                _histories[key] = hist;
            }
            hist.Add(now, cs.Value);
        }

        _notifyIcon.Icon = _iconRenderer.Render(snap, _settings);
        string tooltip = BuildTooltip(snap);
        if (tooltip != _lastTooltip)
        {
            _notifyIcon.Text = tooltip;
            _lastTooltip = tooltip;
        }
        _flyout.UpdateData(snap, _settings, _histories);
    }

    private string BuildTooltip(TelemetrySnapshot s)
    {
        bool f = _settings.UseFahrenheit;
        var lines = new List<string>
        {
            $"CPU: {PowerCalculator.FormatWatts(s.CpuPowerW)} {PowerCalculator.FormatTemp(s.CpuTempC, f)}"
        };

        if (s.IgpuName is not null || s.IgpuPowerW.HasValue || s.IgpuTempC.HasValue)
            lines.Add($"iGPU: {PowerCalculator.FormatWatts(s.IgpuPowerW)} {PowerCalculator.FormatTemp(s.IgpuTempC, f)}");

        if (s.DgpuName is not null || s.DgpuPowerW.HasValue || s.DgpuTempC.HasValue)
            lines.Add($"dGPU: {PowerCalculator.FormatWatts(s.DgpuPowerW)} {PowerCalculator.FormatTemp(s.DgpuTempC, f)}");

        if (s.HasBattery)
        {
            string pct = s.BatteryChargePercent.HasValue ? $"{s.BatteryChargePercent.Value:F0}%" : "";
            lines.Add($"Bat: {PowerCalculator.FormatWatts(s.BatteryPowerW, signed: true)} {pct}".TrimEnd());
        }
        else if (s.TotalSystemPowerW.HasValue)
        {
            lines.Add($"Sys: {PowerCalculator.FormatWatts(s.TotalSystemPowerW)}");
        }

        string wall = s.PowerOnline == false
            ? "0W (Battery)"
            : PowerCalculator.FormatWatts(s.WallPowerW, estimated: s.WallPowerIsEstimated);
        lines.Add($"Wall: {wall}");

        string text = string.Join("\n", lines);
        return text.Length <= 127 ? text : text[..127];
    }

    private ContextMenuStrip BuildContextMenu()
    {
        var menu = new ContextMenuStrip
        {
            Renderer = new ToolStripProfessionalRenderer(new DarkMenuColorTable()),
            ForeColor = Color.FromArgb(241, 245, 249),
            BackColor = Color.FromArgb(23, 28, 38),
            ShowImageMargin = true
        };

        var openItem = new ToolStripMenuItem($"Open WattMeter v{FlyoutForm.AppVersion}") { Font = new Font(menu.Font, FontStyle.Bold) };
        openItem.Click += (_, _) => _flyout.ShowNearTaskbar();
        menu.Items.Add(openItem);

        var settingsItem = new ToolStripMenuItem("Settings...");
        settingsItem.Click += (_, _) => OpenSettingsDialog();
        menu.Items.Add(settingsItem);

        menu.Items.Add(new ToolStripSeparator());

        // Tray Icon Mode
        _modeMenu = new ToolStripMenuItem("Tray Icon Metric");
        AddModeItem(_modeMenu, "System W / CPU Temp", TrayDisplayMode.SystemAndCpuTemp);
        AddModeItem(_modeMenu, "Battery ±W / CPU Temp", TrayDisplayMode.BatteryAndCpuTemp);
        AddModeItem(_modeMenu, "Wall W / CPU Temp", TrayDisplayMode.WallAndCpuTemp);
        AddModeItem(_modeMenu, "CPU W / CPU Temp", TrayDisplayMode.CpuPowerAndTemp);
        AddModeItem(_modeMenu, "GPU W / GPU Temp", TrayDisplayMode.GpuPowerAndTemp);
        menu.Items.Add(_modeMenu);

        // Poll Interval
        _pollMenu = new ToolStripMenuItem("Poll Interval");
        AddPollItem(_pollMenu, "1 second", 1000);
        AddPollItem(_pollMenu, "2 seconds (Default)", 2000);
        AddPollItem(_pollMenu, "5 seconds", 5000);
        menu.Items.Add(_pollMenu);

        // Smoothing
        _smoothingItem = new ToolStripMenuItem("Smoothing (EMA)") { Checked = _settings.SmoothingEnabled };
        _smoothingItem.Click += (_, _) =>
        {
            _settings.SmoothingEnabled = !_settings.SmoothingEnabled;
            _smoothingItem.Checked = _settings.SmoothingEnabled;
            _settings.Save();
            SampleAndRefresh();
        };
        menu.Items.Add(_smoothingItem);

        // Temperature Unit
        var unitMenu = new ToolStripMenuItem("Temperature Unit");
        _cItem = new ToolStripMenuItem("Celsius (°C)") { Checked = !_settings.UseFahrenheit };
        _fItem = new ToolStripMenuItem("Fahrenheit (°F)") { Checked = _settings.UseFahrenheit };
        _cItem.Click += (_, _) =>
        {
            _settings.UseFahrenheit = false;
            _settings.Save();
            SampleAndRefresh();
        };
        _fItem.Click += (_, _) =>
        {
            _settings.UseFahrenheit = true;
            _settings.Save();
            SampleAndRefresh();
        };
        unitMenu.DropDownItems.Add(_cItem);
        unitMenu.DropDownItems.Add(_fItem);
        menu.Items.Add(unitMenu);

        menu.Opening += (_, _) => SyncMenuChecks();

        menu.Items.Add(new ToolStripSeparator());

        // Autostart
        _autostartItem = new ToolStripMenuItem("Start with Windows (Silent / No UAC)")
        {
            Checked = StartupManager.IsSilentAutostartEnabled()
        };
        _autostartItem.Click += (_, _) =>
        {
            bool target = !_autostartItem.Checked;
            if (StartupManager.SetSilentAutostart(target, out string err))
            {
                _autostartItem.Checked = target;
            }
            else
            {
                MessageBox.Show(err, "WattMeter Startup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        menu.Items.Add(_autostartItem);

        var resetItem = new ToolStripMenuItem("Reset Min / Max / Avg");
        resetItem.Click += (_, _) => ResetMinMax();
        menu.Items.Add(resetItem);

        var cfgItem = new ToolStripMenuItem("Open settings.json");
        cfgItem.Click += (_, _) => StartupManager.OpenSettingsFile(_settings);
        menu.Items.Add(cfgItem);

        if (!_isElevated)
        {
            var elevateItem = new ToolStripMenuItem("Restart as Administrator");
            elevateItem.Click += (_, _) => RestartAsAdmin();
            menu.Items.Add(elevateItem);
        }

        menu.Items.Add(new ToolStripSeparator());
        var exitItem = new ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => ExitThread();
        menu.Items.Add(exitItem);

        return menu;
    }

    private void AddModeItem(ToolStripMenuItem parent, string label, TrayDisplayMode mode)
    {
        var item = new ToolStripMenuItem(label) { Tag = mode, Checked = _settings.TrayMode == mode };
        item.Click += (_, _) =>
        {
            _settings.SetTrayPreset(mode);
            _settings.Save();
            SampleAndRefresh();
        };
        parent.DropDownItems.Add(item);
    }

    private void AddPollItem(ToolStripMenuItem parent, string label, int intervalMs)
    {
        var item = new ToolStripMenuItem(label) { Tag = intervalMs, Checked = _settings.PollIntervalMs == intervalMs };
        item.Click += (_, _) =>
        {
            _settings.PollIntervalMs = intervalMs;
            _timer.Interval = intervalMs;
            _settings.Save();
        };
        parent.DropDownItems.Add(item);
    }

    private void SyncMenuChecks()
    {
        bool isPreset = !_settings.TrayTopMetric.HasValue && !_settings.TrayBottomMetric.HasValue;
        foreach (ToolStripMenuItem item in _modeMenu.DropDownItems)
            item.Checked = isPreset && item.Tag is TrayDisplayMode m && m == _settings.TrayMode;

        foreach (ToolStripMenuItem item in _pollMenu.DropDownItems)
            item.Checked = item.Tag is int ms && ms == _settings.PollIntervalMs;

        _smoothingItem.Checked = _settings.SmoothingEnabled;
        _cItem.Checked = !_settings.UseFahrenheit;
        _fItem.Checked = _settings.UseFahrenheit;
        _autostartItem.Checked = StartupManager.IsSilentAutostartEnabled();
    }

    private void OpenSettingsDialog()
    {
        if (_settingsForm is { IsDisposed: false })
        {
            _settingsForm.Show();
            _settingsForm.Activate();
            return;
        }

        _settingsForm = new SettingsForm(
            _settings,
            _isElevated,
            () => _monitor.DiscoverAllSensors(_settings),
            () =>
            {
                _timer.Interval = _settings.PollIntervalMs;
                _monitor.SyncActiveCustomSensors(_settings);
                _flyout.RefreshAutostartStatus();
                SampleAndRefresh();
            },
            RestartAsAdmin);
        _settingsForm.Show();
        _settingsForm.Activate();
    }

    private void ResetMinMax()
    {
        foreach (var h in _histories.Values)
            h.ResetMinMaxAvg();
    }

    private bool RestartAsAdmin()
    {
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe)) return false;
        try
        {
            Process.Start(new ProcessStartInfo(exe, "--elevated-child")
            {
                Verb = "runas",
                UseShellExecute = true
            });
            ExitThread();
            return true;
        }
        catch
        {
            // User declined UAC prompt.
            return false;
        }
    }

    protected override void ExitThreadCore()
    {
        _signalCts.Cancel();
        _timer.Stop();
        _timer.Dispose();
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _iconRenderer.Dispose();
        _settingsForm?.Dispose();
        _flyout.Dispose();
        _monitor.Dispose();
        _showSignal.Dispose();
        _signalCts.Dispose();
        base.ExitThreadCore();
    }

    private sealed class DarkMenuColorTable : ProfessionalColorTable
    {
        private static readonly Color MenuBg = Color.FromArgb(23, 28, 38);
        private static readonly Color MenuBorderColor = Color.FromArgb(48, 56, 74);
        private static readonly Color HoverBg = Color.FromArgb(40, 49, 68);

        public override Color MenuBorder => MenuBorderColor;
        public override Color MenuItemBorder => HoverBg;
        public override Color MenuItemSelected => HoverBg;
        public override Color MenuItemSelectedGradientBegin => HoverBg;
        public override Color MenuItemSelectedGradientEnd => HoverBg;
        public override Color MenuStripGradientBegin => MenuBg;
        public override Color MenuStripGradientEnd => MenuBg;
        public override Color ToolStripDropDownBackground => MenuBg;
        public override Color ImageMarginGradientBegin => MenuBg;
        public override Color ImageMarginGradientMiddle => MenuBg;
        public override Color ImageMarginGradientEnd => MenuBg;
        public override Color SeparatorDark => MenuBorderColor;
        public override Color SeparatorLight => MenuBg;
        public override Color CheckBackground => Color.FromArgb(37, 99, 235);
        public override Color CheckSelectedBackground => Color.FromArgb(59, 130, 246);
    }
}
