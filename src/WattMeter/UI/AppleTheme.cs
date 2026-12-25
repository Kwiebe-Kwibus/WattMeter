using System.Collections.Concurrent;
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

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint uPeriod);

    private const uint SPI_GETCLIENTAREAANIMATION = 0x1042;
    private static int _activeHighResTimers;

    private static void BeginHighResFallback()
    {
        if (Interlocked.Increment(ref _activeHighResTimers) == 1)
        {
            try { timeBeginPeriod(1); } catch { }
        }
    }

    private static void EndHighResFallback()
    {
        if (Interlocked.Decrement(ref _activeHighResTimers) == 0)
        {
            try { timeEndPeriod(1); } catch { }
        }
    }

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
    public static readonly Color TextDisabled = Color.FromArgb(0x7A, 0x7A, 0x82);

    // Semantic Accents
    public static readonly Color AccentBlue = Color.FromArgb(0x0A, 0x84, 0xFF);
    public static readonly Color AccentBlueHover = Color.FromArgb(0x33, 0x99, 0xFF);
    public static readonly Color AccentBluePressed = Color.FromArgb(0x00, 0x6C, 0xE6);
    public static readonly Color AccentBlueTint = Color.FromArgb(46, 0x0A, 0x84, 0xFF);
    public static readonly Color AccentBlueText = Color.FromArgb(0x66, 0xB2, 0xFF);

    public static readonly Color AccentGreen = Color.FromArgb(0x30, 0xD1, 0x58);
    public static readonly Color AccentGreenText = Color.FromArgb(0x5C, 0xE0, 0x7F);

    public static readonly Color AccentAmber = Color.FromArgb(0xFF, 0x9F, 0x0A);
    public static readonly Color AccentAmberTint = Color.FromArgb(38, 0xFF, 0x9F, 0x0A);
    public static readonly Color AccentAmberBorder = Color.FromArgb(87, 0xFF, 0x9F, 0x0A);
    public static readonly Color AccentAmberText = Color.FromArgb(0xFF, 0xB3, 0x40);

    public static readonly Color AccentRed = Color.FromArgb(0xFF, 0x45, 0x3A);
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

    private static readonly ConcurrentDictionary<(int PxTenths, FontStyle Style), Font> FontCache = new();
    private static readonly ConcurrentDictionary<int, SolidBrush> BrushCache = new();
    private static readonly ConcurrentDictionary<(int Argb, int WidthTenths), Pen> PenCache = new();

    public static string FontFamilyName => ResolvedFontFamily.Value;

    // Shared cached GDI objects for OnPaint; callers must not dispose returned instances.
    public static Font GetFont(float basePx, FontStyle style, float scale)
    {
        int keyPx = Math.Max(10, (int)Math.Round(basePx * scale * 10f));
        return FontCache.GetOrAdd((keyPx, style), static k =>
            new Font(FontFamilyName, k.PxTenths / 10f, k.Style, GraphicsUnit.Pixel));
    }

    public static SolidBrush GetBrush(Color color) =>
        BrushCache.GetOrAdd(color.ToArgb(), static argb => new SolidBrush(Color.FromArgb(argb)));

    public static Pen GetPen(Color color, float width = 1f)
    {
        int wt = Math.Max(1, (int)Math.Round(width * 10f));
        return PenCache.GetOrAdd((color.ToArgb(), wt), static k => new Pen(Color.FromArgb(k.Argb), k.WidthTenths / 10f));
    }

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
        if (!Application.MessageLoop)
            return false;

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

    public static bool HasActiveAnimations => Volatile.Read(ref _activeAnimCount) > 0;
    public static event Action? AllAnimationsCompleted;

    private static readonly object AnimLock = new();
    private static readonly List<AnimSubscription> AnimSubs = [];
    private static readonly ManualResetEventSlim AnimWake = new(false);
    private static int _activeAnimCount;
    private static Thread? _vsyncThread;

    internal static IDisposable StartAnimation(Control target, Func<bool> onFrame)
    {
        var sub = new AnimSubscription(target, onFrame);
        lock (AnimLock)
        {
            EnsureVsyncThreadLocked();
            AnimSubs.Add(sub);
            Volatile.Write(ref _activeAnimCount, AnimSubs.Count);
            AnimWake.Set();
        }
        return sub;
    }

    private static void EnsureVsyncThreadLocked()
    {
        if (_vsyncThread is not null) return;
        _vsyncThread = new Thread(VsyncLoop)
        {
            IsBackground = true,
            Name = "WattMeter.VSync",
            Priority = ThreadPriority.AboveNormal
        };
        _vsyncThread.Start();
    }

    private static void VsyncLoop()
    {
        bool usingFallback = false;
        while (true)
        {
            AnimWake.Wait();

            AnimSubscription[] snapshot;
            lock (AnimLock)
            {
                if (AnimSubs.Count == 0)
                {
                    AnimWake.Reset();
                    if (usingFallback)
                    {
                        EndHighResFallback();
                        usingFallback = false;
                    }
                    continue;
                }
                snapshot = [.. AnimSubs];
            }

            int hr = -1;
            try { hr = DwmFlush(); } catch { hr = -1; }
            if (hr != 0)
            {
                if (!usingFallback)
                {
                    BeginHighResFallback();
                    usingFallback = true;
                }
                Thread.Sleep(8);
            }
            else if (usingFallback)
            {
                EndHighResFallback();
                usingFallback = false;
            }

            for (int i = 0; i < snapshot.Length; i++)
                snapshot[i].DispatchTick();
        }
    }

    private static void RemoveSubscription(AnimSubscription sub)
    {
        bool becameIdle = false;
        lock (AnimLock)
        {
            if (AnimSubs.Remove(sub))
            {
                Volatile.Write(ref _activeAnimCount, AnimSubs.Count);
                if (AnimSubs.Count == 0)
                {
                    AnimWake.Reset();
                    becameIdle = true;
                }
            }
        }

        if (becameIdle)
        {
            AllAnimationsCompleted?.Invoke();
        }
    }

    private sealed class AnimSubscription(Control target, Func<bool> onFrame) : IDisposable
    {
        private int _disposed;
        private int _pending;

        public void DispatchTick()
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            if (target.IsDisposed || !target.IsHandleCreated)
            {
                Dispose();
                return;
            }

            if (Interlocked.Exchange(ref _pending, 1) != 0)
                return;

            try
            {
                target.BeginInvoke(RunFrameOnUi);
            }
            catch (ObjectDisposedException)
            {
                Interlocked.Exchange(ref _pending, 0);
                Dispose();
            }
            catch (InvalidOperationException)
            {
                Interlocked.Exchange(ref _pending, 0);
                Dispose();
            }
        }

        private void RunFrameOnUi()
        {
            try
            {
                if (Volatile.Read(ref _disposed) != 0 || target.IsDisposed)
                {
                    Dispose();
                    return;
                }

                if (!onFrame())
                    Dispose();
            }
            finally
            {
                Interlocked.Exchange(ref _pending, 0);
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                RemoveSubscription(this);
        }
    }

    public static ToolTip CreateToolTip(int autoPopMs = 3000)
    {
        int duration = Math.Max(500, autoPopMs);
        var tip = new ToolTip
        {
            InitialDelay = 450,
            ReshowDelay = 200,
            AutoPopDelay = duration
        };
        var autoHideTimer = new System.Windows.Forms.Timer { Interval = duration };
        Control? lastControl = null;
        autoHideTimer.Tick += (_, _) =>
        {
            autoHideTimer.Stop();
            if (lastControl is { IsDisposed: false, IsHandleCreated: true })
            {
                try { tip.Hide(lastControl); } catch { }
            }
            lastControl = null;
        };
        tip.Popup += (_, e) =>
        {
            lastControl = e.AssociatedControl;
            autoHideTimer.Stop();
            if (Application.MessageLoop && lastControl is not null)
                autoHideTimer.Start();
        };
        tip.Disposed += (_, _) =>
        {
            autoHideTimer.Stop();
            autoHideTimer.Dispose();
        };
        return tip;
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
