using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace WattMeter;

internal sealed class OverlayScrollbar
{
    public int ScrollY { get; set; }
    public int TotalHeight { get; set; }
    public bool IsDragging { get; private set; }

    private int _dragStartMouseY;
    private int _dragStartScrollY;

    public int MaxScrollY(int viewportHeight) => Math.Max(0, TotalHeight - viewportHeight);
    public int TrackReserve(float scale) => (int)Math.Round(10 * scale);

    public void Clamp(int viewportHeight) =>
        ScrollY = Math.Clamp(ScrollY, 0, MaxScrollY(viewportHeight));

    public bool HandleWheel(int delta, int stepBasePx, int viewportHeight, float scale)
    {
        int max = MaxScrollY(viewportHeight);
        if (max <= 0) return false;
        int deltaPx = (int)Math.Round(-delta / 120.0 * stepBasePx * scale);
        int next = Math.Clamp(ScrollY + deltaPx, 0, max);
        if (next == ScrollY) return false;
        ScrollY = next;
        return true;
    }

    public bool IsInTrack(int x, int width, int viewportHeight, float scale) =>
        MaxScrollY(viewportHeight) > 0 && x >= width - TrackReserve(scale) - 4;

    public bool HandleMouseDown(Point pt, int width, int viewportHeight, float scale, Control owner)
    {
        if (!IsInTrack(pt.X, width, viewportHeight, scale))
            return false;

        int max = MaxScrollY(viewportHeight);
        (int thumbY, int thumbH) = GetThumbMetrics(viewportHeight, scale);
        if (pt.Y >= thumbY && pt.Y <= thumbY + thumbH)
        {
            IsDragging = true;
            _dragStartMouseY = pt.Y;
            _dragStartScrollY = ScrollY;
            owner.Capture = true;
            return true;
        }

        double ratio = Math.Clamp((double)(pt.Y - thumbH / 2) / Math.Max(1, viewportHeight - thumbH), 0.0, 1.0);
        ScrollY = (int)Math.Round(ratio * max);
        return true;
    }

    public bool HandleMouseMove(Point pt, int viewportHeight, float scale)
    {
        int max = MaxScrollY(viewportHeight);
        if (!IsDragging || max <= 0) return false;

        (_, int thumbH) = GetThumbMetrics(viewportHeight, scale);
        int trackRange = Math.Max(1, viewportHeight - thumbH);
        int dy = pt.Y - _dragStartMouseY;
        ScrollY = Math.Clamp(_dragStartScrollY + (int)Math.Round((double)dy / trackRange * max), 0, max);
        return true;
    }

    public bool HandleMouseUp(Control owner)
    {
        if (!IsDragging) return false;
        IsDragging = false;
        owner.Capture = false;
        return true;
    }

    public void Paint(Graphics g, int width, int viewportHeight, float scale, float rightInsetPx = 4f)
    {
        if (MaxScrollY(viewportHeight) <= 0) return;

        (int thumbY, int thumbH) = GetThumbMetrics(viewportHeight, scale);
        float thumbW = Math.Max(4f, 6f * scale);
        float thumbX = width - thumbW - rightInsetPx * scale;
        var thumbRect = new RectangleF(thumbX, thumbY + 2f, thumbW, Math.Max(12f, thumbH - 4f));
        using var thumbPath = AppleTheme.RoundedRect(thumbRect, 3f * scale);
        g.FillPath(AppleTheme.GetBrush(IsDragging ? AppleTheme.TextTertiary : Color.FromArgb(90, 255, 255, 255)), thumbPath);
    }

    private (int Y, int Height) GetThumbMetrics(int viewportHeight, float scale)
    {
        int total = Math.Max(1, TotalHeight);
        int max = MaxScrollY(viewportHeight);
        int thumbH = Math.Max((int)Math.Round(24 * scale), (int)Math.Round((double)viewportHeight / total * viewportHeight));
        int maxThumbY = Math.Max(1, viewportHeight - thumbH);
        int thumbY = max > 0 ? (int)Math.Round((double)ScrollY / max * maxThumbY) : 0;
        return (thumbY, thumbH);
    }
}

