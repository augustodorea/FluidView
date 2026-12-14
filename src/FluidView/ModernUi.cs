using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FluidView;

/// <summary>Colors, fonts and helpers shared by FluidView's windows. Follows Windows' light/dark app mode.</summary>
internal static class Theme
{
    public const string RepoUrl = "https://github.com/augustodorea/FluidView";

    public static bool Dark { get; private set; } = ReadDark();

    public static Color AccentA => Color.FromArgb(47, 107, 255);    // blue  (icon gradient start)
    public static Color AccentB => Color.FromArgb(139, 77, 255);    // violet (icon gradient end)
    public static Color Page => Dark ? Color.FromArgb(32, 32, 36) : Color.FromArgb(245, 246, 250);
    public static Color Card => Dark ? Color.FromArgb(43, 43, 49) : Color.White;
    public static Color CardHover => Dark ? Color.FromArgb(50, 50, 57) : Color.FromArgb(250, 250, 253);
    public static Color Border => Dark ? Color.FromArgb(58, 58, 66) : Color.FromArgb(229, 231, 238);
    public static Color Text => Dark ? Color.FromArgb(242, 242, 245) : Color.FromArgb(24, 24, 30);
    public static Color SubText => Dark ? Color.FromArgb(160, 160, 170) : Color.FromArgb(104, 106, 118);
    public static Color Highlight => Dark ? Color.FromArgb(28, 120, 120, 255) : Color.FromArgb(18, 47, 107, 255);
    public static Color Track => Dark ? Color.FromArgb(70, 70, 80) : Color.FromArgb(222, 224, 232);

