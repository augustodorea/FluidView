using System.Diagnostics;

namespace FluidView;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var args = Environment.GetCommandLineArgs();
        if (args.Contains("--snapshot"))
        {
            // Development aid: save pictures of the Settings and About windows, then quit.
            ApplicationConfiguration.Initialize();
            string dir = args.SkipWhile(a => a != "--snapshot").Skip(1).FirstOrDefault() ?? Path.GetTempPath();
            using (var ov = new Overlay())
            using (var strip = ov.SnapshotSpaces())
                strip.Save(Path.Combine(dir, "fluidview-spaces.png"));
            var snapMenu = BuildMenu(() => { });
            snapMenu.Popup(new Point(Screen.PrimaryScreen!.WorkingArea.Right - 200, Screen.PrimaryScreen.WorkingArea.Bottom));
            foreach (var (name, form) in new (string, Form)[] { ("menu", snapMenu), ("settings", SettingsForm.CreateForSnapshot()), ("about", AboutForm.CreateForSnapshot()) })
            {
                form.Show();
                var until = DateTime.Now.AddMilliseconds(500);       // let the springs settle
                while (DateTime.Now < until) { Application.DoEvents(); Thread.Sleep(8); }
                using var bmp = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(bmp, new Rectangle(Point.Empty, form.Size));
                bmp.Save(Path.Combine(dir, $"fluidview-{name}.png"));
                File.AppendAllText(Path.Combine(dir, "fluidview-bounds.txt"), $"{name}: {form.Bounds} tela {Screen.FromControl(form).WorkingArea}\n");
                form.Close();
            }
            return;
        }

        using var single = new Mutex(true, "FluidView.SingleInstance", out bool first);
        if (!first) return;

        ApplicationConfiguration.Initialize();
        // Log in %LOCALAPPDATA%\FluidView: the exe may sit in a folder the user cannot write to.
        string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FluidView");
        try { Directory.CreateDirectory(logDir); } catch { }
        var log = new Log(Path.Combine(logDir, "FluidView.log"));
        log.Write("FluidView iniciado");

        var overlay = new Overlay { Log = log.Write };
        _ = overlay.Handle;                       // create the window now, keep it hidden

        var touchpad = new Touchpad(log.Write);
        var gesture = new Gesture(overlay);
        touchpad.FrameReady += gesture.OnFrame;

        using var input = new InputWindow(touchpad);
        if (!touchpad.Register(input.Handle))
        {
            MessageBox.Show("Não foi possível ler o touchpad. O FluidView precisa de um touchpad de precisão.", "FluidView", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        using var tray = new NotifyIcon
        {
            Icon = LoadTrayIcon(),
            Text = "FluidView: deslize 3 dedos para cima",
            Visible = true,
        };
        void OpenAnimated() { overlay.Track(0); overlay.Settle(1, 0); }
        var menu = BuildMenu(OpenAnimated);
        tray.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) OpenAnimated();
            else if (e.Button == MouseButtons.Right) menu.Popup(Cursor.Position);
        };

        // First thing people hit after downloading: Windows' own 3-finger swipe still takes the gesture.
        if (Settings.WindowsGestureConflicts)
        {
            tray.BalloonTipClicked += (_, _) => SettingsForm.ShowSingle();
            tray.ShowBalloonTip(8000, "Falta um ajuste para o FluidView",
                "O gesto de 3 dedos do Windows está ligado e disputa o mesmo movimento. Clique aqui para resolver.", ToolTipIcon.Info);
        }

        if (Environment.GetCommandLineArgs().Contains("--settings")) SettingsForm.ShowSingle();

        if (Environment.GetCommandLineArgs().Contains("--demo"))
        {
            // Opens the view after 2 s, keeps it 60 s, closes it: for checking the animation without the touchpad.
            var t = new System.Windows.Forms.Timer { Interval = 2000 };
            int step = 0;
            t.Tick += (_, _) =>
            {
                if (step == 0) { OpenAnimated(); t.Interval = 60000; }
                else { overlay.Settle(0, 0); t.Stop(); }
                step++;
            };
            t.Start();
        }

        Application.Run();
        log.Write("FluidView encerrado");
    }

    /// <summary>The app icon at the tray's size (16 px at 100 %, 20 px at 125 %...), not a scaled-down 32 px.</summary>
    private static TrayMenu BuildMenu(Action openView)
    {
        var menu = new TrayMenu();
        menu.Add(Glyph.TaskView, "Abrir visão das janelas", openView);
        menu.Add(Glyph.Settings, "Configurações", SettingsForm.ShowSingle);
        menu.Add(Glyph.Info, "Sobre o FluidView", AboutForm.ShowSingle);
        menu.Add(Glyph.Power, "Sair", Application.Exit, separated: true);
        return menu;
    }

    private static Icon LoadTrayIcon()
    {
        using var stream = typeof(Program).Assembly.GetManifestResourceStream("FluidView.ico");
        return stream != null ? new Icon(stream, SystemInformation.SmallIconSize) : SystemIcons.Application;
    }
}