public sealed class AppleButton : Control, IButtonControl
{
    private bool _hovered;
    private bool _pressed;
    private bool _focusFromKeyboard;
    private AppleButtonVariant _variant = AppleButtonVariant.Default;

    public DialogResult DialogResult { get; set; }
    public void NotifyDefault(bool value) { }
    public void PerformClick() { if (CanSelect) OnClick(EventArgs.Empty); }

    public AppleButtonVariant Variant
    {
        get => _variant;
        set { if (_variant != value) { _variant = value; Invalidate(); } }
    }

    public AppleButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
        SetStyle(ControlStyles.StandardDoubleClick, false);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.PushButton;
    }

    protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hovered = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        _focusFromKeyboard = false;
        if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); }
        base.OnMouseDown(e);
    }
    protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { _pressed = false; _focusFromKeyboard = false; Invalidate(); base.OnLostFocus(e); }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if ((keyData & Keys.KeyCode) is Keys.Tab or Keys.Left or Keys.Right or Keys.Up or Keys.Down)
            _focusFromKeyboard = true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        _focusFromKeyboard = true;
        if (e.KeyCode is Keys.Enter or Keys.Space)
        {
            e.Handled = true;
            OnClick(EventArgs.Empty);
        }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Width <= 2 || Height <= 2) return;
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = Math.Max(1.0f, DeviceDpi / 96f);
        Color bg;
        Color border;
        Color fg;

        if (!Enabled)
        {
            bg = AppleTheme.BgBtnDisabled;
            border = AppleTheme.BorderSubtle;
            fg = AppleTheme.TextDisabled;
        }
        else if (_variant == AppleButtonVariant.Primary)
        {
            bg = _pressed ? AppleTheme.AccentBluePressed : _hovered ? AppleTheme.AccentBlueHover : AppleTheme.AccentBlue;
            border = Color.Transparent;
            fg = AppleTheme.TextPrimary;
        }
        else if (_variant == AppleButtonVariant.Ghost)
        {
            bg = _pressed ? AppleTheme.BgBtnPressed : _hovered ? AppleTheme.BgElevated : AppleTheme.BgGhost;
            border = _hovered ? AppleTheme.BorderStrong : AppleTheme.BorderSubtle;
            fg = AppleTheme.TextSecondary;
        }
        else
        {
            bg = _pressed ? AppleTheme.BgBtnPressed : _hovered ? AppleTheme.BgBtnHover : AppleTheme.BgElevated;
            border = _hovered ? AppleTheme.BorderCardHover : AppleTheme.BorderStrong;
            fg = AppleTheme.TextPrimary;
        }

        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        float radius = 8f * s;
        using var path = AppleTheme.RoundedRect(rect, radius);
        g.FillPath(AppleTheme.GetBrush(bg), path);

        if (border.A > 0)
            g.DrawPath(AppleTheme.GetPen(border, 1f), path);

        if (Focused && _focusFromKeyboard)
        {
            var focusRect = new RectangleF(1f, 1f, Width - 2.5f, Height - 2.5f);
            using var focusPath = AppleTheme.RoundedRect(focusRect, radius);
            g.DrawPath(AppleTheme.GetPen(AppleTheme.AccentBlue, 1.5f), focusPath);
        }

        Font font = AppleTheme.GetFont(11.5f, _variant == AppleButtonVariant.Primary ? FontStyle.Bold : FontStyle.Regular, s);
        TextRenderer.DrawText(
            g,
            Text,
            font,
            new Rectangle(0, 0, Width, Height),
            fg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }
}

public sealed class AppleSegmentedControl : Control
{
    private readonly List<string> _labels = ["Power", "Sensors"];
    private int _selectedIndex;
    private int _hoverIndex = -1;
    private float _pillX;
    private float _fromPillX;
    private float _toPillX;
    private long _animStartTs;
    private IDisposable? _animHandle;
    private bool _focusFromKeyboard;

