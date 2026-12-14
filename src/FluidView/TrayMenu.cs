using System.Drawing.Drawing2D;

namespace FluidView;

/// <summary>
/// The tray icon's menu, drawn in FluidView's style: a header with the app's identity, items with
/// Fluent icons, a highlight that glides between items and fades, and a short slide-in when it opens.
/// </summary>
internal sealed class TrayMenu : Form
{
    private sealed record Item(string Glyph, string Text, Action Action, bool Separated = false);

    private readonly List<Item> _items = new();
    private readonly Font _head = Theme.Display(11), _sub = Theme.Body(8.75f), _text = Theme.Body(10), _glyph = Theme.Glyphs(12);
    private readonly Icon? _icon = Theme.AppIcon(64);
    private Spring? _hl, _hlAlpha, _slide;
    private int _hot = -1;
    private Point _anchor;

    private float S => DeviceDpi / 96f;
    private int HeaderH => (int)(64 * S);
    private int ItemH => (int)(38 * S);
    private int Pad => (int)(6 * S);
    private int SepH => (int)(9 * S);

    public TrayMenu()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;
        BackColor = Theme.Card;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80;          // WS_EX_TOOLWINDOW: no Alt+Tab entry
            cp.ClassStyle |= 0x20000;    // CS_DROPSHADOW
            return cp;
        }
    }

    public void Add(string glyph, string text, Action action, bool separated = false) => _items.Add(new Item(glyph, text, action, separated));

    /// <summary>Open next to the mouse (the tray icon), kept inside the work area.</summary>
    public void Popup(Point at)
    {
        _anchor = at;
        _hl ??= new Spring(this, 0, 30);
        _hlAlpha ??= new Spring(this, 0, 26);
        _slide ??= new Spring(this, 1, 24);

        int w = (int)(256 * S);
        int h = HeaderH + Pad * 2 + _items.Count * ItemH + _items.Count(i => i.Separated) * SepH;
        var area = Screen.FromPoint(at).WorkingArea;
        int x = Math.Clamp(at.X - w / 2, area.Left + 8, area.Right - w - 8);
        int y = at.Y - h - 10 < area.Top ? at.Y + 10 : at.Y - h - 10;
        y = Math.Clamp(y, area.Top + 8, area.Bottom - h - 8);
        Bounds = new Rectangle(x, y + (int)(10 * S), w, h);
        _restY = y;
        _hot = -1; _hlAlpha.Jump(0);

        Show();
        Theme.StyleWindow(this);
        Activate();
        _slide.Jump(1); _slide.To(0);                    // slide up into place
        Animator.Run(_follow ??= _ => { if (IsDisposed || !Visible) return false; Top = _restY + (int)(10 * S * _slide.Value); return _slide.Value != _slide.Target; });
    }

    private int _restY;
    private Func<double, bool>? _follow;

    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); Hide(); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape) Hide();
        else if (e.KeyCode is Keys.Down or Keys.Up)
        {
            int n = _items.Count;
            SetHot(_hot < 0 ? (e.KeyCode == Keys.Down ? 0 : n - 1) : (_hot + (e.KeyCode == Keys.Down ? 1 : n - 1)) % n);
        }
        else if (e.KeyCode == Keys.Enter && _hot >= 0) Choose(_hot);
    }

    private Rectangle ItemRect(int i)
    {
        int y = HeaderH + Pad;
        for (int k = 0; k < i; k++) y += ItemH + (_items[k + 1].Separated ? SepH : 0);
        return new Rectangle(Pad, y, Width - 2 * Pad, ItemH);
    }

    private int HitTest(Point p)
    {
        for (int i = 0; i < _items.Count; i++) if (ItemRect(i).Contains(p)) return i;
        return -1;
    }

    private void SetHot(int i)
    {
        if (i == _hot) return;
        if (i >= 0)
        {
            if (_hot < 0) _hl!.Jump(ItemRect(i).Y); else _hl!.To(ItemRect(i).Y);   // glide between items
            _hlAlpha!.To(1);
        }
        else _hlAlpha!.To(0);
        _hot = i;
        Cursor = i >= 0 ? Cursors.Hand : Cursors.Default;
    }

    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); SetHot(HitTest(e.Location)); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); SetHot(-1); }
    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        int i = HitTest(e.Location);
        if (i >= 0) Choose(i);
    }

    private void Choose(int i)
    {
        Hide();
        BeginInvoke(_items[i].Action);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Theme.Card);

        // Header: app icon, name, and the gesture that opens the view.
        var band = new RectangleF(0, 0, Width, HeaderH);
        using (var b = new LinearGradientBrush(band, Color.FromArgb(Theme.Dark ? 48 : 26, Theme.AccentA), Color.FromArgb(Theme.Dark ? 48 : 26, Theme.AccentB), LinearGradientMode.Horizontal))
            g.FillRectangle(b, band);
        int ico = (int)(34 * S);
        if (_icon != null) g.DrawIcon(_icon, new Rectangle((int)(16 * S), (HeaderH - ico) / 2, ico, ico));
        int tx = (int)(60 * S);
        var hs = TextRenderer.MeasureText("FluidView", _head);
        var ss = TextRenderer.MeasureText("x", _sub);
        int ty = (HeaderH - hs.Height - ss.Height + (int)(2 * S)) / 2;
        TextRenderer.DrawText(g, "FluidView", _head, new Point(tx, ty), Theme.Text, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, "Deslize 3 dedos para cima", _sub, new Point(tx, ty + hs.Height - (int)(2 * S)), Theme.SubText, TextFormatFlags.NoPadding);
        using (var line = new Pen(Theme.Border)) g.DrawLine(line, 0, HeaderH - 1, Width, HeaderH - 1);

        // Gliding highlight.
        if (_hlAlpha!.Value > 0.01)
        {
            var hr = new RectangleF(Pad, (float)_hl!.Value, Width - 2 * Pad, ItemH);
            using var p = Theme.Round(hr, 6 * S);
            using var b = new SolidBrush(Color.FromArgb((int)(Theme.Highlight.A * 2.2 * _hlAlpha.Value), Theme.Highlight));
            g.FillPath(b, p);
        }

        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            var r = ItemRect(i);
            if (it.Separated)
                using (var pen = new Pen(Theme.Border)) g.DrawLine(pen, r.X + 10 * S, r.Y - SepH / 2f, r.Right - 10 * S, r.Y - SepH / 2f);
            bool hot = i == _hot;
            var gc = hot ? Theme.Mix(Theme.SubText, Theme.AccentA, Theme.Dark ? 0.4 : 0.85) : Theme.SubText;
            TextRenderer.DrawText(g, it.Glyph, _glyph, new Rectangle(r.X + (int)(12 * S), r.Y, (int)(22 * S), r.Height), gc,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, it.Text, _text, new Rectangle(r.X + (int)(46 * S), r.Y, r.Width - (int)(50 * S), r.Height), Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }
}
