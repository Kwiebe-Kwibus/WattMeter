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
        ["battAbsW"] = new MetricHistory(),
        ["wallW"] = new MetricHistory()
    };

    private ToolStripMenuItem _autostartItem = null!;
    private ToolStripMenuItem _smoothingItem = null!;

    public TrayAppContext(bool isElevated)
    {
        _isElevated = isElevated;
        _settings = AppSettings.Load();
        _monitor = new SensorMonitor(isElevated);
        _iconRenderer = new TrayIconRenderer();

        _flyout = new FlyoutForm(
            _settings,
            ResetMinMax,
            () => StartupManager.OpenSettingsFile(_settings));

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

        SampleAndRefresh();
    }

    private void StartSignalListener()
    {
        var control = new Control();
        control.CreateControl();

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
            TotalSystemPowerW = _smoothers["sysW"].Update(raw.TotalSystemPowerW, smooth)
        };

        DateTime now = snap.Timestamp;
        _histories["cpuW"].Add(now, snap.CpuPowerW);
        _histories["cpuC"].Add(now, snap.CpuTempC);
        _histories["igpuW"].Add(now, snap.IgpuPowerW);
        _histories["igpuC"].Add(now, snap.IgpuTempC);
        _histories["dgpuW"].Add(now, snap.DgpuPowerW);
        _histories["dgpuC"].Add(now, snap.DgpuTempC);
        _histories["battAbsW"].Add(now, snap.BatteryPowerW.HasValue ? Math.Abs(snap.BatteryPowerW.Value) : null);
        _histories["wallW"].Add(now, snap.WallPowerW);

        _notifyIcon.Icon = _iconRenderer.Render(snap, _settings);
        _notifyIcon.Text = BuildTooltip(snap);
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
        var menu = new ContextMenuStrip();

        var openItem = new ToolStripMenuItem($"Open WattMeter v{FlyoutForm.AppVersion}") { Font = new Font(menu.Font, FontStyle.Bold) };
        openItem.Click += (_, _) => _flyout.ShowNearTaskbar();
        menu.Items.Add(openItem);
        menu.Items.Add(new ToolStripSeparator());

        // Tray Icon Mode
        var modeMenu = new ToolStripMenuItem("Tray Icon Metric");
        AddModeItem(modeMenu, "System W / CPU Temp", TrayDisplayMode.SystemAndCpuTemp);
        AddModeItem(modeMenu, "Battery ±W / CPU Temp", TrayDisplayMode.BatteryAndCpuTemp);
        AddModeItem(modeMenu, "Wall W / CPU Temp", TrayDisplayMode.WallAndCpuTemp);
        AddModeItem(modeMenu, "CPU W / CPU Temp", TrayDisplayMode.CpuPowerAndTemp);
        AddModeItem(modeMenu, "GPU W / GPU Temp", TrayDisplayMode.GpuPowerAndTemp);
        menu.Items.Add(modeMenu);

        // Poll Interval
        var pollMenu = new ToolStripMenuItem("Poll Interval");
        AddPollItem(pollMenu, "1 second", 1000);
        AddPollItem(pollMenu, "2 seconds (Default)", 2000);
        AddPollItem(pollMenu, "5 seconds", 5000);
        menu.Items.Add(pollMenu);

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
        var cItem = new ToolStripMenuItem("Celsius (°C)") { Checked = !_settings.UseFahrenheit };
        var fItem = new ToolStripMenuItem("Fahrenheit (°F)") { Checked = _settings.UseFahrenheit };
        cItem.Click += (_, _) =>
        {
            _settings.UseFahrenheit = false;
            cItem.Checked = true;
            fItem.Checked = false;
            _settings.Save();
            SampleAndRefresh();
        };
        fItem.Click += (_, _) =>
        {
            _settings.UseFahrenheit = true;
            cItem.Checked = false;
            fItem.Checked = true;
            _settings.Save();
            SampleAndRefresh();
        };
        unitMenu.DropDownItems.Add(cItem);
        unitMenu.DropDownItems.Add(fItem);
        menu.Items.Add(unitMenu);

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
        var item = new ToolStripMenuItem(label) { Checked = _settings.TrayMode == mode };
        item.Click += (_, _) =>
        {
            _settings.TrayMode = mode;
            foreach (ToolStripMenuItem sibling in parent.DropDownItems) sibling.Checked = false;
            item.Checked = true;
            _settings.Save();
            SampleAndRefresh();
        };
        parent.DropDownItems.Add(item);
    }

    private void AddPollItem(ToolStripMenuItem parent, string label, int intervalMs)
    {
        var item = new ToolStripMenuItem(label) { Checked = _settings.PollIntervalMs == intervalMs };
        item.Click += (_, _) =>
        {
            _settings.PollIntervalMs = intervalMs;
            _timer.Interval = intervalMs;
            foreach (ToolStripMenuItem sibling in parent.DropDownItems) sibling.Checked = false;
            item.Checked = true;
            _settings.Save();
        };
        parent.DropDownItems.Add(item);
    }

    private void ResetMinMax()
    {
        foreach (var h in _histories.Values)
            h.ResetMinMaxAvg();
    }

    private void RestartAsAdmin()
    {
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe)) return;
        try
        {
            Process.Start(new ProcessStartInfo(exe, "--elevated-child")
            {
                Verb = "runas",
                UseShellExecute = true
            });
            ExitThread();
        }
        catch
        {
            // User declined UAC prompt.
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
        _flyout.Dispose();
        _monitor.Dispose();
        _showSignal.Dispose();
        _signalCts.Dispose();
        base.ExitThreadCore();
    }
}