    private static bool ReadDark()
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
    }

    public static Font Display(float pt) => new(Family("Segoe UI Variable Display Semib", "Segoe UI Semibold"), pt, FontStyle.Regular, GraphicsUnit.Point);
    public static Font Body(float pt) => new(Family("Segoe UI Variable Text", "Segoe UI"), pt, FontStyle.Regular, GraphicsUnit.Point);
    public static Font Strong(float pt) => new(Family("Segoe UI Variable Text Semibold", "Segoe UI Semibold"), pt, FontStyle.Regular, GraphicsUnit.Point);
    public static Font Glyphs(float pt) => new(Family("Segoe Fluent Icons", "Segoe MDL2 Assets"), pt, FontStyle.Regular, GraphicsUnit.Point);

    private static readonly Dictionary<string, FontFamily?> Families = new();
    private static FontFamily Family(params string[] names)
    {
        foreach (var n in names)
        {
            if (!Families.TryGetValue(n, out var f))
            {
                try { f = new FontFamily(n); } catch (ArgumentException) { f = null; }
                Families[n] = f;
            }
            if (f != null) return f;
        }
        return FontFamily.GenericSansSerif;
    }

    public static string Version
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "1.0.0";
            int plus = v.IndexOf('+');
            return plus > 0 ? v[..plus] : v;
        }
    }

    public static Icon? AppIcon(int size)
    {
        using var s = typeof(Theme).Assembly.GetManifestResourceStream("FluidView.ico");
        return s == null ? null : new Icon(s, size, size);
    }

    public static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
    }

    public static GraphicsPath Round(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static LinearGradientBrush AccentBrush(RectangleF r) =>
        new(new RectangleF(r.X - 1, r.Y - 1, r.Width + 2, r.Height + 2), AccentA, AccentB, LinearGradientMode.ForwardDiagonal);

    public static Color Mix(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromArgb(
            (int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t),
            (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    }

    // -------------------------------------------------------------- window chrome

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Title bar in the page color (and dark when the app mode is dark), rounded corners.</summary>
    public static void StyleWindow(Form f, bool round = true)
    {
        int dark = Dark ? 1 : 0;
        DwmSetWindowAttribute(f.Handle, 20, ref dark, 4);                       // DWMWA_USE_IMMERSIVE_DARK_MODE
        int caption = ColorTranslator.ToWin32(Page);
        DwmSetWindowAttribute(f.Handle, 35, ref caption, 4);                    // DWMWA_CAPTION_COLOR
        int text = ColorTranslator.ToWin32(Text);
        DwmSetWindowAttribute(f.Handle, 36, ref text, 4);                       // DWMWA_TEXT_COLOR
        int border = ColorTranslator.ToWin32(Border);
        DwmSetWindowAttribute(f.Handle, 34, ref border, 4);                     // DWMWA_BORDER_COLOR
        if (round) { int pref = 2; DwmSetWindowAttribute(f.Handle, 33, ref pref, 4); }   // DWMWCP_ROUND
    }
}

/// <summary>
/// One clock for every small UI animation: steps each running animation about every frame,
/// stops itself when nothing moves.
/// </summary>
internal static class Animator
{
    private static readonly List<Func<double, bool>> Running = new();
    private static readonly System.Windows.Forms.Timer Timer = new() { Interval = 8 };
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static double _last;

    static Animator()
    {
        Timer.Tick += (_, _) =>
        {
            double now = Clock.Elapsed.TotalSeconds, dt = Math.Clamp(now - _last, 0.001, 0.05);
            _last = now;
            for (int i = Running.Count - 1; i >= 0; i--)
                if (!Running[i](dt)) Running.RemoveAt(i);
            if (Running.Count == 0) Timer.Stop();
        };
    }

    /// <summary><paramref name="step"/> gets the frame time and returns false once it is done.</summary>
    public static void Run(Func<double, bool> step)
    {
        if (Running.Contains(step)) return;
        Running.Add(step);
        if (!Timer.Enabled) { _last = Clock.Elapsed.TotalSeconds; Timer.Start(); }
    }
}

/// <summary>A value that eases toward a target with a critically damped spring and repaints its owner.</summary>
internal sealed class Spring
{
    private readonly Control _owner;
    private readonly double _omega;
    private readonly Func<double, bool> _step;
    private double _v;
    public double Value { get; private set; }
    public double Target { get; private set; }

    public Spring(Control owner, double value = 0, double omega = 22)
    {
        _owner = owner; _omega = omega; Value = Target = value;
        _step = dt =>
        {
            double a = _omega * _omega * (Target - Value) - 2 * _omega * _v;
            _v += a * dt; Value += _v * dt;
            bool done = Math.Abs(Target - Value) < 0.002 && Math.Abs(_v) < 0.01;
            if (done) { Value = Target; _v = 0; }
            if (!_owner.IsDisposed) _owner.Invalidate();
            return !done;
        };
    }

    public void To(double target) { Target = target; Animator.Run(_step); }
    public void Jump(double value) { Value = Target = value; _v = 0; _owner.Invalidate(); }
}

/// <summary>Base for custom-drawn controls: double buffered, transparent to the card behind it.</summary>
internal abstract class FluidControl : Control
{
    protected FluidControl()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
    }
    protected float S => DeviceDpi / 96f;
    protected static void Smooth(Graphics g) { g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality; }
}

/// <summary>On/off switch: gradient pill when on, the knob slides with a spring.</summary>
internal sealed class Toggle : FluidControl
{
    private readonly Spring _pos, _hover;
    private bool _on;
    public event Action<bool>? Changed;

    public Toggle(bool on)
    {
        _on = on;
        _pos = new Spring(this, on ? 1 : 0, 20);
        _hover = new Spring(this, 0, 26);
        Size = new Size(40, 20);
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    public bool On
    {
        get => _on;
        set { if (_on == value) return; _on = value; _pos.To(value ? 1 : 0); Changed?.Invoke(value); }
    }

    protected override void OnClick(EventArgs e) { base.OnClick(e); On = !On; }
    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode is Keys.Space or Keys.Enter) On = !On; }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover.To(1); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover.To(0); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Smooth(g);
        float w = Width - 1, h = Height - 1, t = (float)_pos.Value;
        var pill = new RectangleF(0.5f, 0.5f, w, h);
        using (var path = Theme.Round(pill, h / 2))
        {
            using (var off = new SolidBrush(Theme.Track)) g.FillPath(off, path);
            if (t > 0.01)
            {
                using var on = Theme.AccentBrush(pill);
                var state = g.Save();
                using var clip = new Region(path);
                g.Clip = clip;
                // The gradient grows out from the left as the knob travels.
                using var reveal = Theme.Round(new RectangleF(pill.X, pill.Y, h + (w - h) * t, h), h / 2);
                g.FillPath(on, reveal);
                g.Restore(state);
            }
        }
        float grow = (float)_hover.Value * 1.2f * S;
        float d = h - 6 * S + grow;
        float x = 3 * S - grow / 2 + (w - h) * t, y = (h - d) / 2 + 0.5f;
        using var shadow = new SolidBrush(Color.FromArgb(40, 0, 0, 0));
        g.FillEllipse(shadow, x, y + 1 * S, d, d);
        using var knob = new SolidBrush(t > 0.5 ? Color.White : Theme.Mix(Theme.SubText, Color.White, t * 2));
        g.FillEllipse(knob, x, y, d, d);
        if (Focused && ShowFocusCues)
        {
            using var ring = new Pen(Theme.AccentA, 1.5f * S);
            using var fp = Theme.Round(new RectangleF(-1, -1, w + 2, h + 2), (h + 2) / 2);
            g.DrawPath(ring, fp);
        }
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
}

