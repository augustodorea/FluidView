using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using static FluidView.Native;

namespace FluidView;

internal readonly record struct RectD(double X, double Y, double W, double H)
{
    public static RectD Lerp(RectD a, RectD b, double t) =>
        new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.W + (b.W - a.W) * t, a.H + (b.H - a.H) * t);
    public bool Contains(double px, double py) => px >= X && px < X + W && py >= Y && py < Y + H;
    public RectD Grow(double s) => new(X - W * (s - 1) / 2, Y - H * (s - 1) / 2, W * s, H * s);
}

/// <summary>
/// One window's picture: a small borderless window holding a live DWM thumbnail.
/// Being a real window, Windows 11 gives it rounded corners, a thin border and a soft shadow.
/// It lets the mouse through to the overlay, which does all hit testing.
/// </summary>
internal sealed class Card : NativeWindow, IDisposable
{
    private const int WM_NCHITTEST = 0x0084, HTTRANSPARENT = -1, WM_ERASEBKGND = 0x0014;
    private const int CS_DROPSHADOW = 0x00020000;
    private const int WS_POPUP = unchecked((int)0x80000000);

    public IntPtr Thumb;

    public Card(IntPtr owner)
    {
        CreateHandle(new CreateParams
        {
            Caption = "FluidView card",
            Parent = owner,                                    // owned popup: stays above the overlay
            Style = WS_POPUP,
            // (WS_EX_NOREDIRECTIONBITMAP would make resizing cheaper, but DWM then draws no thumbnail.)
            ExStyle = (int)(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE),
            ClassStyle = CS_DROPSHADOW,
            Width = 1, Height = 1,
        });
        int round = DWMWCP_ROUND;
        DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
        SetBorder(false);
    }

    public void SetBorder(bool highlighted) => SetBorder(highlighted, 1);

    /// <summary><paramref name="amount"/> 0..1 fades the edge in from the dim background color.</summary>
    public void SetBorder(bool highlighted, double amount)
    {
        // COLORREF 0x00BBGGRR. A light, slightly blue edge when hovered; a faint one otherwise.
        int to = highlighted ? 0x00FFE0C8 : 0x00505050, from = 0x00262626;
        int Mix(int shift) => (int)Math.Round(((from >> shift) & 0xFF) + ((((to >> shift) & 0xFF) - ((from >> shift) & 0xFF)) * Math.Clamp(amount, 0, 1))) << shift;
        int color = Mix(0) | Mix(8) | Mix(16);
        DwmSetWindowAttribute(Handle, DWMWA_BORDER_COLOR, ref color, sizeof(int));
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NCHITTEST) { m.Result = new IntPtr(HTTRANSPARENT); return; }
        if (m.Msg == WM_ERASEBKGND) { m.Result = new IntPtr(1); return; }   // the thumbnail covers it all
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (Thumb != IntPtr.Zero) { DwmUnregisterThumbnail(Thumb); Thumb = IntPtr.Zero; }
        DestroyHandle();
    }
}

/// <summary>
/// Full-screen view of the open windows. The wallpaper is a live DWM thumbnail on this form;
/// each window is a <see cref="Card"/> above it. Moving them costs no repaint: each frame only
/// tells the compositor where to draw them.
/// Progress 0 = every window where it really is; 1 = all windows laid out in a grid.
/// </summary>
internal sealed class Overlay : Form
{
    private sealed class Item
    {
        public IntPtr Hwnd;
        public IntPtr Thumb;          // light thumbnail drawn on the overlay: used while things move
        public Card Card = null!;     // rounded card with shadow: shown only once the grid is at rest
        public RectD Start, Target;
        public RECT Source;
        public string Title = "";
        public double Hover, HoverVelocity, HoverTarget;   // hover enlargement 0..1, on its own spring
        public RECT Placed;                                // last position given to the card, screen pixels
    }

    // Cards are real windows: resizing them every frame makes the compositor reallocate their surfaces
    // and drops frames. So the grid moves as overlay thumbnails, and the cards take over only at rest.
    private bool _cardsShown;

    // When the grid comes to rest the square thumbnails fade out over the rounded cards beneath them,
    // so the corners soften into curves instead of snapping. 1 = thumbnails fully over the cards.
    private double _cornerFade = 1;
    private bool _cornerAnimating;
    private const double CornerFadeSeconds = 0.22;

