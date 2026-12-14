using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using static FluidView.Native;

namespace FluidView;

/// <summary>
/// Windows' virtual desktops: which exist, which is current, their names and wallpapers, which
/// window lives on which, and switching or adding one.
/// Reads only documented sources (the shell's registry state and IVirtualDesktopManager); switches
/// with the same shortcuts a person would press, so it keeps working across Windows builds.
/// </summary>
internal static class VirtualDesktops
{
    private const string RegKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops";

    [ComImport, Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVirtualDesktopManager
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr hwnd, out int onCurrent);
        [PreserveSig] int GetWindowDesktopId(IntPtr hwnd, out Guid desktop);
        [PreserveSig] int MoveWindowToDesktop(IntPtr hwnd, ref Guid desktop);
    }

    [ComImport, Guid("aa509086-5ca9-4c25-8f95-589d3c07b48a")]
    private class VirtualDesktopManagerClass { }

    private static IVirtualDesktopManager? _manager;
    private static IVirtualDesktopManager? Manager
    {
        get
        {
            if (_manager == null) { try { _manager = (IVirtualDesktopManager)new VirtualDesktopManagerClass(); } catch { } }
            return _manager;
        }
    }

    public static List<Guid> All()
    {
        var list = new List<Guid>();
        using var k = Registry.CurrentUser.OpenSubKey(RegKey);
        if (k?.GetValue("VirtualDesktopIDs") is byte[] ids)
            for (int i = 0; i + 16 <= ids.Length; i += 16) list.Add(new Guid(ids.AsSpan(i, 16)));
        return list;
    }

    public static Guid Current()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RegKey);
        return k?.GetValue("CurrentVirtualDesktop") is byte[] b && b.Length >= 16 ? new Guid(b.AsSpan(0, 16)) : Guid.Empty;
    }

    public static string Name(Guid id, int index)
    {
        using var k = Registry.CurrentUser.OpenSubKey($@"{RegKey}\Desktops\{id:B}");
        return k?.GetValue("Name") is string n && n.Length > 0 ? n : $"Área de Trabalho {index + 1}";
    }

    /// <summary>Wallpaper of one desktop (Windows 11 allows one per desktop), else the global one.</summary>
    public static string? Wallpaper(Guid id)
    {
        using (var k = Registry.CurrentUser.OpenSubKey($@"{RegKey}\Desktops\{id:B}"))
            if (k?.GetValue("Wallpaper") is string w && File.Exists(w)) return w;
        var sb = new StringBuilder(520);
        return SystemParametersInfo(0x0073, (uint)sb.Capacity, sb, 0) && File.Exists(sb.ToString()) ? sb.ToString() : null;   // SPI_GETDESKWALLPAPER
    }

    public static Guid DesktopOf(IntPtr hwnd) =>
        Manager != null && Manager.GetWindowDesktopId(hwnd, out var g) == 0 ? g : Guid.Empty;

    /// <summary>Move <paramref name="steps"/> desktops to the right (negative: left), as Ctrl+Win+arrows do.</summary>
    public static void Switch(int steps)
    {
        if (steps == 0) return;
        ushort arrow = (ushort)(steps > 0 ? 0x27 : 0x25);
        var keys = new List<INPUT> { Key(0xA2, false), Key(0x5B, false) };
        for (int i = 0; i < Math.Abs(steps); i++) { keys.Add(Key(arrow, false, true)); keys.Add(Key(arrow, true, true)); }
        keys.Add(Key(0x5B, true)); keys.Add(Key(0xA2, true));
        SendInput((uint)keys.Count, keys.ToArray(), Marshal.SizeOf<INPUT>());
    }

    /// <summary>Add a desktop and go to it (Ctrl+Win+D).</summary>
    public static void Add()
    {
        var keys = new[] { Key(0xA2, false), Key(0x5B, false), Key(0x44, false), Key(0x44, true), Key(0x5B, true), Key(0xA2, true) };
        SendInput((uint)keys.Length, keys, Marshal.SizeOf<INPUT>());
    }

    // ------------------------------------------------------------------ native

    [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort Vk, Scan; public uint Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int Dx, Dy; public uint Data, Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Explicit)] private struct InputUnion { [FieldOffset(0)] public MOUSEINPUT Mouse; [FieldOffset(0)] public KEYBDINPUT Keyboard; }
    [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint Type; public InputUnion U; }

    [DllImport("user32.dll")] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SystemParametersInfo(uint action, uint param, StringBuilder value, uint winIni);

    private static INPUT Key(ushort vk, bool up, bool extended = false) => new()
    {
        Type = 1,
        U = new InputUnion { Keyboard = new KEYBDINPUT { Vk = vk, Flags = (up ? 2u : 0u) | (extended ? 1u : 0u) } },
    };
}

