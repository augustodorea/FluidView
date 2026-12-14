using System.Drawing.Drawing2D;

namespace FluidView;

/// <summary>Stacks its children top to bottom at full width (cards keep their preferred height).</summary>
internal sealed class Stack : Panel
{
    public Stack() { BackColor = Color.Transparent; DoubleBuffered = true; }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int y = 0;
        foreach (Control c in Controls)
        {
            if (!c.Visible) continue;
            y += c.Margin.Top;
            int h = c is SettingCard card ? card.PreferredHeight(Width) : c.Height;
            if (c is Label) c.Location = new Point(c.Margin.Left, y);
            else c.Bounds = new Rectangle(0, y, Width, h);
            y += (c is Label ? c.Height : h) + c.Margin.Bottom;
        }
        if (Height != y) Height = y;
    }
}

/// <summary>App icon, name and tagline at the top of FluidView's windows.</summary>
internal sealed class AppHeader : Control
{
    private readonly Icon? _icon = Theme.AppIcon(256);
    private readonly Font _title = Theme.Display(14), _sub = Theme.Body(8.75f);
    private readonly string _tagline;

    public AppHeader(string tagline, bool withAbout = false)
    {
        _tagline = tagline;
        if (withAbout)
        {
            var about = new PillButton("Sobre", primary: false);
            about.Click += (_, _) => AboutForm.ShowSingle();
            Controls.Add(about);
            Layout += (_, _) => about.Location = new Point(Width - about.Width, (Height - about.Height) / 2);
        }
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Height = 46;
        Margin = new Padding(0, 0, 0, 8);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        float s = DeviceDpi / 96f;
        int ico = (int)(38 * s);
        if (_icon != null) using (var bmp = _icon.ToBitmap()) g.DrawImage(bmp, new Rectangle(0, (Height - ico) / 2, ico, ico));
        int tx = ico + (int)(12 * s);
        var ts = TextRenderer.MeasureText("FluidView", _title);
        var ss = TextRenderer.MeasureText(_tagline, _sub);
        int ty = (Height - ts.Height - ss.Height + (int)(4 * s)) / 2;
        TextRenderer.DrawText(g, "FluidView", _title, new Point(tx, ty), Theme.Text, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, _tagline, _sub, new Point(tx + (int)(1 * s), ty + ts.Height - (int)(4 * s)), Theme.SubText, TextFormatFlags.NoPadding);
    }
}

/// <summary>Base window: page color, themed title bar, content stacked in a fixed-width column.</summary>
internal abstract class FluidWindow : Form
{
    protected readonly Stack Content = new();
    private readonly int _width;

    protected FluidWindow(string title, int width)
    {
        _width = width;
        Text = title;
        Icon = Theme.AppIcon(32);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.Manual;   // centered in OnLoad, once the content has set the size
        BackColor = Theme.Page;
        Font = Theme.Body(9.5f);
        Controls.Add(Content);
        KeyPreview = true;
    }

    protected float S => DeviceDpi / 96f;

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.StyleWindow(this); }

    // The window sizes itself to its content during layout, after Windows would have centered it:
    // center it here, on the screen with the mouse (where the tray icon was clicked).
    private bool _placed;

    protected override void OnLoad(EventArgs e) { base.OnLoad(e); PerformLayout(); Center(); }
    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); if (!_placed) Center(); }
    protected override void OnShown(EventArgs e) { base.OnShown(e); Center(); _placed = true; }

    private void Center()
    {
        var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
        Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 2);
    }

    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Escape) Close(); }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int pad = (int)(20 * S);
        Content.Location = new Point(pad, (int)(16 * S));
        Content.Width = (int)(_width * S);
        Content.PerformLayout();
        var size = new Size(Content.Width + 2 * pad, Content.Bottom + (int)(18 * S));
        if (ClientSize != size) ClientSize = size;
    }
}

/// <summary>Preferences. Every change applies and saves at once.</summary>
internal sealed class SettingsForm : FluidWindow
{
    private static SettingsForm? _open;
    private readonly SettingCard _warning;

    public static void ShowSingle()
    {
        if (_open is { IsDisposed: false }) { _open.Activate(); return; }
        _open = new SettingsForm();
        _open.Show();
    }

    public static Form CreateForSnapshot() => new SettingsForm();