    private readonly List<Item> _items = new();
    private IntPtr _desktopThumb;
    private Rectangle _area;            // working area of the primary screen, in screen pixels
    private Item? _hovered;

    public double Progress { get; private set; }
    public bool Active { get; private set; }

    // Springs: the view itself (after the fingers lift, on click or Esc) and the hover enlargement.
    private bool _animating, _hoverAnimating, _labelAnimating;
    private Labels? _labels;
    private double _labelOpacity, _labelTarget;
    private Item? _labelFor;      // window whose title is drawn in the label layer
    private double _target, _velocity;
    private IntPtr _activateOnClose;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastTick, _omega = 16;

    // Frame timing of the last animation, written to the log.
    public Action<string>? Log;
    private int _frames, _slowFrames;
    private double _worstFrame, _workTotal;

    private const double HoverScale = 0.045;   // hovered window grows by 4.5 %

    // Desktops strip across the top (Mission Control's Spaces bar).
    private SpacesBar? _spaces;
    private int _reserve;                       // height kept free at the top for the strip
    private int _currentDesktop;
    private Action? _afterClose;                // switch or add a desktop once the windows are home
    private readonly List<Bitmap> _icons = new();

    public Overlay()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.Black;
        KeyPreview = true;
        Text = "FluidView";
        Application.Idle += (_, _) => RunAnimation();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= (int)WS_EX_TOOLWINDOW; // keep it out of Alt+Tab
            return cp;
        }
    }

    // ---------------------------------------------------------------- open / close

    public void Begin()
    {
        if (Active) return;
        _area = Screen.PrimaryScreen!.WorkingArea;

        var windows = CollectWindows();
        IntPtr progman = FindWindow("Progman", null);
        if (progman != IntPtr.Zero && DwmRegisterThumbnail(Handle, progman, out _desktopThumb) != 0) _desktopThumb = IntPtr.Zero;

        Active = true;
        Progress = 0;
        _hovered = null;
        _activateOnClose = IntPtr.Zero;

        if (!Visible) Show();          // ShowWithoutActivation keeps the current app focused until a click
        SetWindowPos(Handle, HWND_TOPMOST, _area.Left, _area.Top, _area.Width, _area.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);

        float scale = DeviceDpi / 96f;
        _reserve = SpacesBar.ReservedHeight(_area, scale);
        var targets = GridLayout(windows.Select(w => w.Bounds).ToList());
        // EnumWindows lists top-most first; create bottom-most first so the stacking matches the screen.
        for (int i = windows.Count - 1; i >= 0; i--)
        {
            var w = windows[i];
            if (DwmRegisterThumbnail(Handle, w.Hwnd, out IntPtr overlayThumb) != 0) continue;
            var card = new Card(Handle);
            if (DwmRegisterThumbnail(card.Handle, w.Hwnd, out IntPtr cardThumb) != 0) { card.Dispose(); DwmUnregisterThumbnail(overlayThumb); continue; }
            card.Thumb = cardThumb;
            _items.Add(new Item
            {
                Hwnd = w.Hwnd, Thumb = overlayThumb, Card = card, Source = w.Source, Title = w.Title,
                Start = new RectD(w.Bounds.Left - _area.Left, w.Bounds.Top - _area.Top, w.Bounds.Width, w.Bounds.Height),
                Target = targets[i],
            });
        }

        _labels ??= new Labels(Handle);
        _labelOpacity = _labelTarget = 0;
        _labelFor = null;

        if (_spaces == null)
        {
            _spaces = new SpacesBar(Handle);
            _spaces.DesktopClicked += i =>
            {
                int steps = i - _currentDesktop;
                if (steps != 0) _afterClose = () => VirtualDesktops.Switch(steps);
                Settle(0, 0, fast: true);
            };
            _spaces.AddClicked += () => { _afterClose = VirtualDesktops.Add; Settle(0, 0, fast: true); };
        }
        try { _spaces.Load(CollectDesktops(), _area, scale); }
        catch (Exception ex) { Log?.Invoke("Areas de trabalho: " + ex.Message); }
        _afterClose = null;

        _cardsShown = false;
        Apply();
        SetForegroundWindow(Handle);   // may be refused by Windows; clicks still work
    }

    private void End()
    {
        // At progress 0 every thumbnail sits exactly over its real window, so hiding the overlay changes nothing on screen.
        _labels?.SetOpacity(0);
        _labelOpacity = _labelTarget = 0; _labelAnimating = false; _labelFor = null;
        _spaces?.Hide();
        Hide();
        foreach (var b in _icons) b.Dispose();
        _icons.Clear();
        if (_desktopThumb != IntPtr.Zero) { DwmUnregisterThumbnail(_desktopThumb); _desktopThumb = IntPtr.Zero; }
        foreach (var it in _items) { DwmUnregisterThumbnail(it.Thumb); it.Card.Dispose(); }
        _items.Clear();
        _cardsShown = false;
        Active = false;
        _animating = _hoverAnimating = _cornerAnimating = false;
        _cornerFade = 1;
        Progress = 0;
        if (_activateOnClose != IntPtr.Zero)
        {
            if (IsIconic(_activateOnClose)) ShowWindow(_activateOnClose, SW_RESTORE);
            SetForegroundWindow(_activateOnClose);
            _activateOnClose = IntPtr.Zero;
        }
        var then = _afterClose;
        _afterClose = null;
        then?.Invoke();
    }

    /// <summary>Follow the fingers directly (no animation).</summary>
    public void Track(double progress)
    {
        if (!Active) Begin();
        _animating = false;
        Progress = progress;
        Apply();
    }

    /// <summary>Let go: spring to open (1) or closed (0), starting with the finger's speed.</summary>
    public void Settle(double target, double velocity, bool fast = false)
    {
        if (!Active) return;
        if (target <= 0) SetHover(null);
        _target = target;
        _velocity = velocity;
        _omega = (fast ? 19 : 16) * Settings.Current.Speed;
        StartClock();
        _animating = true;
        _frames = 0; _slowFrames = 0; _worstFrame = 0; _workTotal = 0;
    }

    // ---------------------------------------------------------------- animation

    private void StartClock()
    {
        if (!_animating && !_hoverAnimating && !_labelAnimating && !_cornerAnimating) _lastTick = _clock.Elapsed.TotalSeconds - 1.0 / 120;
    }

    private void RunAnimation()
    {
        while ((_animating || _hoverAnimating || _labelAnimating || _cornerAnimating) && !PeekMessage(out _, IntPtr.Zero, 0, 0, 0))
        {
            DwmFlush();   // wait for the next screen refresh: one step per frame at the display's rate
            double now = _clock.Elapsed.TotalSeconds;
            double dt = Math.Clamp(now - _lastTick, 0.001, 1.0 / 30);
            _lastTick = now;

            if (_animating)
            {
                _frames++;
                if (dt > 1.5 / 120) _slowFrames++;
                _worstFrame = Math.Max(_worstFrame, dt);
            }

            bool closeNow = false;
            if (_animating)
            {
                // Critically damped spring: no overshoot, settles fast.
                if (Step(ref _velocity, Progress, _target, _omega, dt, out double p))
                {
                    Progress = _target;
                    _animating = false;
                    closeNow = _target <= 0;
                }
                else Progress = p;
            }

            if (_hoverAnimating)
            {
                bool moving = false;
                foreach (var it in _items)
                {
                    if (it.Hover == it.HoverTarget && it.HoverVelocity == 0) continue;
                    // Slightly underdamped: grows with a soft, quick ease and settles without a visible bounce.
                    if (Step(ref it.HoverVelocity, it.Hover, it.HoverTarget, 20 * Settings.Current.Speed, dt, out double h, damping: 0.85))
                    { it.Hover = it.HoverTarget; it.HoverVelocity = 0; }
                    else { it.Hover = h; moving = true; }
                }
                _hoverAnimating = moving;
            }

            if (_cornerAnimating)
            {
                _cornerFade = Math.Max(0, _cornerFade - dt * Settings.Current.Speed / CornerFadeSeconds);
                if (_cornerFade == 0) _cornerAnimating = false;
            }

            if (_labelAnimating)
            {
                // The hovered window's title fades in (0.16 s) and out (0.12 s).
                _labelOpacity = _labelTarget > _labelOpacity
                    ? Math.Min(_labelTarget, _labelOpacity + dt * Settings.Current.Speed / 0.16)
                    : Math.Max(_labelTarget, _labelOpacity - dt * Settings.Current.Speed / 0.12);
                _labels?.SetOpacity(_labelOpacity * _labelOpacity * (3 - 2 * _labelOpacity));
                if (_labelOpacity == _labelTarget) _labelAnimating = false;
            }

            double before = _clock.Elapsed.TotalSeconds;
            Apply();
            _workTotal += _clock.Elapsed.TotalSeconds - before;
            if (closeNow || (!_animating && _frames > 0))
            {
                Log?.Invoke($"Animacao: {_frames} quadros, {_slowFrames} atrasados, pior {_worstFrame * 1000:F1} ms, trabalho medio {_workTotal / Math.Max(1, _frames) * 1000:F2} ms/quadro");
                _frames = 0;
            }
            if (closeNow) End();
        }
    }

    /// <summary>One step of a spring toward <paramref name="target"/>. Returns true when it has settled.</summary>
    private static bool Step(ref double velocity, double value, double target, double omega, double dt, out double next, double damping = 1)
    {
        double accel = omega * omega * (target - value) - 2 * damping * omega * velocity;
        velocity += accel * dt;
        next = value + velocity * dt;
        return Math.Abs(target - next) < 0.002 && Math.Abs(velocity) < 0.02;
    }

    private void Apply()
    {
        double p = Math.Max(0, Progress);
        // Ease the layout motion slightly; above 1 it stretches a little (rubber band).
        double t = p <= 1 ? p * p * (3 - 2 * p) * 0.35 + p * 0.65 : 1 + (p - 1) * 0.3;

        if (_desktopThumb != IntPtr.Zero)
        {
            var props = new DWM_THUMBNAIL_PROPERTIES
            {
                Flags = DWM_TNP_RECTDESTINATION | DWM_TNP_RECTSOURCE | DWM_TNP_OPACITY | DWM_TNP_VISIBLE,
                Destination = new RECT(0, 0, _area.Width, _area.Height),
                Source = new RECT(_area.Left, _area.Top, _area.Right, _area.Bottom),
                Opacity = (byte)Math.Clamp(255 * (1 - 0.45 * Math.Min(1, p)), 0, 255), // black behind it dims the wallpaper
                Visible = 1,
            };
            DwmUpdateThumbnailProperties(_desktopThumb, ref props);
        }

        _spaces?.Place(Math.Min(1, t));

        if (_items.Count == 0) return;

        // Grid at rest: rounded cards. Anything moving: overlay thumbnails, which cost nothing to move.
        bool showCards = !_animating && Progress == 1;
        var rects = new RECT[_items.Count];   // overlay client coordinates (the overlay covers _area)
        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            var r = RectD.Lerp(it.Start, it.Target, t);
            if (it.Hover != 0) r = r.Grow(1 + HoverScale * it.Hover * Math.Min(1, p));
            rects[i] = new RECT((int)Math.Round(r.X), (int)Math.Round(r.Y), (int)Math.Round(r.X + r.W), (int)Math.Round(r.Y + r.H));
        }

        if (showCards && !_cardsShown) { StartClock(); _cornerFade = 1; _cornerAnimating = true; }   // just came to rest: start softening
        if (!showCards) { _cornerAnimating = false; _cornerFade = 1; }
        if (showCards && _cornerAnimating)
            foreach (var it in _items) it.Card.SetBorder(it == _hovered, 1 - _cornerFade);

        if (showCards)
        {
            // Place and show the cards first, then hide the thumbnails under them: no frame without a picture.
            IntPtr batch = BeginDeferWindowPos(_items.Count);
            for (int i = 0; i < _items.Count; i++)
            {
                var it = _items[i];
                var rc = rects[i];
                var props = new DWM_THUMBNAIL_PROPERTIES
                {
                    Flags = DWM_TNP_RECTDESTINATION | DWM_TNP_RECTSOURCE | DWM_TNP_VISIBLE | DWM_TNP_SOURCECLIENTAREAONLY,
                    Destination = new RECT(0, 0, rc.Width, rc.Height),
                    Source = it.Source, Visible = 1, SourceClientAreaOnly = 0,
                };
                DwmUpdateThumbnailProperties(it.Card.Thumb, ref props);

                bool same = rc.Left == it.Placed.Left && rc.Top == it.Placed.Top && rc.Width == it.Placed.Width && rc.Height == it.Placed.Height;
                if (same && _cardsShown) continue;
                it.Placed = rc;
                if (batch != IntPtr.Zero)
                    batch = DeferWindowPos(batch, it.Card.Handle, IntPtr.Zero, rc.Left + _area.Left, rc.Top + _area.Top, rc.Width, rc.Height,
                        SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_NOCOPYBITS | (_cardsShown ? 0 : SWP_SHOWWINDOW));
            }
            if (batch != IntPtr.Zero) EndDeferWindowPos(batch);
        }

        for (int i = 0; i < _items.Count; i++)
        {
            var props = new DWM_THUMBNAIL_PROPERTIES
            {
                Flags = DWM_TNP_RECTDESTINATION | DWM_TNP_RECTSOURCE | DWM_TNP_VISIBLE | DWM_TNP_SOURCECLIENTAREAONLY | DWM_TNP_OPACITY,
                Destination = rects[i], Source = _items[i].Source,
                Visible = showCards && _cornerFade <= 0 ? 0 : 1, SourceClientAreaOnly = 0,
                Opacity = showCards ? (byte)Math.Round(255 * _cornerFade * _cornerFade * (3 - 2 * _cornerFade)) : (byte)255,
            };
            DwmUpdateThumbnailProperties(_items[i].Thumb, ref props);
        }

        if (!showCards && _cardsShown)
        {
            // Thumbnails are visible again (above); now the cards can go.
            IntPtr batch = BeginDeferWindowPos(_items.Count);
            foreach (var it in _items)
                if (batch != IntPtr.Zero)
                    batch = DeferWindowPos(batch, it.Card.Handle, IntPtr.Zero, 0, 0, 0, 0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_HIDEWINDOW);
            if (batch != IntPtr.Zero) EndDeferWindowPos(batch);
        }
        _cardsShown = showCards;

        // Title of the hovered window: only while the grid is at rest; gone at once when anything moves.
        if (!showCards)
        {
            if (_labelOpacity > 0 || _labelTarget > 0) { _labelAnimating = false; _labelOpacity = _labelTarget = 0; _labels?.SetOpacity(0); }
            _labelFor = null;
        }
        else if (_hovered != null && _labelFor != _hovered) ShowLabel(_hovered);
    }

    private void ShowLabel(Item? it)
    {
        if (_labels == null) return;
        if (!Settings.Current.HoverTitles) it = null;   // titles turned off: only ever fade out
        if (it == null)
        {
            _labelTarget = 0;                       // fade out where it is
        }
        else
        {
            if (_labelFor != it)
            {
                _labels.SetOpacity(0);
                _labelOpacity = 0;
                var screen = new RectD(it.Target.X + _area.Left, it.Target.Y + _area.Top, it.Target.W, it.Target.H);
                _labels.Render(screen, it.Title, DeviceDpi / 96f);
            }
            _labelTarget = 1;
        }
        _labelFor = it;
        if (_labelOpacity != _labelTarget && !_labelAnimating) { StartClock(); _labelAnimating = true; }
    }

    // ---------------------------------------------------------------- mouse / keyboard

    private void SetHover(Item? hit)
    {
        if (hit == _hovered) return;
        if (_hovered != null) { _hovered.HoverTarget = 0; _hovered.Card.SetBorder(false); }
        _hovered = hit;
        if (hit != null) { hit.HoverTarget = 1; hit.Card.SetBorder(true); }
        StartClock();
        _hoverAnimating = true;
        if (_cardsShown) ShowLabel(hit);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _spaces?.ClearHover();
        if (!Active || (_animating && _target <= 0) || Progress < 0.9) return;
        SetHover(HitTest(e.X, e.Y));
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (Active) SetHover(null);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (!Active) return;
        var hit = HitTest(e.X, e.Y);
        if (hit != null)
        {
            // The chosen window flies back on top of the others: thumbnails stack in the order they were
            // registered, so register it again (the new one is drawn above the rest).
            if (DwmRegisterThumbnail(Handle, hit.Hwnd, out IntPtr top) == 0)
            {
                DwmUnregisterThumbnail(hit.Thumb);
                hit.Thumb = top;
            }
            _items.Remove(hit);
            _items.Add(hit);
            // Bring the real window forward now, hidden behind the overlay, so nothing jumps when the overlay goes.
            if (IsIconic(hit.Hwnd)) ShowWindow(hit.Hwnd, SW_RESTORE);
            SetForegroundWindow(hit.Hwnd);
            SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
        Settle(0, 0, fast: true);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape) Settle(0, 0);
    }

    private Item? HitTest(int x, int y)
    {
        for (int i = _items.Count - 1; i >= 0; i--)
            if (_items[i].Target.Contains(x, y)) return _items[i];
        return null;
    }

    // ---------------------------------------------------------------- windows and layout

    private sealed record WindowInfo(IntPtr Hwnd, Rectangle Bounds, RECT Source, string Title);

    private List<WindowInfo> CollectWindows()
    {
        var list = new List<WindowInfo>();
        IntPtr self = Handle;
        var cls = new StringBuilder(64);
        EnumWindows((h, _) =>
        {
            if (h == self || !IsWindowVisible(h) || IsIconic(h)) return true;
            long ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
            if ((ex & WS_EX_TOOLWINDOW) != 0 || (ex & WS_EX_NOACTIVATE) != 0) return true;
            if (GetWindow(h, GW_OWNER) != IntPtr.Zero && (ex & WS_EX_APPWINDOW) == 0) return true;
            int len = GetWindowTextLength(h);
            if (len == 0) return true;
            if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true; // other desktop / suspended app
            cls.Clear(); GetClassName(h, cls, cls.Capacity);
            string c = cls.ToString();
            if (c is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;

            if (!GetWindowRect(h, out var wr)) return true;
            RECT frame = wr;
            if (DwmGetWindowAttribute(h, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT f, Marshal.SizeOf<RECT>()) == 0) frame = f;
            if (frame.Width < 50 || frame.Height < 50) return true;

            // Visible frame, without the invisible resize borders, in the window's own coordinates.
            var source = new RECT(frame.Left - wr.Left, frame.Top - wr.Top, frame.Right - wr.Left, frame.Bottom - wr.Top);
            var title = new StringBuilder(len + 1);
            GetWindowText(h, title, title.Capacity);
            list.Add(new WindowInfo(h, Rectangle.FromLTRB(frame.Left, frame.Top, frame.Right, frame.Bottom), source, title.ToString()));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>Development aid: the desktops strip as it would look now, over a dimmed background.</summary>
    public Bitmap SnapshotSpaces()
    {
        _area = Screen.PrimaryScreen!.WorkingArea;
        float scale = DeviceDpi / 96f;
        _spaces ??= new SpacesBar(Handle);
        _spaces.Load(CollectDesktops(), _area, scale);
        using var strip = _spaces.Picture();
        var bmp = new Bitmap(strip.Width, strip.Height + 20);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.FromArgb(70, 74, 82));
        g.DrawImage(strip, 0, 0);
        _spaces.Hide();
        return bmp;
    }

    /// <summary>Every desktop with the windows on it (windows on other desktops are cloaked but still listed).</summary>
    private List<SpacesBar.Desktop> CollectDesktops()
    {
        var ids = VirtualDesktops.All();
        var current = VirtualDesktops.Current();
        if (ids.Count == 0) ids.Add(current);                 // never more than one desktop: the shell keeps no list
        if (!ids.Contains(current)) current = ids[0];
        _currentDesktop = ids.IndexOf(current);

        var perDesktop = ids.ToDictionary(id => id, _ => new List<(RectangleF, Bitmap?)>());
        IntPtr self = Handle;
        var cls = new StringBuilder(64);
        EnumWindows((h, _) =>
        {
            if (h == self || !IsWindowVisible(h) || IsIconic(h)) return true;
            long ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
            if ((ex & WS_EX_TOOLWINDOW) != 0 || (ex & WS_EX_NOACTIVATE) != 0) return true;
            if (GetWindow(h, GW_OWNER) != IntPtr.Zero && (ex & WS_EX_APPWINDOW) == 0) return true;
            if (GetWindowTextLength(h) == 0) return true;
            cls.Clear(); GetClassName(h, cls, cls.Capacity);
            if (cls.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;

            bool cloaked = DwmGetWindowAttribute(h, DWMWA_CLOAKED, out int c, sizeof(int)) == 0 && c != 0;
            Guid desk = ids.Count == 1 ? ids[0] : VirtualDesktops.DesktopOf(h);
            if (!perDesktop.TryGetValue(desk, out var list)) return true;          // pinned to all desktops, or unknown
            if (cloaked && desk == current) return true;                         // hidden for another reason (suspended app)
            if (cloaked && ids.Count == 1) return true;

            if (DwmGetWindowAttribute(h, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT f, Marshal.SizeOf<RECT>()) != 0 && !GetWindowRect(h, out f)) return true;
            if (f.Width < 50 || f.Height < 50) return true;
            var icon = WindowIcon(h);
            if (icon != null) _icons.Add(icon);
            list.Add((new RectangleF(f.Left - _area.Left, f.Top - _area.Top, f.Width, f.Height), icon));
            return true;
        }, IntPtr.Zero);

        var result = new List<SpacesBar.Desktop>();
        for (int i = 0; i < ids.Count; i++)
        {
            var wins = perDesktop[ids[i]];
            wins.Reverse();                                    // EnumWindows is top-most first; draw bottom-most first
            result.Add(new SpacesBar.Desktop(ids[i], VirtualDesktops.Name(ids[i], i), VirtualDesktops.Wallpaper(ids[i]), wins, i == _currentDesktop));
        }
        return result;
    }

    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")] private static extern IntPtr GetClassLongPtr(IntPtr hwnd, int index);

    private static Bitmap? WindowIcon(IntPtr h)
    {
        const uint WM_GETICON = 0x007F, SMTO_ABORTIFHUNG = 0x0002;
        IntPtr icon = IntPtr.Zero;
        foreach (int kind in new[] { 1, 2, 0 })   // ICON_BIG, ICON_SMALL2, ICON_SMALL
        {
            if (SendMessageTimeout(h, WM_GETICON, kind, IntPtr.Zero, SMTO_ABORTIFHUNG, 40, out icon) != IntPtr.Zero && icon != IntPtr.Zero) break;
            icon = IntPtr.Zero;
        }
        if (icon == IntPtr.Zero) icon = GetClassLongPtr(h, -14);   // GCLP_HICON
        if (icon == IntPtr.Zero) icon = GetClassLongPtr(h, -34);   // GCLP_HICONSM
        if (icon == IntPtr.Zero) return null;
        try { using var ic = Icon.FromHandle(icon); return ic.ToBitmap(); } catch { return null; }
    }

    /// <summary>Grid that keeps each window's shape and makes the windows as large as possible.</summary>
    private List<RectD> GridLayout(List<Rectangle> sizes)
    {
        int n = sizes.Count;
        var result = new List<RectD>(n);
        if (n == 0) return result;

        double margin = _area.Height * 0.07, gap = _area.Height * 0.045;
        double top0 = Math.Max(margin, _reserve + margin * 0.35);   // below the desktops strip
        double W = _area.Width - 2 * margin, H = _area.Height - top0 - margin;

        int bestCols = 1; double bestScore = -1;
        for (int cols = 1; cols <= n; cols++)
        {
            int rows = (n + cols - 1) / cols;
            double cw = (W - gap * (cols - 1)) / cols, ch = (H - gap * (rows - 1)) / rows;
            if (cw <= 0 || ch <= 0) continue;
            double area = sizes.Sum(s => { double k = Math.Min(1, Math.Min(cw / s.Width, ch / s.Height)); return k * k * s.Width * s.Height; });
            if (area > bestScore) { bestScore = area; bestCols = cols; }
        }

        int c0 = bestCols, r0 = (n + c0 - 1) / c0;
        double cellW = (W - gap * (c0 - 1)) / c0, cellH = (H - gap * (r0 - 1)) / r0;
        double gridH = r0 * cellH + (r0 - 1) * gap;
        double top = top0 + (H - gridH) / 2;
        for (int i = 0; i < n; i++)
        {
            int row = i / c0, col = i % c0;
            int inRow = row == r0 - 1 ? n - row * c0 : c0;            // last row may be shorter: center it
            double rowW = inRow * cellW + (inRow - 1) * gap;
            double left = margin + (W - rowW) / 2;
            var s = sizes[i];
            double k = Math.Min(1, Math.Min(cellW / s.Width, cellH / s.Height));
            double w = s.Width * k, h = s.Height * k;
            double cx = left + col * (cellW + gap) + cellW / 2, cy = top + row * (cellH + gap) + cellH / 2;
            result.Add(new RectD(cx - w / 2, cy - h / 2, w, h));
        }
        return result;
    }
}