/// <summary>
/// Strip of desktops across the top of the view, like Mission Control's Spaces bar: each desktop as a
/// small picture (its wallpaper and where its windows are), the current one outlined, and a "+".
/// A layered window above the overlay; it slides down with the gesture.
/// </summary>
internal sealed class SpacesBar : NativeWindow, IDisposable
{
    public sealed record Desktop(Guid Id, string Name, string? Wallpaper, List<(RectangleF Frame, Bitmap? Icon)> Windows, bool Current);

    private const int WS_POPUP = unchecked((int)0x80000000);
    private const long WS_EX_LAYERED = 0x00080000;
    private const int WM_MOUSEMOVE = 0x0200, WM_LBUTTONUP = 0x0202, WM_MOUSELEAVE = 0x02A3, WM_SETCURSOR = 0x0020;

    [StructLayout(LayoutKind.Sequential)] private struct PT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct SZ { public int W, H; }
    [StructLayout(LayoutKind.Sequential)] private struct BLEND { public byte Op, Flags, Alpha, Format; }
    [StructLayout(LayoutKind.Sequential)] private struct TRACKMOUSEEVENT { public int Size; public uint Flags; public IntPtr Hwnd; public uint Hover; }

    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref PT dst, ref SZ size, IntPtr hdcSrc, ref PT src, int key, ref BLEND blend, int flags);
    [DllImport("user32.dll", EntryPoint = "UpdateLayeredWindow")] private static extern bool UpdateLayeredMove(IntPtr hwnd, IntPtr hdcDst, ref PT dst, IntPtr size, IntPtr hdcSrc, IntPtr src, int key, ref BLEND blend, int flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("user32.dll")] private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT e);
    [DllImport("user32.dll")] private static extern IntPtr SetCursor(IntPtr cursor);

    public event Action<int>? DesktopClicked;   // index into the list
    public event Action? AddClicked;

    private List<Desktop> _desktops = new();
    private readonly Dictionary<string, Bitmap> _wallpapers = new();
    private Rectangle _area;
    private float _s = 1;
    private int _hot = -2;                        // -2 none, -1 the "+" tile, else desktop index
    private double[] _hover = Array.Empty<double>();
    private Func<double, bool>? _hoverStep;
    private int _y;                               // current top (screen pixels)
    private byte _alpha;
    private bool _tracking;

    public int Height { get; private set; }

    public SpacesBar(IntPtr owner)
    {
        CreateHandle(new CreateParams
        {
            Caption = "FluidView desktops", Parent = owner, Style = WS_POPUP,
            ExStyle = (int)(WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE), Width = 1, Height = 1,
        });
    }

    /// <summary>Space the bar takes at the top of the screen, so the window grid can start below it.</summary>
    public static int ReservedHeight(Rectangle area, float s) => (int)(TileSize(area, s).Height + 52 * s);

    private static SizeF TileSize(Rectangle area, float s)
    {
        float w = Math.Clamp(area.Width * 0.095f, 120 * s, 220 * s);
        return new SizeF(w, w * area.Height / Math.Max(1f, area.Width));
    }

    public void Load(List<Desktop> desktops, Rectangle area, float s)
    {
        _desktops = desktops; _area = area; _s = s;
        _hover = new double[desktops.Count + 1];
        _hot = -2;
        Height = ReservedHeight(area, s);
        Render();
    }

    // ------------------------------------------------------------------ geometry

    private RectangleF TileRect(int i)    // i = desktop index, or _desktops.Count for the "+" tile
    {
        var size = TileSize(_area, _s);
        float gap = 22 * _s, plusW = size.Width * 0.42f;
        float total = _desktops.Count * size.Width + _desktops.Count * gap + plusW;
        float x0 = (_area.Width - total) / 2, y = 14 * _s;
        if (i < _desktops.Count) return new RectangleF(x0 + i * (size.Width + gap), y, size.Width, size.Height);
        return new RectangleF(x0 + _desktops.Count * (size.Width + gap), y, plusW, size.Height);
    }

    private int HitTest(int x, int y)
    {
        for (int i = 0; i <= _desktops.Count; i++)
        {
            var r = TileRect(i); r.Inflate(6 * _s, 6 * _s);
            if (r.Contains(x, y)) return i == _desktops.Count ? -1 : i;
        }
        return -2;
    }

    // ------------------------------------------------------------------ drawing

    private Bitmap? WallpaperFor(Desktop d, Size size)
    {
        if (d.Wallpaper == null) return null;
        string key = d.Wallpaper + "|" + size.Width;
        if (_wallpapers.TryGetValue(key, out var bmp)) return bmp;
        try
        {
            using var src = Image.FromFile(d.Wallpaper);
            bmp = new Bitmap(size.Width, size.Height);
            using var g = Graphics.FromImage(bmp);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            // Fill (crop to the screen's shape), as Windows shows it by default.
            float k = Math.Max((float)size.Width / src.Width, (float)size.Height / src.Height);
            float w = src.Width * k, h = src.Height * k;
            g.DrawImage(src, (size.Width - w) / 2, (size.Height - h) / 2, w, h);
            _wallpapers[key] = bmp;
            return bmp;
        }
        catch { return null; }
    }

    /// <summary>The strip as a picture (also used by the development snapshot).</summary>
    public Bitmap Picture()
    {
        var bmp = new Bitmap(_area.Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var nameFont = Theme.Body(9f * _s);
        for (int i = 0; i <= _desktops.Count; i++) DrawTile(g, i, nameFont);
        return bmp;
    }

    private void Render()
    {
        int w = _area.Width, h = Height;
        using var bmp = Picture();

        IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen);
        IntPtr hbmp = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(mem, hbmp);
        try
        {
            var dst = new PT { X = _area.Left, Y = _y };
            var size = new SZ { W = w, H = h };
            var src = new PT();
            var blend = new BLEND { Alpha = _alpha, Format = 1 };
            UpdateLayeredWindow(Handle, screen, ref dst, ref size, mem, ref src, 0, ref blend, 2);
        }
        finally { SelectObject(mem, old); DeleteObject(hbmp); DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen); }
        SetWindowPos(Handle, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    private void DrawTile(Graphics g, int i, Font nameFont)
    {
        bool plus = i == _desktops.Count;
        double hv = _hover[i];
        var r = TileRect(i);
        float grow = (float)(hv * 0.06);
        r.Inflate(r.Width * grow / 2, r.Height * grow / 2);
        float radius = 8 * _s;

        using var path = Theme.Round(r, radius);
        // Shadow under every tile.
        for (int k = 3; k >= 1; k--)
        {
            using var sp = Theme.Round(new RectangleF(r.X - k, r.Y - k + 3 * _s, r.Width + 2 * k, r.Height + 2 * k), radius + k);
            using var sb = new SolidBrush(Color.FromArgb(18, 0, 0, 0));
            g.FillPath(sb, sp);
        }

        if (plus)
        {
            using var fill = new SolidBrush(Color.FromArgb((int)(60 + 50 * hv), 255, 255, 255));
            g.FillPath(fill, path);
            using var pen = new Pen(Color.FromArgb((int)(120 + 90 * hv), 255, 255, 255), 1.2f * _s) { DashStyle = DashStyle.Dash };
            g.DrawPath(pen, path);
            float c = 9 * _s, cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
            using var cross = new Pen(Color.FromArgb(235, 255, 255, 255), 2f * _s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(cross, cx - c, cy, cx + c, cy);
            g.DrawLine(cross, cx, cy - c, cx, cy + c);
            return;
        }

        var d = _desktops[i];
        var state = g.Save();
        g.SetClip(path);
        var wall = WallpaperFor(d, new Size((int)TileRect(i).Width, (int)TileRect(i).Height));
        if (wall != null) g.DrawImage(wall, r);
        else { using var bg = Theme.AccentBrush(r); g.FillRectangle(bg, r); }

        // The desktop's windows, where they are on screen, as small light cards with the app's icon.
        float sx = r.Width / _area.Width, sy = r.Height / _area.Height;
        foreach (var (frame, icon) in d.Windows)
        {
            var wr = new RectangleF(r.X + frame.X * sx, r.Y + frame.Y * sy, frame.Width * sx, frame.Height * sy);
            if (wr.Width < 3 || wr.Height < 3) continue;
            using var wp = Theme.Round(wr, 2.5f * _s);
            using var wf = new SolidBrush(Color.FromArgb(232, 248, 249, 252));
            g.FillPath(wf, wp);
            using var wb = new Pen(Color.FromArgb(60, 0, 0, 0), 1);
            g.DrawPath(wb, wp);
            if (icon != null)
            {
                float isz = Math.Min(Math.Min(wr.Width, wr.Height) * 0.5f, 20 * _s);
                if (isz >= 8) g.DrawImage(icon, wr.X + (wr.Width - isz) / 2, wr.Y + (wr.Height - isz) / 2, isz, isz);
            }
        }
        g.Restore(state);

        // Current desktop: gradient outline. Hover: soft white outline.
        if (d.Current)
        {
            var ring = r; ring.Inflate(3 * _s, 3 * _s);
            using var rp = Theme.Round(ring, radius + 3 * _s);
            using var rb = Theme.AccentBrush(ring);
            using var pen = new Pen(rb, 2.6f * _s);
            g.DrawPath(pen, rp);
        }
        else if (hv > 0.01)
        {
            var ring = r; ring.Inflate(2 * _s, 2 * _s);
            using var rp = Theme.Round(ring, radius + 2 * _s);
            using var pen = new Pen(Color.FromArgb((int)(200 * hv), 255, 255, 255), 2f * _s);
            g.DrawPath(pen, rp);
        }

        // Name under the tile.
        var nameRect = new RectangleF(r.X - 10 * _s, TileRect(i).Bottom + 9 * _s, r.Width + 20 * _s, 20 * _s);
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        using var shadow = new SolidBrush(Color.FromArgb(120, 0, 0, 0));
        var sr = nameRect; sr.Offset(0, 1 * _s);
        g.DrawString(d.Name, nameFont, shadow, sr, fmt);
        using var text = new SolidBrush(Color.FromArgb(d.Current ? 255 : 225, 255, 255, 255));
        g.DrawString(d.Name, nameFont, text, nameRect, fmt);
    }

    // ------------------------------------------------------------------ motion

    /// <summary>Follow the view: 0 = hidden above the screen, 1 = in place.</summary>
    public void Place(double t)
    {
        t = Math.Clamp(t, 0, 1);
        int y = _area.Top - (int)Math.Round(Height * 0.6 * (1 - t));
        byte a = (byte)Math.Round(255 * t * t);
        if (y == _y && a == _alpha) return;
        _y = y; _alpha = a;
        var dst = new PT { X = _area.Left, Y = y };
        var blend = new BLEND { Alpha = a, Format = 1 };
        UpdateLayeredMove(Handle, IntPtr.Zero, ref dst, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, ref blend, 2);
    }

    public void Hide()
    {
        _alpha = 0; _hot = -2;
        SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_HIDEWINDOW);
    }

    public void ClearHover() => SetHot(-2);

    private void SetHot(int hot)
    {
        if (hot == _hot) return;
        _hot = hot;
        _hoverStep ??= dt =>
        {
            bool moving = false;
            for (int i = 0; i < _hover.Length; i++)
            {
                double target = (i == _desktops.Count ? -1 : i) == _hot ? 1 : 0;
                double next = _hover[i] + Math.Sign(target - _hover[i]) * dt / 0.14;   // 140 ms ease in and out
                next = target > _hover[i] ? Math.Min(target, next) : Math.Max(target, next);
                if (next != _hover[i]) { _hover[i] = next; moving = true; }
            }
            if (moving && _alpha > 0) Render();
            return moving;
        };
        Animator.Run(_hoverStep);
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_MOUSEMOVE:
            {
                if (!_tracking)
                {
                    var tme = new TRACKMOUSEEVENT { Size = Marshal.SizeOf<TRACKMOUSEEVENT>(), Flags = 2, Hwnd = Handle };   // TME_LEAVE
                    _tracking = TrackMouseEvent(ref tme);
                }
                int x = (short)(m.LParam.ToInt64() & 0xFFFF), y = (short)((m.LParam.ToInt64() >> 16) & 0xFFFF);
                SetHot(HitTest(x, y));
                break;
            }
            case WM_MOUSELEAVE:
                _tracking = false;
                SetHot(-2);
                break;
            case WM_SETCURSOR:
                SetCursor((_hot != -2 ? Cursors.Hand : Cursors.Default).Handle);
                m.Result = (IntPtr)1;
                return;
            case WM_LBUTTONUP:
            {
                int x = (short)(m.LParam.ToInt64() & 0xFFFF), y = (short)((m.LParam.ToInt64() >> 16) & 0xFFFF);
                int hit = HitTest(x, y);
                if (hit == -1) AddClicked?.Invoke();
                else if (hit >= 0) DesktopClicked?.Invoke(hit);
                break;
            }
        }
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        foreach (var b in _wallpapers.Values) b.Dispose();
        _wallpapers.Clear();
        DestroyHandle();
    }
}