    public event EventHandler? SelectedIndexChanged;

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            int next = Math.Clamp(value, 0, Math.Max(0, _labels.Count - 1));
            if (_selectedIndex == next) return;
            _selectedIndex = next;
            StartPillAnimation();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public AppleSegmentedControl()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.StandardDoubleClick, false);
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.PageTabList;
    }

    private void StopPillAnimation()
    {
        _animHandle?.Dispose();
        _animHandle = null;
    }

    public void SetSegments(params string[] labels)
    {
        if (labels.Length == 0) return;
        _labels.Clear();
        _labels.AddRange(labels);
        _selectedIndex = Math.Clamp(_selectedIndex, 0, _labels.Count - 1);
        StopPillAnimation();
        _pillX = GetTargetPillX(_selectedIndex);
        Invalidate();
    }

    public void SetSegmentLabel(int index, string text)
    {
        if (index < 0 || index >= _labels.Count || _labels[index] == text) return;
        _labels[index] = text;
        Invalidate();
    }

    private float ScaleFactor => Math.Max(1.0f, DeviceDpi / 96f);

    private float GetTargetPillX(int idx)
    {
        float pad = 3f * ScaleFactor;
        float segW = Math.Max(1f, (Width - pad * 2f) / Math.Max(1, _labels.Count));
        return pad + idx * segW;
    }

    private void StartPillAnimation()
    {
        _toPillX = GetTargetPillX(_selectedIndex);
        StopPillAnimation();
        if (!IsHandleCreated || Width <= 4 || !AppleTheme.ShouldAnimate())
        {
            _pillX = _toPillX;
            Invalidate();
            return;
        }

        _fromPillX = _pillX;
        _animStartTs = Stopwatch.GetTimestamp();
        _animHandle = AppleTheme.StartAnimation(this, OnVSyncFrame);
    }

    private bool OnVSyncFrame()
    {
        double elapsedMs = (double)(Stopwatch.GetTimestamp() - _animStartTs) * 1000.0 / Stopwatch.Frequency;
        double t = elapsedMs / 200.0;
        if (t >= 1.0)
        {
            _pillX = _toPillX;
            _animHandle = null;
            Invalidate();
            Update();
            return false;
        }

        double eased = AppleTheme.EaseOutBack(t, 0.50);
        _pillX = (float)(_fromPillX + (_toPillX - _fromPillX) * eased);
        Invalidate();
        Update();
        return true;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_animHandle is null)
            _pillX = GetTargetPillX(_selectedIndex);
        else
            _toPillX = GetTargetPillX(_selectedIndex);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int idx = HitTestSegment(e.X);
        if (idx != _hoverIndex)
        {
            _hoverIndex = idx;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverIndex != -1) { _hoverIndex = -1; Invalidate(); }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        _focusFromKeyboard = false;
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left)
        {
            Focus();
            int idx = HitTestSegment(e.X);
            if (idx >= 0) SelectedIndex = idx;
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if ((keyData & Keys.KeyCode) is Keys.Tab or Keys.Left or Keys.Right or Keys.Home or Keys.End)
            _focusFromKeyboard = true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        _focusFromKeyboard = true;
        if (e.KeyCode == Keys.Left && _selectedIndex > 0) { SelectedIndex--; e.Handled = true; }
        else if (e.KeyCode == Keys.Right && _selectedIndex < _labels.Count - 1) { SelectedIndex++; e.Handled = true; }
        else if (e.KeyCode == Keys.Home) { SelectedIndex = 0; e.Handled = true; }
        else if (e.KeyCode == Keys.End) { SelectedIndex = _labels.Count - 1; e.Handled = true; }
        base.OnKeyDown(e);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        _focusFromKeyboard = false;
        Invalidate();
        base.OnLostFocus(e);
    }

    private int HitTestSegment(int x)
    {
        if (_labels.Count == 0 || Width <= 4) return -1;
        float pad = 3f * ScaleFactor;
        float segW = Math.Max(1f, (Width - pad * 2f) / _labels.Count);
        int idx = (int)((x - pad) / segW);
        return idx >= 0 && idx < _labels.Count ? idx : -1;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Width <= 4 || Height <= 4) return;
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = ScaleFactor;
        float pad = 3f * s;
        var trackRect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var trackPath = AppleTheme.RoundedRect(trackRect, 9f * s))
        {
            g.FillPath(AppleTheme.GetBrush(AppleTheme.BgInput), trackPath);
            g.DrawPath(AppleTheme.GetPen(AppleTheme.BorderSubtle, 1f), trackPath);
        }

        float segW = Math.Max(1f, (Width - pad * 2f) / Math.Max(1, _labels.Count));
        var pillRect = new RectangleF(_pillX, pad, segW, Math.Max(2f, Height - pad * 2f));
        using (var pillPath = AppleTheme.RoundedRect(pillRect, 7f * s))
        {
            g.FillPath(AppleTheme.GetBrush(AppleTheme.BgElevated), pillPath);
            g.DrawPath(AppleTheme.GetPen(AppleTheme.BorderStrong, 1f), pillPath);
        }

        if (Focused && _focusFromKeyboard)
        {
            using var focusPath = AppleTheme.RoundedRect(trackRect, 9f * s);
            g.DrawPath(AppleTheme.GetPen(AppleTheme.AccentBlue, 1.5f), focusPath);
        }

        Font activeFont = AppleTheme.GetFont(11.5f, FontStyle.Bold, s);
        Font inactiveFont = AppleTheme.GetFont(11.5f, FontStyle.Regular, s);

        for (int i = 0; i < _labels.Count; i++)
        {
            bool active = i == _selectedIndex;
            Color textCol = active
                ? AppleTheme.TextPrimary
                : (i == _hoverIndex ? AppleTheme.TextSecondary : AppleTheme.TextMuted);
            var segRect = new Rectangle(
                (int)Math.Round(pad + i * segW),
                (int)Math.Round(pad),
                (int)Math.Round(segW),
                Math.Max(2, (int)Math.Round(Height - pad * 2f)));
            TextRenderer.DrawText(
                g,
                _labels[i],
                active ? activeFont : inactiveFont,
                segRect,
                textCol,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            StopPillAnimation();
        base.Dispose(disposing);
    }
}

