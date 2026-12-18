using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace WattMeter;

public enum AppleButtonVariant
{
    Default,
    Primary,
    Ghost
}

public static class AppleTheme
{
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, out bool pvParam, uint fWinIni);

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint uPeriod);

    private static int _activeAnimations;

    internal static void BeginHighResAnimation()
    {
        if (Interlocked.Increment(ref _activeAnimations) == 1)
        {
            try { timeBeginPeriod(1); } catch { }
        }
    }

    internal static void EndHighResAnimation()
    {
        if (Interlocked.Decrement(ref _activeAnimations) == 0)
        {
            try { timeEndPeriod(1); } catch { }
        }
    }

    private const uint SPI_GETCLIENTAREAANIMATION = 0x1042;

    // Surfaces & Elevation
    public static readonly Color BgWindow = Color.FromArgb(0x14, 0x14, 0x16);
    public static readonly Color BgInput = Color.FromArgb(0x16, 0x16, 0x19);
    public static readonly Color BgSurface = Color.FromArgb(0x1C, 0x1C, 0x1E);
    public static readonly Color BgCard = Color.FromArgb(0x22, 0x22, 0x26);
    public static readonly Color BgCardHover = Color.FromArgb(0x27, 0x27, 0x2C);
    public static readonly Color BgOverlay = Color.FromArgb(0x26, 0x26, 0x2B);
    public static readonly Color BgElevated = Color.FromArgb(0x2C, 0x2C, 0x30);
    public static readonly Color BgBtnHover = Color.FromArgb(0x36, 0x36, 0x3B);
    public static readonly Color BgBtnPressed = Color.FromArgb(0x24, 0x24, 0x28);
    public static readonly Color BgBtnDisabled = Color.FromArgb(0x1D, 0x1D, 0x20);
    public static readonly Color BgToggleOff = Color.FromArgb(0x38, 0x38, 0x3C);

    // Borders & Dividers
    public static readonly Color BorderSubtle = Color.FromArgb(20, 255, 255, 255);
    public static readonly Color BorderInput = Color.FromArgb(26, 255, 255, 255);
    public static readonly Color BorderStrong = Color.FromArgb(31, 255, 255, 255);
    public static readonly Color BorderCardHover = Color.FromArgb(48, 255, 255, 255);
    public static readonly Color BorderSpecular = Color.FromArgb(31, 255, 255, 255);
    public static readonly Color DividerRow = Color.FromArgb(13, 255, 255, 255);
    public static readonly Color HoverRow = Color.FromArgb(12, 255, 255, 255);
    public static readonly Color BgGhost = Color.FromArgb(15, 255, 255, 255);

    // Text Hierarchy
    public static readonly Color TextPrimary = Color.FromArgb(0xF5, 0xF5, 0xF7);
    public static readonly Color TextSecondary = Color.FromArgb(0xD1, 0xD1, 0xD6);
    public static readonly Color TextMuted = Color.FromArgb(0xA1, 0xA1, 0xA6);
    public static readonly Color TextTertiary = Color.FromArgb(0x8E, 0x8E, 0x93);
    public static readonly Color TextPlaceholder = Color.FromArgb(0x6E, 0x6E, 0x73);
    public static readonly Color TextDisabled = Color.FromArgb(0x7A, 0x7A, 0x82);

    // Semantic Accents
    public static readonly Color AccentBlue = Color.FromArgb(0x0A, 0x84, 0xFF);
    public static readonly Color AccentBlueHover = Color.FromArgb(0x33, 0x99, 0xFF);
    public static readonly Color AccentBluePressed = Color.FromArgb(0x00, 0x6C, 0xE6);
    public static readonly Color AccentBlueTint = Color.FromArgb(46, 0x0A, 0x84, 0xFF);
    public static readonly Color AccentBlueBorder = Color.FromArgb(97, 0x0A, 0x84, 0xFF);
    public static readonly Color AccentBlueText = Color.FromArgb(0x66, 0xB2, 0xFF);

    public static readonly Color AccentGreen = Color.FromArgb(0x30, 0xD1, 0x58);
    public static readonly Color AccentGreenTint = Color.FromArgb(38, 0x30, 0xD1, 0x58);
    public static readonly Color AccentGreenBorder = Color.FromArgb(87, 0x30, 0xD1, 0x58);
    public static readonly Color AccentGreenText = Color.FromArgb(0x5C, 0xE0, 0x7F);

    public static readonly Color AccentAmber = Color.FromArgb(0xFF, 0x9F, 0x0A);
    public static readonly Color AccentAmberTint = Color.FromArgb(38, 0xFF, 0x9F, 0x0A);
    public static readonly Color AccentAmberBorder = Color.FromArgb(87, 0xFF, 0x9F, 0x0A);
    public static readonly Color AccentAmberText = Color.FromArgb(0xFF, 0xB3, 0x40);

    public static readonly Color AccentRed = Color.FromArgb(0xFF, 0x45, 0x3A);
    public static readonly Color AccentRedTint = Color.FromArgb(36, 0xFF, 0x45, 0x3A);
    public static readonly Color AccentRedBorder = Color.FromArgb(82, 0xFF, 0x45, 0x3A);
    public static readonly Color AccentRedText = Color.FromArgb(0xFF, 0x7B, 0x73);

    public static readonly Color AccentPurple = Color.FromArgb(0xBF, 0x5A, 0xF2);

    private static readonly Lazy<string> ResolvedFontFamily = new(() =>
    {
        try
        {
            using var fonts = new InstalledFontCollection();
            foreach (var f in fonts.Families)
            {
                if (f.Name.Equals("Segoe UI Variable Text", StringComparison.OrdinalIgnoreCase))
                    return "Segoe UI Variable Text";
            }
        }
        catch { }
        return "Segoe UI";
    });

    public static string FontFamilyName => ResolvedFontFamily.Value;

    public static Font CreateFont(float basePx, FontStyle style, float scale) =>
        new(FontFamilyName, basePx * scale, style, GraphicsUnit.Pixel);

    public static Font CreateUiFont(float pt, FontStyle style = FontStyle.Regular) =>
        new(FontFamilyName, pt, style, GraphicsUnit.Point);

    public static GraphicsPath RoundedRect(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        if (rect.Width <= 0.5f || rect.Height <= 0.5f)
            return path;

        float r = Math.Clamp(radius, 0f, Math.Min(rect.Width, rect.Height) / 2f);
        if (r <= 0.25f)
        {
            path.AddRectangle(rect);
            return path;
        }

        float d = r * 2f;
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static bool ShouldAnimate()
    {
        try
        {
            return !SystemParametersInfo(SPI_GETCLIENTAREAANIMATION, 0, out bool enabled, 0) || enabled;
        }
        catch
        {
            return true;
        }
    }

    public static double EaseOutCubic(double t)
    {
        double clamped = Math.Clamp(t, 0.0, 1.0);
        double inv = 1.0 - clamped;
        return 1.0 - inv * inv * inv;
    }

    public static double EaseOutBack(double t, double overshoot = 0.55)
    {
        double clamped = Math.Clamp(t, 0.0, 1.0);
        double c1 = Math.Max(0.0, overshoot);
        double c3 = c1 + 1.0;
        double x = clamped - 1.0;
        return 1.0 + c3 * x * x * x + c1 * x * x;
    }

    public static Color LerpColor(Color a, Color b, double t)
    {
        double c = Math.Clamp(t, 0.0, 1.0);
        return Color.FromArgb(
            (int)Math.Round(a.A + (b.A - a.A) * c),
            (int)Math.Round(a.R + (b.R - a.R) * c),
            (int)Math.Round(a.G + (b.G - a.G) * c),
            (int)Math.Round(a.B + (b.B - a.B) * c));
    }

    public static ContextMenuStrip CreateDarkMenu() => new()
    {
        Renderer = new ToolStripProfessionalRenderer(new AppleMenuColorTable()),
        ForeColor = TextPrimary,
        BackColor = BgOverlay,
        ShowImageMargin = true
    };

    private sealed class AppleMenuColorTable : ProfessionalColorTable
    {
        private static readonly Color MenuBorderCol = Color.FromArgb(60, 60, 66);

        public override Color MenuBorder => MenuBorderCol;
        public override Color MenuItemBorder => BgBtnHover;
        public override Color MenuItemSelected => BgBtnHover;
        public override Color MenuItemSelectedGradientBegin => BgBtnHover;
        public override Color MenuItemSelectedGradientEnd => BgBtnHover;
        public override Color MenuStripGradientBegin => BgOverlay;
        public override Color MenuStripGradientEnd => BgOverlay;
        public override Color ToolStripDropDownBackground => BgOverlay;
        public override Color ImageMarginGradientBegin => BgOverlay;
        public override Color ImageMarginGradientMiddle => BgOverlay;
        public override Color ImageMarginGradientEnd => BgOverlay;
        public override Color SeparatorDark => MenuBorderCol;
        public override Color SeparatorLight => BgOverlay;
        public override Color CheckBackground => AccentBlue;
        public override Color CheckSelectedBackground => AccentBlueHover;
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
        using var bgBrush = new SolidBrush(bg);
        g.FillPath(bgBrush, path);

        if (border.A > 0)
        {
            using var pen = new Pen(border, 1f);
            g.DrawPath(pen, path);
        }

        if (Focused && _focusFromKeyboard)
        {
            var focusRect = new RectangleF(1f, 1f, Width - 2.5f, Height - 2.5f);
            using var focusPath = AppleTheme.RoundedRect(focusRect, radius);
            using var focusPen = new Pen(AppleTheme.AccentBlue, 1.5f);
            g.DrawPath(focusPen, focusPath);
        }

        using var font = AppleTheme.CreateFont(11.5f, _variant == AppleButtonVariant.Primary ? FontStyle.Bold : FontStyle.Regular, s);
        var textBounds = new Rectangle(0, 0, Width, Height);
        TextRenderer.DrawText(
            g,
            Text,
            font,
            textBounds,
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
    private long _animStartMs;
    private readonly System.Windows.Forms.Timer _animTimer;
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
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.PageTabList;
        _animTimer = new System.Windows.Forms.Timer { Interval = 8 };
        _animTimer.Tick += OnAnimTick;
    }

    private bool _animActive;

    private void StopPillAnimation()
    {
        if (!_animActive) return;
        _animActive = false;
        _animTimer.Stop();
        AppleTheme.EndHighResAnimation();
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
        if (!IsHandleCreated || Width <= 4 || !AppleTheme.ShouldAnimate())
        {
            StopPillAnimation();
            _pillX = _toPillX;
            Invalidate();
            return;
        }

        _fromPillX = _pillX;
        _animStartMs = Stopwatch.GetTimestamp();
        if (!_animActive)
        {
            _animActive = true;
            AppleTheme.BeginHighResAnimation();
        }
        _animTimer.Start();
    }

    private void OnAnimTick(object? sender, EventArgs e)
    {
        double elapsedMs = (double)(Stopwatch.GetTimestamp() - _animStartMs) * 1000.0 / Stopwatch.Frequency;
        double t = elapsedMs / 210.0;
        if (t >= 1.0)
        {
            StopPillAnimation();
            _pillX = _toPillX;
            Invalidate();
            Update();
            return;
        }

        double eased = AppleTheme.EaseOutBack(t, 0.50);
        _pillX = (float)(_fromPillX + (_toPillX - _fromPillX) * eased);
        Invalidate();
        Update();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (!_animTimer.Enabled)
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
        using (var trackBrush = new SolidBrush(AppleTheme.BgInput))
        using (var trackPen = new Pen(AppleTheme.BorderSubtle, 1f))
        {
            g.FillPath(trackBrush, trackPath);
            g.DrawPath(trackPen, trackPath);
        }

        float segW = Math.Max(1f, (Width - pad * 2f) / Math.Max(1, _labels.Count));
        var pillRect = new RectangleF(_pillX, pad, segW, Math.Max(2f, Height - pad * 2f));
        using (var pillPath = AppleTheme.RoundedRect(pillRect, 7f * s))
        using (var pillBrush = new SolidBrush(AppleTheme.BgElevated))
        using (var pillPen = new Pen(AppleTheme.BorderStrong, 1f))
        {
            g.FillPath(pillBrush, pillPath);
            g.DrawPath(pillPen, pillPath);
        }

        if (Focused && _focusFromKeyboard)
        {
            using var focusPath = AppleTheme.RoundedRect(trackRect, 9f * s);
            using var focusPen = new Pen(AppleTheme.AccentBlue, 1.5f);
            g.DrawPath(focusPen, focusPath);
        }

        using var activeFont = AppleTheme.CreateFont(11.5f, FontStyle.Bold, s);
        using var inactiveFont = AppleTheme.CreateFont(11.5f, FontStyle.Regular, s);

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
        {
            StopPillAnimation();
            _animTimer.Dispose();
        }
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
    private long _animStartMs;
    private readonly System.Windows.Forms.Timer _animTimer;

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
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.CheckButton;
        Margin = new Padding(0, 4, 8, 4);
        _animTimer = new System.Windows.Forms.Timer { Interval = 8 };
        _animTimer.Tick += OnAnimTick;
    }

    private bool _animActive;

    private void StopSlideAnimation()
    {
        if (!_animActive) return;
        _animActive = false;
        _animTimer.Stop();
        AppleTheme.EndHighResAnimation();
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
        if (!IsHandleCreated || !AppleTheme.ShouldAnimate())
        {
            StopSlideAnimation();
            _slideProgress = _toProgress;
            Invalidate();
            return;
        }

        _fromProgress = _slideProgress;
        _animStartMs = Stopwatch.GetTimestamp();
        if (!_animActive)
        {
            _animActive = true;
            AppleTheme.BeginHighResAnimation();
        }
        _animTimer.Start();
    }

    private void OnAnimTick(object? sender, EventArgs e)
    {
        double elapsedMs = (double)(Stopwatch.GetTimestamp() - _animStartMs) * 1000.0 / Stopwatch.Frequency;
        double t = elapsedMs / 200.0;
        if (t >= 1.0)
        {
            StopSlideAnimation();
            _slideProgress = _toProgress;
            Invalidate();
            Update();
            return;
        }

        double eased = AppleTheme.EaseOutBack(t, 0.85);
        _slideProgress = _fromProgress + (_toProgress - _fromProgress) * eased;
        Invalidate();
        Update();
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
        using (var trackBrush = new SolidBrush(trackCol))
        {
            g.FillPath(trackBrush, trackPath);
        }

        if (Focused && _focusFromKeyboard)
        {
            var focusRect = new RectangleF(0.5f, trackY - 0.5f, trackW + 1f, trackH + 1f);
            using var focusPath = AppleTheme.RoundedRect(focusRect, (trackH + 1f) / 2f);
            using var focusPen = new Pen(AppleTheme.AccentBlue, 1.5f);
            g.DrawPath(focusPen, focusPath);
        }

        float thumbDia = 18f * s;
        float pad = 2f * s;
        float midT = _animActive ? (float)Math.Clamp((double)(Stopwatch.GetTimestamp() - _animStartMs) * 1000.0 / Stopwatch.Frequency / 200.0, 0.0, 1.0) : 0f;
        float squash = _pressed ? 5f * s : (_animActive ? (float)(2.5 * s * Math.Sin(Math.PI * midT)) : 0f);
        float thumbW = thumbDia + squash;
        float travel = trackW - pad * 2f - thumbDia;
        // Preserve subtle OutBack overshoot (~1px) instead of clamping to a hard wall.
        float rawX = trackRect.X + pad + (float)(travel * _slideProgress);
        float thumbX = _slideProgress > 0.5
            ? Math.Max(trackRect.X + pad - 1.5f * s, rawX - squash)
            : Math.Max(trackRect.X + pad - 1.5f * s, rawX);

        var thumbRect = new RectangleF(thumbX, trackY + pad, thumbW, thumbDia);
        var shadowRect = new RectangleF(thumbRect.X, thumbRect.Y + 1f * s, thumbRect.Width, thumbRect.Height);
        using (var shadowPath = AppleTheme.RoundedRect(shadowRect, thumbDia / 2f))
        using (var shadowBrush = new SolidBrush(Color.FromArgb(76, 0, 0, 0)))
            g.FillPath(shadowBrush, shadowPath);

        using (var thumbPath = AppleTheme.RoundedRect(thumbRect, thumbDia / 2f))
        using (var thumbBrush = new SolidBrush(Color.White))
            g.FillPath(thumbBrush, thumbPath);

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
        {
            StopSlideAnimation();
            _animTimer.Dispose();
        }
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
        _menu?.Dispose();
        _menu = AppleTheme.CreateDarkMenu();
        _menu.Font = AppleTheme.CreateUiFont(9f);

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
        using (var bgBrush = new SolidBrush(bg))
        using (var pen = new Pen(border, 1f))
        {
            g.FillPath(bgBrush, path);
            g.DrawPath(pen, path);
        }

        if (Focused && _focusFromKeyboard)
        {
            using var focusPath = AppleTheme.RoundedRect(rect, 8f * s);
            using var focusPen = new Pen(AppleTheme.AccentBlue, 1.5f);
            g.DrawPath(focusPen, focusPath);
        }

        int chevronArea = (int)Math.Round(22 * s);
        int padL = (int)Math.Round(10 * s);
        string text = SelectedItem?.ToString() ?? "";
        using var font = AppleTheme.CreateFont(11f, FontStyle.Regular, s);
        var textBounds = new Rectangle(padL, 0, Math.Max(10, Width - padL - chevronArea), Height);
        TextRenderer.DrawText(
            g,
            text,
            font,
            textBounds,
            AppleTheme.TextPrimary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);

        // Vector downward chevron on right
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
        if (disposing) _menu?.Dispose();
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
    private int _hoverZone; // 0 = none, -1 = minus, 1 = plus
    private int _pressZone;
    private bool _focusFromKeyboard;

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
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.SpinButton;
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

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int z = HitTestZone(e.X);
        if (z != _hoverZone) { _hoverZone = z; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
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
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_pressZone != 0) { _pressZone = 0; Invalidate(); }
    }

    protected override void OnLostFocus(EventArgs e)
    {
        _focusFromKeyboard = false;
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
        using (var bgBrush = new SolidBrush(AppleTheme.BgInput))
        {
            g.FillPath(bgBrush, path);
            g.SetClip(path);

            float btnW = ButtonZoneWidth;
            if (_hoverZone == -1 || _pressZone == -1)
            {
                using var b = new SolidBrush(_pressZone == -1 ? AppleTheme.BgBtnPressed : AppleTheme.BgElevated);
                g.FillRectangle(b, 0, 0, btnW, Height);
            }
            if (_hoverZone == 1 || _pressZone == 1)
            {
                using var b = new SolidBrush(_pressZone == 1 ? AppleTheme.BgBtnPressed : AppleTheme.BgElevated);
                g.FillRectangle(b, Width - btnW, 0, btnW, Height);
            }

            using var divPen = new Pen(AppleTheme.DividerRow, 1f);
            g.DrawLine(divPen, btnW, 4f * s, btnW, Height - 4f * s);
            g.DrawLine(divPen, Width - btnW, 4f * s, Width - btnW, Height - 4f * s);
            g.ResetClip();

            using var borderPen = new Pen(Focused && _focusFromKeyboard ? AppleTheme.AccentBlue : AppleTheme.BorderInput, Focused && _focusFromKeyboard ? 1.5f : 1f);
            g.DrawPath(borderPen, path);
        }

        float bz = ButtonZoneWidth;
        using var signFont = AppleTheme.CreateFont(13f, FontStyle.Bold, s);
        using var valFont = AppleTheme.CreateFont(11.5f, FontStyle.Bold, s);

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
}