    private SettingsForm() : base("Configurações do FluidView", 420)
    {
        var s = Settings.Current;

        Content.Controls.Add(new AppHeader($"Versão {Theme.Version}", withAbout: true));

        var fix = new PillButton("Corrigir", primary: true);
        fix.Click += (_, _) => Theme.Open("ms-settings:devices-touchpad");
        _warning = new SettingCard(Glyph.Warning, "O gesto de 3 dedos do Windows está ligado",
            "Em Touchpad › Gestos com três dedos, troque para Nada", right: fix)
        { Tint = Theme.Dark ? Color.FromArgb(66, 54, 30) : Color.FromArgb(255, 246, 222), Margin = new Padding(0, 6, 0, 2) };
        Content.Controls.Add(_warning);

        Content.Controls.Add(new SectionLabel("Gesto"));
        var sens = new FluidSlider(0, 10, (int)Math.Round(s.Sensitivity * 10));
        sens.Changed += v => { s.Sensitivity = v / 10.0; s.Save(); };
        Content.Controls.Add(new SettingCard(Glyph.Touch, "Sensibilidade", "Quanto deslizar para abrir a visão inteira",
            below: sens, belowLeft: "Longo", belowRight: "Curto"));

        Content.Controls.Add(new SectionLabel("Animação"));
        var speed = new FluidSlider(6, 16, (int)Math.Round(s.AnimationSpeed * 10));
        speed.Changed += v => { s.AnimationSpeed = v / 10.0; s.Save(); };
        Content.Controls.Add(new SettingCard(Glyph.Speed, "Velocidade", "Ritmo das janelas indo e voltando",
            below: speed, belowLeft: "Calma", belowRight: "Rápida"));
        var titles = new Toggle(s.HoverTitles);
        titles.Changed += v => { s.HoverTitles = v; s.Save(); };
        Content.Controls.Add(new SettingCard(Glyph.Title, "Título no hover", "Mostra o nome da janela sob o mouse", right: titles));

        Content.Controls.Add(new SectionLabel("Sistema"));
        var startup = new Toggle(Settings.StartWithWindows);
        startup.Changed += v => Settings.StartWithWindows = v;
        Content.Controls.Add(new SettingCard(Glyph.Startup, "Iniciar com o Windows", "Abre o FluidView em segundo plano ao entrar", right: startup));


        Activated += (_, _) => RefreshWarning();   // re-check after a visit to Windows' Settings
        RefreshWarning();
    }

    private void RefreshWarning()
    {
        bool show = Settings.WindowsGestureConflicts;
        if (_warning.Visible == show) return;
        _warning.Visible = show;
        PerformLayout();
    }
}

/// <summary>Version, purpose, license and the project page.</summary>
internal sealed class AboutForm : FluidWindow
{
    private static AboutForm? _open;

    public static void ShowSingle()
    {
        if (_open is { IsDisposed: false }) { _open.Activate(); return; }
        _open = new AboutForm();
        _open.Show();
    }

    public static Form CreateForSnapshot() => new AboutForm();

    private AboutForm() : base("Sobre o FluidView", 380)
    {
        Content.Controls.Add(new AppHeader($"Versão {Theme.Version}"));

        var desc = new Label
        {
            Text = "Uma visão de todas as janelas que acompanha os seus dedos. Deslize três dedos para cima devagar e as janelas se organizam junto com o movimento; pare no meio e elas param.",
            Font = Theme.Body(10), ForeColor = Theme.Text, BackColor = Color.Transparent,
            AutoSize = true, MaximumSize = new Size((int)(380 * S), 0), Margin = new Padding(0, 8, 0, 0),
        };
        Content.Controls.Add(desc);

        var lic = new Label
        {
            Text = "Código aberto, licença MIT.", Font = Theme.Body(9.25f), ForeColor = Theme.SubText,
            BackColor = Color.Transparent, AutoSize = true, Margin = new Padding(0, 10, 0, 0),
        };
        Content.Controls.Add(lic);

        var row = new Panel { BackColor = Color.Transparent, Height = (int)(34 * S), Margin = new Padding(0, 20, 0, 0) };
        var gh = new PillButton("Página no GitHub", primary: true);
        gh.Click += (_, _) => Theme.Open(Theme.RepoUrl);
        var close = new PillButton("Fechar", primary: false);
        close.Click += (_, _) => Close();
        row.Controls.Add(gh); row.Controls.Add(close);
        row.Layout += (_, _) => { gh.Location = new Point(0, 0); close.Location = new Point(gh.Right + (int)(8 * S), 0); };
        Content.Controls.Add(row);
    }
}