/// <summary>Slider with a gradient fill; the thumb eases to where you click and grows under the mouse.</summary>
internal sealed class FluidSlider : FluidControl
{
    private readonly Spring _shown, _hover;
    private int _value;
    private bool _drag;
    public int Minimum { get; }
    public int Maximum { get; }
    public event Action<int>? Changed;

    public FluidSlider(int min, int max, int value)
    {
        Minimum = min; Maximum = max; _value = Math.Clamp(value, min, max);
        _shown = new Spring(this, Frac(_value), 24);
        _hover = new Spring(this, 0, 26);
        Size = new Size(300, 28);
        Cursor = Cursors.Hand;
        TabStop = true;
    }

    private double Frac(int v) => (double)(v - Minimum) / Math.Max(1, Maximum - Minimum);

    public int Value
    {
        get => _value;
        set
        {
            value = Math.Clamp(value, Minimum, Maximum);
            if (value == _value) return;
            _value = value;
            _shown.To(Frac(value));
            Changed?.Invoke(value);
        }
    }

    private float Pad => 11 * S;
    private void SetFromX(int x) => Value = Minimum + (int)Math.Round((x - Pad) / Math.Max(1, Width - 2 * Pad) * (Maximum - Minimum));

    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); _drag = true; SetFromX(e.X); }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (_drag) SetFromX(e.X); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _drag = false; }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover.To(1); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (!_drag) _hover.To(0); }
    protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Left) Value--; else if (e.KeyCode == Keys.Right) Value++;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Smooth(g);
        float cy = Height / 2f, th = 4 * S, x0 = Pad, x1 = Width - Pad;
        float pos = x0 + (x1 - x0) * (float)_shown.Value;
        var track = new RectangleF(x0, cy - th / 2, x1 - x0, th);
        using (var p = Theme.Round(track, th / 2)) using (var b = new SolidBrush(Theme.Track)) g.FillPath(b, p);
        if (pos - x0 > 0.5f)
        {
            var fill = new RectangleF(x0, cy - th / 2, pos - x0, th);
            using var p = Theme.Round(fill, th / 2);
            using var b = Theme.AccentBrush(track);
            g.FillPath(b, p);
        }
        float r = 9 * S;
        using (var sh = new SolidBrush(Color.FromArgb(Theme.Dark ? 90 : 38, 0, 0, 0))) g.FillEllipse(sh, pos - r, cy - r + 1.2f * S, 2 * r, 2 * r);
        using (var b = new SolidBrush(Theme.Dark ? Color.FromArgb(70, 70, 78) : Color.White)) g.FillEllipse(b, pos - r, cy - r, 2 * r, 2 * r);
        float inner = (4 + 1.6f * (float)_hover.Value) * S;
        using (var b = Theme.AccentBrush(new RectangleF(pos - inner, cy - inner, 2 * inner, 2 * inner)))
            g.FillEllipse(b, pos - inner, cy - inner, 2 * inner, 2 * inner);
        if (Focused && ShowFocusCues)
        {
            using var ring = new Pen(Color.FromArgb(120, Theme.AccentA), 1.5f * S);
            g.DrawEllipse(ring, pos - r - 2 * S, cy - r - 2 * S, 2 * r + 4 * S, 2 * r + 4 * S);
        }
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
}