public sealed class AppleToggleSwitch : Control
{
    private bool _checked;
    private bool _pressed;
    private bool _hovered;
    private bool _focusFromKeyboard;
    private double _slideProgress;
    private double _fromProgress;
    private double _toProgress;
    private long _animStartTs;
    private IDisposable? _animHandle;

    public event EventHandler? CheckedChanged;

    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            _checked = value;
            StartSlideAnimation();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public AppleToggleSwitch()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.StandardDoubleClick, false);
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.CheckButton;
        Margin = new Padding(0, 4, 8, 4);
    }

    private void StopSlideAnimation()
    {
        _animHandle?.Dispose();
        _animHandle = null;
    }

    private float ScaleFactor => Math.Max(1.0f, DeviceDpi / 96f);

    public override Size GetPreferredSize(Size proposedSize)
    {
        float s = ScaleFactor;
        int trackW = (int)Math.Round(42 * s);
        int trackH = (int)Math.Round(24 * s);
        if (string.IsNullOrEmpty(Text))
            return new Size(trackW, trackH);
        int gap = (int)Math.Round(10 * s);
        int textW = TextRenderer.MeasureText(Text, Font, new Size(int.MaxValue, trackH), TextFormatFlags.NoPadding).Width + (int)Math.Round(6 * s);
        return new Size(trackW + gap + textW, Math.Max(trackH, Font.Height + (int)Math.Round(6 * s)));
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        if (AutoSize) Size = GetPreferredSize(Size.Empty);
        Invalidate();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        if (AutoSize) Size = GetPreferredSize(Size.Empty);
    }

    private void StartSlideAnimation()
    {
        _toProgress = _checked ? 1.0 : 0.0;
        StopSlideAnimation();
        if (!IsHandleCreated || !AppleTheme.ShouldAnimate())
        {
            _slideProgress = _toProgress;
            Invalidate();
            return;
        }

        _fromProgress = _slideProgress;
        _animStartTs = Stopwatch.GetTimestamp();
        _animHandle = AppleTheme.StartAnimation(this, OnVSyncFrame);
    }

    private bool OnVSyncFrame()
    {
        double elapsedMs = (double)(Stopwatch.GetTimestamp() - _animStartTs) * 1000.0 / Stopwatch.Frequency;
        double t = elapsedMs / 195.0;
        if (t >= 1.0)
        {
            _slideProgress = _toProgress;
            _animHandle = null;
            Invalidate();
            Update();
            return false;
        }

        double eased = AppleTheme.EaseOutBack(t, 0.85);
        _slideProgress = _fromProgress + (_toProgress - _fromProgress) * eased;
        Invalidate();
        Update();
        return true;
    }

    protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hovered = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        _focusFromKeyboard = false;
        if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); }
        base.OnMouseDown(e);
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        bool wasPressed = _pressed;
        _pressed = false;
        if (wasPressed && e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location))
            Checked = !Checked;
        else
            Invalidate();
        base.OnMouseUp(e);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if ((keyData & Keys.KeyCode) is Keys.Tab or Keys.Up or Keys.Down or Keys.Left or Keys.Right)
            _focusFromKeyboard = true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        _focusFromKeyboard = true;
        if (e.KeyCode is Keys.Space or Keys.Enter)
        {
            e.Handled = true;
            Checked = !Checked;
        }
        base.OnKeyDown(e);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        _focusFromKeyboard = false;
        _pressed = false;
        Invalidate();
        base.OnLostFocus(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Width <= 4 || Height <= 4) return;
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = ScaleFactor;
        float trackW = 40f * s;
        float trackH = 22f * s;
        float trackY = (Height - trackH) / 2f;
        var trackRect = new RectangleF(1f, trackY, trackW, trackH);

        double colorT = Math.Clamp(_slideProgress, 0.0, 1.0);
        Color trackCol = AppleTheme.LerpColor(AppleTheme.BgToggleOff, AppleTheme.AccentGreen, colorT);
        if (_hovered && Enabled)
            trackCol = ControlPaint.Light(trackCol, 0.06f);

        using (var trackPath = AppleTheme.RoundedRect(trackRect, trackH / 2f))
            g.FillPath(AppleTheme.GetBrush(trackCol), trackPath);

        if (Focused && _focusFromKeyboard)
        {
            var focusRect = new RectangleF(0.5f, trackY - 0.5f, trackW + 1f, trackH + 1f);
            using var focusPath = AppleTheme.RoundedRect(focusRect, (trackH + 1f) / 2f);
            g.DrawPath(AppleTheme.GetPen(AppleTheme.AccentBlue, 1.5f), focusPath);
        }

        float thumbDia = 18f * s;
        float pad = 2f * s;
        float midT = _animHandle is not null ? (float)Math.Clamp((double)(Stopwatch.GetTimestamp() - _animStartTs) * 1000.0 / Stopwatch.Frequency / 195.0, 0.0, 1.0) : 0f;
        float squash = _pressed ? 5f * s : (_animHandle is not null ? (float)(2.5 * s * Math.Sin(Math.PI * midT)) : 0f);
        float thumbW = thumbDia + squash;
        float travel = trackW - pad * 2f - thumbDia;
        float rawX = trackRect.X + pad + (float)(travel * _slideProgress);
        float anchor = (float)Math.Clamp(_slideProgress, 0.0, 1.0);
        float thumbX = Math.Clamp(
            rawX - squash * anchor,
            trackRect.X + pad - 1.5f * s,
            trackRect.Right - pad - thumbW + 1.5f * s);

        var thumbRect = new RectangleF(thumbX, trackY + pad, thumbW, thumbDia);
        var shadowRect = new RectangleF(thumbRect.X, thumbRect.Y + 1f * s, thumbRect.Width, thumbRect.Height);
        using (var shadowPath = AppleTheme.RoundedRect(shadowRect, thumbDia / 2f))
            g.FillPath(AppleTheme.GetBrush(Color.FromArgb(76, 0, 0, 0)), shadowPath);

        using (var thumbPath = AppleTheme.RoundedRect(thumbRect, thumbDia / 2f))
            g.FillPath(AppleTheme.GetBrush(Color.White), thumbPath);

        if (!string.IsNullOrEmpty(Text))
        {
            int textX = (int)Math.Round(trackRect.Right + 10f * s);
            var textRect = new Rectangle(textX, 0, Math.Max(1, Width - textX), Height);
            TextRenderer.DrawText(
                g,
                Text,
                Font,
                textRect,
                Enabled ? AppleTheme.TextPrimary : AppleTheme.TextDisabled,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            StopSlideAnimation();
        base.Dispose(disposing);
    }
}

