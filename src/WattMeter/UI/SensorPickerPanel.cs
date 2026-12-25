using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace WattMeter;

public sealed class SensorPickerPanel : Control
{
    private sealed record CategoryChip(string Label, string? SensorType);

    private static readonly CategoryChip[] Chips =
    [
        new("All", null),
        new("Power", "Power"),
        new("Temp", "Temperature"),
        new("Load", "Load"),
        new("Fan", "Fan"),
        new("Clock", "Clock")
    ];

    private sealed class WheelForwardTextBox : TextBox
    {
        private const int WM_MOUSEWHEEL = 0x020A;

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        public Control? WheelTarget { get; set; }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_MOUSEWHEEL && WheelTarget is { IsHandleCreated: true } target)
            {
                Rectangle screenRect = target.RectangleToScreen(target.ClientRectangle);
                if (screenRect.Contains(Cursor.Position))
                {
                    SendMessage(target.Handle, WM_MOUSEWHEEL, m.WParam, m.LParam);
                    return;
                }
            }
            base.WndProc(ref m);
        }
    }

    private readonly AppSettings _settings;
    private readonly Func<IReadOnlyList<DiscoveredSensorInfo>> _discover;
    private readonly Action _onPinnedChanged;
    private readonly Panel _searchWrap;
    private readonly Font _filterBoxFont;
    private readonly WheelForwardTextBox _filterBox;
    private readonly AppleButton _rescanBtn;
    private readonly Panel _listWrap;
    private readonly SensorListControl _listControl;
    private readonly Dictionary<string, CustomSensorConfig> _selected = new(StringComparer.Ordinal);
    private readonly List<RectangleF> _chipRects = [];
    private int _selectedChipIndex;
    private int _hoveredChipIndex = -1;
    private IReadOnlyList<DiscoveredSensorInfo> _allSensors = [];
    private int _scanGeneration;
    private bool _isScanning;

    public bool FilterBoxFocused => _filterBox.Focused;
    public void ClearFilterFocus() => _listControl.Focus();

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.Style |= 0x02000000; // WS_CLIPCHILDREN
            return cp;
        }
    }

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

        _searchWrap = new Panel { BackColor = AppleTheme.BgInput };
        _searchWrap.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float s = ScaleFactor;
            using var path = AppleTheme.RoundedRect(new RectangleF(0.5f, 0.5f, _searchWrap.Width - 1.5f, _searchWrap.Height - 1.5f), 8f * s);
            e.Graphics.DrawPath(AppleTheme.GetPen(AppleTheme.BorderInput, 1f), path);
        };

        _filterBoxFont = AppleTheme.CreateUiFont(9.5f);
        _filterBox = new WheelForwardTextBox
        {
            BackColor = AppleTheme.BgInput,
            ForeColor = AppleTheme.TextPrimary,
            BorderStyle = BorderStyle.None,
            Font = _filterBoxFont,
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
            e.Graphics.DrawPath(AppleTheme.GetPen(AppleTheme.BorderSubtle, 1f), path);
        };

        _listControl = new SensorListControl(_selected, () => _settings.UseFahrenheit, OnSelectionChanged)
        {
            Dock = DockStyle.Fill,
            AccessibleName = "System sensors list"
        };
        _filterBox.WheelTarget = _listControl;
        _listWrap.Controls.Add(_listControl);

        Controls.AddRange([_searchWrap, _rescanBtn, _listWrap]);
        MouseMove += OnPanelMouseMove;
        MouseLeave += (_, _) =>
        {
            if (_hoveredChipIndex != -1)
            {
                _hoveredChipIndex = -1;
                Cursor = Cursors.Default;
                InvalidateChipsRow();
            }
        };
        MouseDown += OnPanelMouseDown;
    }

    private float ScaleFactor => Math.Max(1.0f, DeviceDpi / 96f);

    public void LoadSensors()
    {
        _selected.Clear();
        foreach (var cfg in _settings.GetPinnedSensors())
            _selected[cfg.Id] = cfg;

        int gen = ++_scanGeneration;
        _isScanning = true;
        _rescanBtn.Enabled = false;
        _listControl.SetScanning(true);
        InvalidateStatusBar();

        _ = Task.Run(() =>
        {
            IReadOnlyList<DiscoveredSensorInfo> discovered;
            try
            {
                discovered = _discover();
            }
            catch
            {
                discovered = [];
            }

            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(() =>
                {
                    if (IsDisposed || gen != _scanGeneration) return;
                    _allSensors = discovered;
                    _isScanning = false;
                    _rescanBtn.Enabled = true;
                    _listControl.SetScanning(false);
                    PopulateList();
                    _listControl.Focus();
                });
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        });
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (Width <= 20 || Height <= 20) return;

        float s = ScaleFactor;
        int padX = (int)Math.Round(14 * s);
        int topH = (int)Math.Round(30 * s);
        int chipsH = (int)Math.Round(24 * s);
        int rescanW = (int)Math.Round(66 * s);
        int gap = (int)Math.Round(8 * s);
        int statusH = (int)Math.Round(22 * s);

        _rescanBtn.Bounds = new Rectangle(Width - padX - rescanW, 0, rescanW, topH);
        _searchWrap.Bounds = new Rectangle(padX, 0, Math.Max(40, _rescanBtn.Left - gap - padX), topH);

        int tbH = _filterBox.PreferredHeight;
        int tbPadX = (int)Math.Round(10 * s);
        _filterBox.Bounds = new Rectangle(tbPadX, Math.Max(2, (topH - tbH) / 2), Math.Max(20, _searchWrap.Width - tbPadX * 2), tbH);

        ComputeChipLayout(s, padX, topH + (int)Math.Round(7 * s), chipsH);

        int listTop = topH + (int)Math.Round(7 * s) + chipsH + (int)Math.Round(7 * s);
        _listWrap.Bounds = new Rectangle(padX, listTop, Width - padX * 2, Math.Max(40, Height - listTop - statusH));
        Invalidate();
    }

    private void ComputeChipLayout(float s, int startX, int y, int height)
    {
        _chipRects.Clear();
        Font chipFont = AppleTheme.GetFont(10f, FontStyle.Bold, s);
        float x = startX;
        float gap = 6f * s;
        float maxRight = Width - startX;

        for (int i = 0; i < Chips.Length; i++)
        {
            int textW = TextRenderer.MeasureText(Chips[i].Label, chipFont, Size.Empty, TextFormatFlags.NoPadding).Width;
            float w = textW + 18f * s;
            if (x + w > maxRight && i > 0) break;
            _chipRects.Add(new RectangleF(x, y, w, height));
            x += w + gap;
        }
    }

    private void OnPanelMouseMove(object? sender, MouseEventArgs e)
    {
        int hovered = -1;
        for (int i = 0; i < _chipRects.Count; i++)
        {
            if (_chipRects[i].Contains(e.Location))
            {
                hovered = i;
                break;
            }
        }
        if (hovered != _hoveredChipIndex)
        {
            _hoveredChipIndex = hovered;
            Cursor = hovered != -1 ? Cursors.Hand : Cursors.Default;
            InvalidateChipsRow();
        }
    }

    private void OnPanelMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            for (int i = 0; i < _chipRects.Count; i++)
            {
                if (!_chipRects[i].Contains(e.Location)) continue;
                if (_selectedChipIndex != i)
                {
                    _selectedChipIndex = i;
                    InvalidateChipsRow();
                    PopulateList();
                }
                return;
            }
        }
        _listControl.Focus();
    }

    private void PopulateList()
    {
        string filter = _filterBox.Text.Trim();
        string? chipType = _selectedChipIndex >= 0 && _selectedChipIndex < Chips.Length
            ? Chips[_selectedChipIndex].SensorType
            : null;
        var filtered = new List<DiscoveredSensorInfo>(_allSensors.Count);

        foreach (var s in _allSensors)
        {
            if (chipType is not null && !s.SensorType.Equals(chipType, StringComparison.OrdinalIgnoreCase))
                continue;

            if (!string.IsNullOrEmpty(filter) &&
                !s.Label.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                !s.HardwareName.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                !s.SensorType.Contains(filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            filtered.Add(s);
        }

        _listControl.SetItems(filtered, !string.IsNullOrEmpty(filter) || chipType is not null);
        InvalidateStatusBar();
    }

    private void InvalidateChipsRow()
    {
        if (Width <= 0 || Height <= 0) return;
        float s = ScaleFactor;
        int y = (int)Math.Round(34 * s);
        int h = (int)Math.Round(32 * s);
        Invalidate(new Rectangle(0, y, Width, h));
    }

    private void InvalidateStatusBar()
    {
        if (Width <= 0 || Height <= 0) return;
        int statusH = (int)Math.Round(24 * ScaleFactor);
        Invalidate(new Rectangle(0, Math.Max(0, Height - statusH), Width, statusH));
    }

    private void OnSelectionChanged()
    {
        _settings.SetPinnedSensors(_selected.Values);
        _settings.SaveDeferred();
        _onPinnedChanged();
        InvalidateStatusBar();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Width <= 10 || Height <= 10) return;

        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = ScaleFactor;
        int padX = (int)Math.Round(14 * s);

        Font chipActiveFont = AppleTheme.GetFont(10f, FontStyle.Bold, s);
        Font chipFont = AppleTheme.GetFont(10f, FontStyle.Regular, s);
        for (int i = 0; i < _chipRects.Count; i++)
        {
            RectangleF r = _chipRects[i];
            bool active = i == _selectedChipIndex;
            bool hovered = i == _hoveredChipIndex;
            Color bg = active
                ? AppleTheme.AccentBlueTint
                : (hovered ? AppleTheme.BgElevated : AppleTheme.BgCard);
            Color border = active
                ? AppleTheme.AccentBlue
                : (hovered ? AppleTheme.BorderStrong : AppleTheme.BorderSubtle);
            Color fg = active
                ? AppleTheme.AccentBlueText
                : (hovered ? AppleTheme.TextPrimary : AppleTheme.TextMuted);

            using var path = AppleTheme.RoundedRect(r, r.Height / 2f);
            g.FillPath(AppleTheme.GetBrush(bg), path);
            g.DrawPath(AppleTheme.GetPen(border, 1f), path);
            TextRenderer.DrawText(
                g,
                Chips[i].Label,
                active ? chipActiveFont : chipFont,
                new Rectangle((int)Math.Round(r.X), (int)Math.Round(r.Y), (int)Math.Round(r.Width), (int)Math.Round(r.Height)),
                fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }

        int statusH = (int)Math.Round(22 * s);
        string status = _isScanning
            ? "Scanning hardware sensors..."
            : $"{_selected.Count} selected · {_listControl.SensorCount} of {_allSensors.Count} sensors";
        Font font = AppleTheme.GetFont(10f, FontStyle.Regular, s);
        var rect = new Rectangle(padX, Height - statusH, Width - padX * 2, statusH);
        TextRenderer.DrawText(
            g,
            status,
            font,
            rect,
            AppleTheme.TextTertiary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _filterBoxFont.Dispose();
        base.Dispose(disposing);
    }

    private sealed class SensorListControl : Control
    {
        private sealed record SensorGroup(string Key, string Title, string Category, List<DiscoveredSensorInfo> Sensors);
        private readonly record struct RowEntry(bool IsHeader, SensorGroup? Group, DiscoveredSensorInfo? Sensor, int Y, int Height);

        private readonly Dictionary<string, CustomSensorConfig> _selected;
        private readonly Func<bool> _useFahrenheit;
        private readonly Action _onChanged;
        private readonly HashSet<string> _collapsedGroups = new(StringComparer.Ordinal);
        private readonly OverlayScrollbar _scrollbar = new();
        private List<SensorGroup> _groups = [];
        private List<RowEntry> _rows = [];
        private int _hoverIndex = -1;
        private bool _forceExpandAll;
        private bool _scanning;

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

        public void SetScanning(bool scanning)
        {
            _scanning = scanning;
            if (scanning)
            {
                _groups.Clear();
                _rows.Clear();
                SensorCount = 0;
                _scrollbar.TotalHeight = 0;
                _scrollbar.ScrollY = 0;
                _hoverIndex = -1;
            }
            Invalidate();
        }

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
            _scrollbar.TotalHeight = y;
            _scrollbar.Clamp(Height);
            _hoverIndex = -1;
            Invalidate();
        }

        private static string FriendlyCategory(string hwType) => hwType switch
        {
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
            if (_scrollbar.HandleWheel(e.Delta, 64, Height, ScaleFactor))
            {
                UpdateHoverFromPoint(PointToClient(Cursor.Position));
                Invalidate();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_scrollbar.HandleMouseMove(e.Location, Height, ScaleFactor))
            {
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

            if (_scrollbar.HandleMouseDown(e.Location, Width, Height, ScaleFactor, this))
            {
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
            if (_scrollbar.HandleMouseUp(this))
                Invalidate();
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
            if (_scrollbar.IsInTrack(pt.X, Width, Height, ScaleFactor)) return -1;
            int targetY = pt.Y + _scrollbar.ScrollY;
            for (int i = 0; i < _rows.Count; i++)
            {
                RowEntry r = _rows[i];
                if (targetY >= r.Y && targetY < r.Y + r.Height)
                    return i;
            }
            return -1;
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
            if (Width <= 4 || Height <= 4) return;

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float scale = ScaleFactor;
            if (_scanning)
            {
                Font msgFont = AppleTheme.GetFont(11.5f, FontStyle.Regular, scale);
                TextRenderer.DrawText(
                    g,
                    "Scanning hardware sensors...",
                    msgFont,
                    ClientRectangle,
                    AppleTheme.TextMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                return;
            }

            if (_rows.Count == 0) return;

            int sbSpace = _scrollbar.MaxScrollY(Height) > 0 ? _scrollbar.TrackReserve(scale) + 4 : 0;
            int contentW = Width - sbSpace;

            Font hdrFont = AppleTheme.GetFont(10.5f, FontStyle.Bold, scale);
            Font hdrCountFont = AppleTheme.GetFont(10f, FontStyle.Regular, scale);
            Font titleFont = AppleTheme.GetFont(12f, FontStyle.Bold, scale);
            Font subFont = AppleTheme.GetFont(10f, FontStyle.Regular, scale);
            Font valFont = AppleTheme.GetFont(11.5f, FontStyle.Bold, scale);
            Brush hdrBgBrush = AppleTheme.GetBrush(AppleTheme.BgCard);
            Brush hdrHoverBrush = AppleTheme.GetBrush(AppleTheme.BgCardHover);
            Pen divPen = AppleTheme.GetPen(AppleTheme.DividerRow, 1f);
            Pen boxPen = AppleTheme.GetPen(AppleTheme.BorderStrong, Math.Max(1f, 1.5f * scale));
            Brush accentBrush = AppleTheme.GetBrush(AppleTheme.AccentBlue);
            Pen checkPen = AppleTheme.GetPen(Color.White, Math.Max(1.5f, 2f * scale));

            int padX = (int)Math.Round(10 * scale);
            int boxSize = (int)Math.Round(16 * scale);
            int valW = (int)Math.Round(82 * scale);
            bool useF = _useFahrenheit();

            for (int i = 0; i < _rows.Count; i++)
            {
                RowEntry row = _rows[i];
                int y = row.Y - _scrollbar.ScrollY;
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
                    g.FillRectangle(AppleTheme.GetBrush(bg), rowRect);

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

            _scrollbar.Paint(g, Width, Height, scale, rightInsetPx: 3f);
        }
    }
}