/// <summary>Pill button: gradient (primary) or quiet (secondary); brightens smoothly on hover.</summary>
internal sealed class PillButton : FluidControl
{
    private readonly bool _primary;
    private readonly Spring _hover, _press;

    public PillButton(string text, bool primary)
    {
        Text = text; _primary = primary;
        _hover = new Spring(this, 0, 26); _press = new Spring(this, 0, 34);
        Font = Theme.Strong(9f);
        Cursor = Cursors.Hand;
        TabStop = true;
        Size = new Size(TextRenderer.MeasureText(text, Font).Width + 30, 28);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover.To(1); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover.To(0); _press.To(0); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _press.To(1); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _press.To(0); }
    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode is Keys.Enter or Keys.Space) OnClick(EventArgs.Empty); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Smooth(g);
        float shrink = (float)_press.Value * 1.5f * S;
        var r = new RectangleF(0.5f + shrink, 0.5f + shrink, Width - 1 - 2 * shrink, Height - 1 - 2 * shrink);
        using var path = Theme.Round(r, r.Height / 2);
        if (_primary)
        {
            using var b = Theme.AccentBrush(r);
            g.FillPath(b, path);
            using var lift = new SolidBrush(Color.FromArgb((int)(40 * _hover.Value), 255, 255, 255));
            g.FillPath(lift, path);
        }
        else
        {
            using var b = new SolidBrush(Theme.Mix(Theme.Card, Theme.Dark ? Color.FromArgb(64, 64, 72) : Color.FromArgb(238, 240, 246), _hover.Value));
            g.FillPath(b, path);
            using var pen = new Pen(Theme.Border, 1);
            g.DrawPath(pen, path);
        }
        TextRenderer.DrawText(g, Text, Font, Rectangle.Round(r), _primary ? Color.White : Theme.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        if (Focused && ShowFocusCues)
        {
            using var ring = new Pen(Theme.AccentA, 1.5f * S);
            using var fp = Theme.Round(new RectangleF(-1, -1, Width + 1, Height + 1), (Height + 2) / 2f);
            g.DrawPath(ring, fp);
        }
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
}

/// <summary>
/// A settings row on a rounded card: icon, title, description, and a control on the right
/// (or a full-width control underneath, for sliders).
/// </summary>
internal sealed class SettingCard : FluidControl
{
    private readonly string _glyph, _title, _desc;
    private readonly Control? _right, _below;
    private readonly string? _belowLeft, _belowRight;
    private readonly Spring _hover;
    private readonly Font _titleFont = Theme.Strong(9.75f), _descFont = Theme.Body(8.75f), _glyphFont = Theme.Glyphs(12.5f), _capFont = Theme.Body(8.5f);
    public Color? Tint { get; init; }

    public SettingCard(string glyph, string title, string desc, Control? right = null, Control? below = null, string? belowLeft = null, string? belowRight = null)
    {
        _glyph = glyph; _title = title; _desc = desc; _right = right; _below = below; _belowLeft = belowLeft; _belowRight = belowRight;
        _hover = new Spring(this, 0, 24);
        if (right != null) Controls.Add(right);
        if (below != null) Controls.Add(below);
        Margin = new Padding(0, 0, 0, 4);
    }

    private int Row => (int)(54 * S);