public sealed class AppleDropdown : Control
{
    private readonly List<object> _items = [];
    private int _selectedIndex = -1;
    private bool _hovered;
    private bool _menuOpen;
    private bool _focusFromKeyboard;
    private ContextMenuStrip? _menu;
    private Font? _menuFont;

    public event EventHandler? SelectedIndexChanged;
    public event EventHandler? MenuOpened;
    public event EventHandler? MenuClosed;

    public IReadOnlyList<object> Items => _items;
    public object? SelectedItem => _selectedIndex >= 0 && _selectedIndex < _items.Count ? _items[_selectedIndex] : null;

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            int next = value >= 0 && value < _items.Count ? value : -1;
            if (_selectedIndex == next) return;
            _selectedIndex = next;
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public AppleDropdown()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.StandardDoubleClick, false);
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.ComboBox;
    }

    public void SetItems(IEnumerable<object> items, int selectedIndex = -1)
    {
        _items.Clear();
        _items.AddRange(items);
        _selectedIndex = selectedIndex >= 0 && selectedIndex < _items.Count ? selectedIndex : (_items.Count > 0 ? 0 : -1);
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnLostFocus(EventArgs e) { _focusFromKeyboard = false; Invalidate(); base.OnLostFocus(e); }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if ((keyData & Keys.KeyCode) is Keys.Tab or Keys.Up or Keys.Down)
            _focusFromKeyboard = true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        _focusFromKeyboard = false;
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left)
        {
            Focus();
            ShowMenu();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        _focusFromKeyboard = true;
        if (e.KeyCode is Keys.Enter or Keys.Space or Keys.Down)
        {
            e.Handled = true;
            ShowMenu();
        }
        base.OnKeyDown(e);
    }

    private void ShowMenu()
    {
        if (_items.Count == 0) return;
        if (_menuOpen)
        {
            _menu?.Close();
            return;
        }

        _menu?.Dispose();
        _menuFont ??= AppleTheme.CreateUiFont(9f);
        _menu = AppleTheme.CreateDarkMenu();
        _menu.Font = _menuFont;

        for (int i = 0; i < _items.Count; i++)
        {
            int idx = i;
            var item = new ToolStripMenuItem(_items[i].ToString() ?? "")
            {
                Checked = i == _selectedIndex
            };
            item.Click += (_, _) => SelectedIndex = idx;
            _menu.Items.Add(item);
        }

        _menu.Closed += (_, _) =>
        {
            if (!_menuOpen) return;
            _menuOpen = false;
            Invalidate();
            MenuClosed?.Invoke(this, EventArgs.Empty);
        };

        _menuOpen = true;
        Invalidate();
        MenuOpened?.Invoke(this, EventArgs.Empty);
        _menu.Show(this, new Point(0, Height + 2));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Width <= 4 || Height <= 4) return;
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = Math.Max(1.0f, DeviceDpi / 96f);
        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        Color bg = _menuOpen || _hovered ? AppleTheme.BgCard : AppleTheme.BgInput;
        Color border = _menuOpen ? AppleTheme.AccentBlue : (_hovered ? AppleTheme.BorderStrong : AppleTheme.BorderInput);

        using (var path = AppleTheme.RoundedRect(rect, 8f * s))
        {
            g.FillPath(AppleTheme.GetBrush(bg), path);
            g.DrawPath(AppleTheme.GetPen(border, 1f), path);
        }

        if (Focused && _focusFromKeyboard)
        {
            using var focusPath = AppleTheme.RoundedRect(rect, 8f * s);
            g.DrawPath(AppleTheme.GetPen(AppleTheme.AccentBlue, 1.5f), focusPath);
        }

        int chevronArea = (int)Math.Round(22 * s);
        int padL = (int)Math.Round(10 * s);
        string text = SelectedItem?.ToString() ?? "";
        Font font = AppleTheme.GetFont(11f, FontStyle.Regular, s);
        var textBounds = new Rectangle(padL, 0, Math.Max(10, Width - padL - chevronArea), Height);
        TextRenderer.DrawText(
            g,
            text,
            font,
            textBounds,
            AppleTheme.TextPrimary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        float cx = Width - chevronArea * 0.55f;
        float cy = Height * 0.5f;
        float arm = 3.5f * s;
        using var chevPen = new Pen(AppleTheme.TextMuted, Math.Max(1.3f, 1.5f * s))
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        g.DrawLines(chevPen, new PointF[]
        {
            new(cx - arm, cy - arm * 0.45f),
            new(cx, cy + arm * 0.55f),
            new(cx + arm, cy - arm * 0.45f)
        });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (_menuOpen)
            {
                _menuOpen = false;
                MenuClosed?.Invoke(this, EventArgs.Empty);
            }
            _menu?.Dispose();
            _menu = null;
            _menuFont?.Dispose();
            _menuFont = null;
        }
        base.Dispose(disposing);
    }
}

