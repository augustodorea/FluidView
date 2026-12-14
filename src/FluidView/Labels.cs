using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using static FluidView.Native;

namespace FluidView;

/// <summary>
/// Transparent, click-through layer above the overlay that shows each window's title under its card.
/// The text is drawn once when the view opens; fading it in and out only changes the layer's
/// opacity, which costs the compositor nothing.
/// </summary>
internal sealed class Labels : NativeWindow, IDisposable
{
    private const int WS_POPUP = unchecked((int)0x80000000);
    private const long WS_EX_LAYERED = 0x00080000, WS_EX_TRANSPARENT = 0x00000020;
    private const int ULW_ALPHA = 2;

    [StructLayout(LayoutKind.Sequential)] private struct PT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct SZ { public int W, H; }
    [StructLayout(LayoutKind.Sequential)] private struct BLEND { public byte Op, Flags, Alpha, Format; }

    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref PT dst, ref SZ size, IntPtr hdcSrc, ref PT src, int key, ref BLEND blend, int flags);
    [DllImport("user32.dll", EntryPoint = "UpdateLayeredWindow")] private static extern bool UpdateLayeredAlpha(IntPtr hwnd, IntPtr hdcDst, IntPtr dst, IntPtr size, IntPtr hdcSrc, IntPtr src, int key, ref BLEND blend, int flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);

    private byte _alpha;

    public Labels(IntPtr owner)
    {
        CreateHandle(new CreateParams
        {
            Caption = "FluidView labels",
            Parent = owner,
            Style = WS_POPUP,
            ExStyle = (int)(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE),
            Width = 1, Height = 1,
        });
    }

    /// <summary>
    /// Draw one title centered under <paramref name="card"/> (screen pixels). The layer stays invisible
    /// until <see cref="SetOpacity"/>, so the caller can fade it in.
    /// </summary>
    public void Render(RectD card, string title, float dpiScale)
    {
        title = Shorten(title);
        using var family = PickFamily();
        float em = 15f * dpiScale;                                   // px; semibold display face
        using var font = new Font(family, em, FontStyle.Regular, GraphicsUnit.Pixel);

        // Measure, then cut with an ellipsis to the card width.
        float maxW = (float)Math.Max(60, card.W * 0.92);
        SizeF textSize;
        using (var probe = Graphics.FromHwnd(IntPtr.Zero))
        {
            textSize = probe.MeasureString(title, font, PointF.Empty, StringFormat.GenericTypographic);
            while (textSize.Width > maxW && title.Length > 4)
            {
                int keep = Math.Max(3, (int)(title.Length * maxW / textSize.Width) - 2);
                title = title[..keep].TrimEnd() + "…";
                textSize = probe.MeasureString(title, font, PointF.Empty, StringFormat.GenericTypographic);
            }
        }

        int pad = (int)Math.Ceiling(8 * dpiScale);                  // room for the shadow
        int w = (int)Math.Ceiling(textSize.Width) + 2 * pad, h = (int)Math.Ceiling(textSize.Height) + 2 * pad;
        using var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using var path = new GraphicsPath();
            path.AddString(title, font.FontFamily, (int)font.Style, em, new PointF(pad, pad), StringFormat.GenericTypographic);

            // Soft shadow: a few wide, faint strokes under the text read as a blur.
            for (int i = 4; i >= 1; i--)
            {
                using var pen = new Pen(Color.FromArgb(16 + (4 - i) * 10, 0, 0, 0), i * 2.2f * dpiScale) { LineJoin = LineJoin.Round };
                using var m = new System.Drawing.Drawing2D.Matrix();
                m.Translate(0, 1.2f * dpiScale);
                using var shifted = (GraphicsPath)path.Clone();
                shifted.Transform(m);
                g.DrawPath(pen, shifted);
            }
            using var fill = new SolidBrush(Color.FromArgb(250, 255, 255, 255));
            g.FillPath(fill, path);
        }

        float gap = 14 * dpiScale;
        var area = new Rectangle(
            (int)Math.Round(card.X + card.W / 2 - w / 2.0),
            (int)Math.Round(card.Y + card.H + gap - pad),
            w, h);

        IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen);
        IntPtr hbmp = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(mem, hbmp);
        try
        {
            var dst = new PT { X = area.Left, Y = area.Top };
            var size = new SZ { W = area.Width, H = area.Height };
            var src = new PT();
            var blend = new BLEND { Op = 0, Alpha = 0, Format = 1 };   // AC_SRC_OVER, AC_SRC_ALPHA
            UpdateLayeredWindow(Handle, screen, ref dst, ref size, mem, ref src, 0, ref blend, ULW_ALPHA);
            _alpha = 0;
        }
        finally
        {
            SelectObject(mem, old); DeleteObject(hbmp); DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen);
        }
        SetWindowPos(Handle, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    /// <summary>Fade without redrawing: 0 = hidden, 1 = fully visible.</summary>
    public void SetOpacity(double opacity)
    {
        byte a = (byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255);
        if (a == _alpha) return;
        _alpha = a;
        var blend = new BLEND { Op = 0, Alpha = a, Format = 1 };
        UpdateLayeredAlpha(Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, ref blend, ULW_ALPHA);
    }

    /// <summary>Windows 11's display face in semibold; older systems fall back to Segoe UI Semibold.</summary>
    private static FontFamily PickFamily()
    {
        foreach (var name in new[] { "Segoe UI Variable Display Semib", "Segoe UI Semibold" })
        {
            try { return new FontFamily(name); } catch (ArgumentException) { }
        }
        return new FontFamily("Segoe UI");
    }

    /// <summary>"Página - Google Chrome" → "Página": the app's name adds noise under a window everyone recognizes.</summary>
    private static string Shorten(string title)
    {
        string[] suffixes = [" - Google Chrome", " - Microsoft​ Edge", " - Microsoft Edge", " — Mozilla Firefox", " - Mozilla Firefox", " - Bloco de notas", " - Explorador de Arquivos"];
        foreach (var s in suffixes)
            if (title.EndsWith(s, StringComparison.OrdinalIgnoreCase) && title.Length > s.Length) return title[..^s.Length];
        return title;
    }

    public void Dispose() => DestroyHandle();
}