/// <summary>Hidden window that receives the touchpad's raw input, also in the background.</summary>
internal sealed class InputWindow : NativeWindow, IDisposable
{
    private readonly Touchpad _touchpad;
    public InputWindow(Touchpad touchpad) { _touchpad = touchpad; CreateHandle(new CreateParams { Caption = "FluidView input" }); }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_INPUT) _touchpad.Process(m.LParam);
        base.WndProc(ref m);
    }
    public void Dispose() => DestroyHandle();
}

/// <summary>
/// Three fingers up opens the view, following the fingers; three fingers down closes it.
/// On lift, the view finishes in the direction the fingers were going.
/// </summary>
internal sealed class Gesture
{
    private static double Travel => Settings.Current.Travel;   // fraction of the pad height for a full open
    private const double StartThreshold = 0.025;

    private readonly Overlay _overlay;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Queue<(double T, double P)> _samples = new();

    private bool _touching, _engaged, _ignored;
    private double _startX, _startY, _startProgress, _progress;

    public Gesture(Overlay overlay) => _overlay = overlay;

    public void OnFrame(TouchFrame f)
    {
        if (f.Fingers == 3)
        {
            if (!_touching)
            {
                _touching = true; _engaged = false; _ignored = false;
                _startX = f.X; _startY = f.Y;
                return;
            }
            if (_ignored) return;
            if (!_engaged)
            {
                double dx = f.X - _startX, dy = _startY - f.Y;
                if (Math.Abs(dy) > StartThreshold && Math.Abs(dy) > Math.Abs(dx) * 1.2)
                {
                    _engaged = true;
                    _startY = f.Y;
                    _startProgress = _overlay.Active ? _overlay.Progress : 0;
                    // Swiping down while the view is closed: nothing to do.
                    if (!_overlay.Active && dy < 0) { _ignored = true; return; }
                    _samples.Clear();
                }
                else if (Math.Abs(f.X - _startX) > 0.06) { _ignored = true; return; }   // sideways swipe: not ours
                else return;
            }

            double p = _startProgress + (_startY - f.Y) / Travel;
            _progress = Math.Clamp(p, 0, 1.35);
            _overlay.Track(_progress);
            double now = _clock.Elapsed.TotalSeconds;
            _samples.Enqueue((now, _progress));
            while (_samples.Count > 0 && now - _samples.Peek().T > 0.1) _samples.Dequeue();
            return;
        }

        // Fewer or more than three fingers: the gesture ends.
        if (_engaged)
        {
            double v = 0;
            if (_samples.Count >= 2)
            {
                var a = _samples.Peek(); var b = _samples.Last();
                if (b.T - a.T > 0.005) v = (b.P - a.P) / (b.T - a.T);
            }
            double projected = _progress + v * 0.15;
            _overlay.Settle(projected >= 0.5 ? 1 : 0, v);
        }
        _touching = false; _engaged = false; _ignored = false;
    }
}

internal sealed class Log
{
    private readonly string _path;
    public Log(string path) { _path = path; try { File.WriteAllText(_path, ""); } catch { } }
    public void Write(string line)
    {
        try { File.AppendAllText(_path, $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}"); } catch { }
    }
}