public sealed class AppleStepper : Control
{
    private double _value;
    private double _minimum;
    private double _maximum = 100;
    private double _step = 1;
    private string _suffix = "";
    private int _hoverZone;
    private int _pressZone;
    private bool _focusFromKeyboard;
    private readonly System.Windows.Forms.Timer _repeatTimer;

    public event EventHandler? ValueChanged;

    public double Minimum
    {
        get => _minimum;
        set { _minimum = value; Value = _value; }
    }

    public double Maximum
    {
        get => _maximum;
        set { _maximum = Math.Max(_minimum, value); Value = _value; }
    }

    public double Step
    {
        get => _step;
        set => _step = Math.Max(0.1, value);
    }

    public string Suffix
    {
        get => _suffix;
        set { _suffix = value ?? ""; Invalidate(); }
    }

    public double Value
    {
        get => _value;
        set
        {
            double clamped = Math.Clamp(Math.Round(value, 1), _minimum, _maximum);
            if (Math.Abs(_value - clamped) < 0.0001) return;
            _value = clamped;
            Invalidate();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public AppleStepper()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.StandardDoubleClick, false);
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.SpinButton;
        _repeatTimer = new System.Windows.Forms.Timer { Interval = 380 };
        _repeatTimer.Tick += (_, _) =>
        {
            if (_pressZone == 0)
            {
                _repeatTimer.Stop();
                return;
            }
            _repeatTimer.Interval = 65;
            Value = _value + _pressZone * _step;
        };
    }