    public int PreferredHeight(int width) => Row + (_below != null ? (int)(34 * S) : 0);

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_right != null)
            _right.Location = new Point(Width - (int)(16 * S) - _right.Width, (Row - _right.Height) / 2);
        if (_below != null)
        {
            int side = (int)(56 * S);
            _below.Bounds = new Rectangle((int)(50 * S) + side - (int)(8 * S), Row - (int)(10 * S), Width - (int)(50 * S) - 2 * side - (int)(4 * S), (int)(32 * S));
        }
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover.To(1); }
    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (!ClientRectangle.Contains(PointToClient(Cursor.Position))) _hover.To(0);
    }

    // Child controls draw the card behind them (transparent background): repaint them with it.
    protected override void OnInvalidated(InvalidateEventArgs e)
    {
        base.OnInvalidated(e);
        foreach (Control c in Controls) c.Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Smooth(g);
        var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
        using (var path = Theme.Round(r, 8 * S))
        {
            using var b = new SolidBrush(Tint ?? Theme.Mix(Theme.Card, Theme.CardHover, _hover.Value));
            g.FillPath(b, path);
            using var pen = new Pen(Theme.Border, 1);
            g.DrawPath(pen, path);
        }

        // Icon on a soft gradient tile.
        var tile = new RectangleF(14 * S, (Row - 28 * S) / 2, 28 * S, 28 * S);
        using (var tp = Theme.Round(tile, 8 * S))
        {
            using var tb = new LinearGradientBrush(tile, Color.FromArgb(Theme.Dark ? 60 : 30, Theme.AccentA), Color.FromArgb(Theme.Dark ? 60 : 30, Theme.AccentB), LinearGradientMode.ForwardDiagonal);
            g.FillPath(tb, tp);
        }
        TextRenderer.DrawText(g, _glyph, _glyphFont, Rectangle.Round(tile), Theme.Dark ? Color.FromArgb(170, 180, 255) : Theme.AccentA,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

        int tx = (int)(54 * S);
        int textRight = (_right != null ? _right.Left - (int)(16 * S) : Width - (int)(20 * S));
        var titleSize = TextRenderer.MeasureText(_title, _titleFont);
        var descSize = TextRenderer.MeasureText(_desc, _descFont);
        int block = titleSize.Height + descSize.Height - (int)(2 * S);
        int ty = (Row - block) / 2;
        TextRenderer.DrawText(g, _title, _titleFont, new Rectangle(tx, ty, textRight - tx, titleSize.Height), Theme.Text, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(g, _desc, _descFont, new Rectangle(tx, ty + titleSize.Height - (int)(2 * S), textRight - tx, descSize.Height), Theme.SubText, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);

        if (_below != null)
        {
            int cy = _below.Top + _below.Height / 2;
            if (_belowLeft != null)
                TextRenderer.DrawText(g, _belowLeft, _capFont, new Rectangle(tx, cy - 10, _below.Left - tx, 20), Theme.SubText, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            if (_belowRight != null)
                TextRenderer.DrawText(g, _belowRight, _capFont, new Rectangle(_below.Right + (int)(8 * S), cy - 10, Width - _below.Right - (int)(28 * S), 20), Theme.SubText, TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPadding);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _titleFont.Dispose(); _descFont.Dispose(); _glyphFont.Dispose(); _capFont.Dispose(); }
        base.Dispose(disposing);
    }
}

/// <summary>Small caps-like section heading above a group of cards.</summary>
internal sealed class SectionLabel : Label
{
    public SectionLabel(string text)
    {
        Text = text; AutoSize = true; Font = Theme.Strong(8.75f); ForeColor = Theme.SubText;
        Margin = new Padding(2, 10, 0, 4); BackColor = Color.Transparent;
    }
}

/// <summary>Glyphs from Segoe Fluent Icons used across the UI.</summary>
internal static class Glyph
{
    public const string TaskView = "", Settings = "", Info = "", Power = "",
        Touch = "", Speed = "", Title = "", Startup = "", Warning = "", Link = "";
}
