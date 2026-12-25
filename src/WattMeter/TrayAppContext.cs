using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;

namespace WattMeter;

public sealed class TrayAppContext : ApplicationContext
{
    private readonly AppSettings _settings;
    private readonly SensorMonitor _monitor;
    private readonly TrayIconRenderer _iconRenderer;
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _contextMenu;
    private readonly FlyoutForm _flyout;
    private readonly bool _isElevated;
    private readonly EventWaitHandle _showSignal;
    private readonly CancellationTokenSource _signalCts = new();
    private readonly SemaphoreSlim _pollWake = new(0, 1);
    private readonly Task _pollTask;
    private volatile int _pollIntervalMs;
    private TelemetrySnapshot? _lastRawSnapshot;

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
        ["wallW"] = new MetricHistory(),
        ["sysW"] = new MetricHistory()
    };

    private readonly Dictionary<string, EmaSmoother> _customSmoothers = new(StringComparer.Ordinal);

    private int _iconRenderGeneration;
    private Font? _openMenuFont;
    private ToolStripMenuItem _autostartItem = null!;
    private ToolStripMenuItem _smoothingItem = null!;
    private ToolStripMenuItem _modeMenu = null!;
    private ToolStripMenuItem _pollMenu = null!;
    private ToolStripMenuItem _cItem = null!;
    private ToolStripMenuItem _fItem = null!;
    private string? _lastTooltip;

    public TrayAppContext(bool isElevated)
    {
        _isElevated = isElevated;
        _settings = AppSettings.Load();
        _pollIntervalMs = _settings.PollIntervalMs;
        _monitor = new SensorMonitor(isElevated, _settings);
        _iconRenderer = new TrayIconRenderer();

        _flyout = new FlyoutForm(
            _settings,
            ResetMinMax,
            () => RestartAsAdmin(),
            isElevated,
            () => _monitor.DiscoverAllSensors(_settings),
            OnSettingsChanged);

        // Ensure window handle exists before background listeners call BeginInvoke.
        _ = _flyout.Handle;

        _contextMenu = BuildContextMenu();
        _notifyIcon = new NotifyIcon
        {
            Visible = true,
            Text = $"WattMeter v{FlyoutForm.AppVersion} — Initializing...",
            ContextMenuStrip = _contextMenu
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                _flyout.ToggleNearTaskbar();
        };

        _showSignal = CreateShowSignalEvent();
        StartSignalListener();
        _pollTask = Task.Run(PollLoopAsync);
    }

    private static EventWaitHandle CreateShowSignalEvent()
    {
        try
        {
            var security = new EventWaitHandleSecurity();
            using var identity = WindowsIdentity.GetCurrent();
            if (identity.User is not null)
            {
                security.AddAccessRule(new EventWaitHandleAccessRule(
                    identity.User,
                    EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize,
                    AccessControlType.Allow));
            }
            security.AddAccessRule(new EventWaitHandleAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                EventWaitHandleRights.FullControl,
                AccessControlType.Allow));

            return EventWaitHandleAcl.Create(
                initialState: false,
                mode: EventResetMode.AutoReset,
                name: Program.ShowEventName,
                createdNew: out _,
                eventSecurity: security);
        }
        catch
        {
            return new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowEventName);
        }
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
                    PostToUi(_flyout.ShowNearTaskbar);
                }
            }
        });
    }

    private async Task PollLoopAsync()
    {
        CancellationToken ct = _signalCts.Token;
        try
        {
            StartupManager.RefreshExistingTaskIfNeeded(_isElevated);
            if (!StartupManager.IsCacheInitialized)
                StartupManager.RefreshAutostartCache();
            PostToUi(_flyout.RefreshAutostartStatus);

            // Prime energy/rate baselines off the UI thread, then publish the first real delta shortly after.
            _ = _monitor.Read(_settings);
            await Task.Delay(160, ct).ConfigureAwait(false);

            while (!ct.IsCancellationRequested)
            {
                TelemetrySnapshot raw = _monitor.Read(_settings);
                PostToUi(() => ApplySnapshot(raw));
                try
                {
                    await _pollWake.WaitAsync(_pollIntervalMs, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    private void TriggerImmediatePoll()
    {
        if (_signalCts.IsCancellationRequested) return;
        try
        {
            if (_pollWake.CurrentCount == 0)
                _pollWake.Release();
        }
        catch (ObjectDisposedException) { }
        catch (SemaphoreFullException) { }
    }

    private void PostToUi(Action action)
    {
        if (_signalCts.IsCancellationRequested || _flyout.IsDisposed || !_flyout.IsHandleCreated)
            return;
        try
        {
            _flyout.BeginInvoke(action);
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private void ApplySnapshot(TelemetrySnapshot raw)
    {
        if (_signalCts.IsCancellationRequested || _flyout.IsDisposed)
            return;

        _lastRawSnapshot = raw;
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
        _histories["sysW"].Add(now, snap.TotalSystemPowerW ?? (snap.BatteryPowerW is < 0 ? Math.Abs(snap.BatteryPowerW.Value) : null));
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

        if (_iconRenderer.TryCreateRenderKey(snap, _settings, out TrayIconRenderer.RenderKey renderKey))
        {
            int gen = ++_iconRenderGeneration;
            _ = Task.Run(() =>
            {
                byte[] icoBytes;
                try
                {
                    icoBytes = TrayIconRenderer.BuildMultiSizeIconBytes(renderKey);
                }
                catch
                {
                    return;
                }

                PostToUi(() =>
                {
                    if (gen != _iconRenderGeneration || _signalCts.IsCancellationRequested)
                        return;
                    Icon nextIcon = _iconRenderer.CommitIconBytes(renderKey, icoBytes, out Icon? previousIcon);
                    if (!ReferenceEquals(_notifyIcon.Icon, nextIcon))
                        _notifyIcon.Icon = nextIcon;
                    previousIcon?.Dispose();
                });
            });
        }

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
        var menu = AppleTheme.CreateDarkMenu();

        _openMenuFont = new Font(menu.Font, FontStyle.Bold);
        var openItem = new ToolStripMenuItem($"Open WattMeter v{FlyoutForm.AppVersion}") { Font = _openMenuFont };
        openItem.Click += (_, _) => _flyout.ShowNearTaskbar();
        menu.Items.Add(openItem);

        var settingsItem = new ToolStripMenuItem("Settings...");
        settingsItem.Click += (_, _) => _flyout.ShowSettingsNearTaskbar();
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
            _settings.SaveDeferred();
            RefreshDisplayFromLastSnapshot();
        };
        menu.Items.Add(_smoothingItem);

        // Temperature Unit
        var unitMenu = new ToolStripMenuItem("Temperature Unit");
        _cItem = new ToolStripMenuItem("Celsius (°C)") { Checked = !_settings.UseFahrenheit };
        _fItem = new ToolStripMenuItem("Fahrenheit (°F)") { Checked = _settings.UseFahrenheit };
        _cItem.Click += (_, _) =>
        {
            _settings.UseFahrenheit = false;
            _settings.SaveDeferred();
            RefreshDisplayFromLastSnapshot();
        };
        _fItem.Click += (_, _) =>
        {
            _settings.UseFahrenheit = true;
            _settings.SaveDeferred();
            RefreshDisplayFromLastSnapshot();
        };
        unitMenu.DropDownItems.Add(_cItem);
        unitMenu.DropDownItems.Add(_fItem);
        menu.Items.Add(unitMenu);

        menu.Opening += (_, _) => SyncMenuChecks();

        menu.Items.Add(new ToolStripSeparator());

        // Autostart
        _autostartItem = new ToolStripMenuItem("Start with Windows (Silent / No UAC)")
        {
            Checked = StartupManager.GetCachedAutostartEnabled()
        };
        _autostartItem.Click += (_, _) =>
        {
            bool target = !_autostartItem.Checked;
            if (StartupManager.SetSilentAutostart(target, out string err))
            {
                _autostartItem.Checked = target;
                _flyout.RefreshAutostartStatus();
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
            _settings.SaveDeferred();
            RefreshDisplayFromLastSnapshot();
        };
        parent.DropDownItems.Add(item);
    }

    private void AddPollItem(ToolStripMenuItem parent, string label, int intervalMs)
    {
        var item = new ToolStripMenuItem(label) { Tag = intervalMs, Checked = _settings.PollIntervalMs == intervalMs };
        item.Click += (_, _) =>
        {
            _settings.PollIntervalMs = intervalMs;
            _pollIntervalMs = intervalMs;
            _settings.SaveDeferred();
            TriggerImmediatePoll();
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
        _autostartItem.Checked = StartupManager.GetCachedAutostartEnabled();

        _ = Task.Run(() =>
        {
            bool prev = StartupManager.GetCachedAutostartEnabled();
            bool curr = StartupManager.RefreshAutostartCache();
            if (curr != prev)
                PostToUi(() =>
                {
                    _autostartItem.Checked = curr;
                    _flyout.RefreshAutostartStatus();
                });
        });
    }

    private void RefreshDisplayFromLastSnapshot()
    {
        if (_lastRawSnapshot is not null)
            ApplySnapshot(_lastRawSnapshot);
        else
            TriggerImmediatePoll();
    }

    private void OnSettingsChanged()
    {
        _pollIntervalMs = _settings.PollIntervalMs;
        _monitor.SyncActiveCustomSensors(_settings);
        PruneInactiveCustomCaches();
        _flyout.RefreshAutostartStatus();
        RefreshDisplayFromLastSnapshot();
        TriggerImmediatePoll();
    }

    private void PruneInactiveCustomCaches()
    {
        var activeIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var cfg in _settings.GetAllActiveCustomSensors())
            activeIds.Add(cfg.Id);

        foreach (string id in _customSmoothers.Keys.ToList())
        {
            if (!activeIds.Contains(id))
                _customSmoothers.Remove(id);
        }

        foreach (string key in _histories.Keys.ToList())
        {
            if (key.StartsWith("custom:", StringComparison.Ordinal) && !activeIds.Contains(key[7..]))
                _histories.Remove(key);
        }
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
            Process.Start(new ProcessStartInfo(exe, $"--elevated-child --wait-for-pid {Environment.ProcessId}")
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
        AppSettings.FlushPendingSaves();
        try { if (_pollWake.CurrentCount == 0) _pollWake.Release(); } catch { }
        try { _pollTask.Wait(1500); } catch { }
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _contextMenu.Dispose();
        _openMenuFont?.Dispose();
        _iconRenderer.Dispose();
        _flyout.Dispose();
        _monitor.Dispose();
        _showSignal.Dispose();
        _pollWake.Dispose();
        _signalCts.Dispose();
        base.ExitThreadCore();
    }
}