    private void StopRepeat()
    {
        _repeatTimer.Stop();
        _repeatTimer.Interval = 380;
    }

    private float ScaleFactor => Math.Max(1.0f, DeviceDpi / 96f);
    private float ButtonZoneWidth => 26f * ScaleFactor;

    private int HitTestZone(int x)
    {
        float btnW = ButtonZoneWidth;
        if (x <= btnW) return -1;
        if (x >= Width - btnW) return 1;
        return 0;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (Focused && e.Delta != 0 && ClientRectangle.Contains(PointToClient(Cursor.Position)))
        {
            Value = _value + (e.Delta > 0 ? _step : -_step);
            if (e is HandledMouseEventArgs hme) hme.Handled = true;
            return;
        }
        base.OnMouseWheel(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int z = HitTestZone(e.X);
        if (z != _hoverZone) { _hoverZone = z; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        StopRepeat();
        _hoverZone = 0;
        _pressZone = 0;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        _focusFromKeyboard = false;
        base.OnMouseDown(e);
        Focus();
        if (e.Button != MouseButtons.Left) return;
        int z = HitTestZone(e.X);
        if (z != 0)
        {
            _pressZone = z;
            Value = _value + z * _step;
            _repeatTimer.Interval = 380;
            _repeatTimer.Start();
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        StopRepeat();
        if (_pressZone != 0) { _pressZone = 0; Invalidate(); }
    }

    protected override void OnLostFocus(EventArgs e)
    {
        StopRepeat();
        _focusFromKeyboard = false;
        _pressZone = 0;
        Invalidate();
        base.OnLostFocus(e);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if ((keyData & Keys.KeyCode) is Keys.Tab or Keys.Left or Keys.Right or Keys.Up or Keys.Down)
            _focusFromKeyboard = true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        _focusFromKeyboard = true;
        if (e.KeyCode is Keys.Left or Keys.Down) { Value = _value - _step; e.Handled = true; }
        else if (e.KeyCode is Keys.Right or Keys.Up) { Value = _value + _step; e.Handled = true; }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Width <= 4 || Height <= 4) return;
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        float s = ScaleFactor;
        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        float radius = 8f * s;

        using (var path = AppleTheme.RoundedRect(rect, radius))
        {
            g.FillPath(AppleTheme.GetBrush(AppleTheme.BgInput), path);
            g.SetClip(path);

            float btnW = ButtonZoneWidth;
            if (_hoverZone == -1 || _pressZone == -1)
                g.FillRectangle(AppleTheme.GetBrush(_pressZone == -1 ? AppleTheme.BgBtnPressed : AppleTheme.BgElevated), 0, 0, btnW, Height);
            if (_hoverZone == 1 || _pressZone == 1)
                g.FillRectangle(AppleTheme.GetBrush(_pressZone == 1 ? AppleTheme.BgBtnPressed : AppleTheme.BgElevated), Width - btnW, 0, btnW, Height);

            Pen divPen = AppleTheme.GetPen(AppleTheme.DividerRow, 1f);
            g.DrawLine(divPen, btnW, 4f * s, btnW, Height - 4f * s);
            g.DrawLine(divPen, Width - btnW, 4f * s, Width - btnW, Height - 4f * s);
            g.ResetClip();

            g.DrawPath(AppleTheme.GetPen(Focused && _focusFromKeyboard ? AppleTheme.AccentBlue : AppleTheme.BorderInput, Focused && _focusFromKeyboard ? 1.5f : 1f), path);
        }

        float bz = ButtonZoneWidth;
        Font signFont = AppleTheme.GetFont(13f, FontStyle.Bold, s);
        Font valFont = AppleTheme.GetFont(11.5f, FontStyle.Bold, s);

        bool canDec = _value > _minimum + 0.001;
        bool canInc = _value < _maximum - 0.001;

        TextRenderer.DrawText(g, "−", signFont, new Rectangle(0, 0, (int)Math.Round(bz), Height),
            canDec ? AppleTheme.TextSecondary : AppleTheme.TextDisabled,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        TextRenderer.DrawText(g, "+", signFont, new Rectangle((int)Math.Round(Width - bz), 0, (int)Math.Round(bz), Height),
            canInc ? AppleTheme.TextSecondary : AppleTheme.TextDisabled,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        string valStr = Math.Abs(_value - Math.Round(_value)) < 0.05
            ? $"{Math.Round(_value):F0}{_suffix}"
            : $"{_value:F1}{_suffix}";
        TextRenderer.DrawText(g, valStr, valFont, new Rectangle((int)Math.Round(bz), 0, Math.Max(10, (int)Math.Round(Width - bz * 2f)), Height),
            AppleTheme.TextPrimary,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _repeatTimer.Dispose();
        base.Dispose(disposing);
    }
}
