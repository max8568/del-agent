using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace ProxyDelete;

/// Colors and shapes of every window, from docs/popup-ui-prototype.html design 01.
internal static class Theme
{
    public static readonly Color Paper = Color.White;
    public static readonly Color Panel = Color.FromArgb(0xF8, 0xFA, 0xFC);   // the bottom band, the table header
    public static readonly Color Line = Color.FromArgb(0xE2, 0xE8, 0xF0);
    public static readonly Color Text = Color.FromArgb(0x17, 0x22, 0x34);
    public static readonly Color Soft = Color.FromArgb(0x4A, 0x5A, 0x70);
    public static readonly Color Key = Color.FromArgb(0x24, 0x56, 0xC4);     // the main button, check boxes
    public static readonly Color Hot = Color.FromArgb(0xA1, 0x25, 0x25);     // a button that ends a program
    public static readonly Color Warn = Color.FromArgb(0x80, 0x50, 0x10);
    public static readonly Color Wash = Color.FromArgb(0xEA, 0xF0, 0xFC);    // hover
    public static readonly Color CheckedRow = Mix(Wash, Paper, 0.6f);

    /// <paramref name="a"/> weighted by <paramref name="t"/>, <paramref name="b"/> by the rest.
    public static Color Mix(Color a, Color b, float t) => Color.FromArgb(
        (int)Math.Round(a.R * t + b.R * (1 - t)),
        (int)Math.Round(a.G * t + b.G * (1 - t)),
        (int)Math.Round(a.B * t + b.B * (1 - t)));

    /// A rectangle with round corners; a radius of half the height or more makes a pill or circle.
    public static GraphicsPath Rounded(RectangleF r, float radius)
    {
        float d = 2 * Math.Min(radius, Math.Min(r.Width, r.Height) / 2);
        var path = new GraphicsPath();
        if (d <= 0)
        {
            path.AddRectangle(r);
            return path;
        }
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// Clears what lies outside a rounded box to <paramref name="outside"/> and draws its thin border, over
    /// whatever the control painted. Used by the table and the list, which paint square.
    public static void RoundFrame(Graphics g, Rectangle bounds, float radius, Color outside)
    {
        var box = new RectangleF(bounds.X + 0.5f, bounds.Y + 0.5f, bounds.Width - 1, bounds.Height - 1);
        using var shape = Rounded(box, radius);
        using (var corners = new Region(bounds))
        using (var fill = new SolidBrush(outside))
        {
            corners.Exclude(shape);
            g.FillRegion(fill, corners);
        }
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(Line, 1);
        g.DrawPath(pen, shape);
        g.SmoothingMode = smoothing;
    }

    /// The app's trash can (Assets/icon.svg) in a square of <paramref name="r"/>.
    public static void DrawAppGlyph(Graphics g, RectangleF r, Color color, float stroke)
    {
        float s = r.Width / 32f;
        PointF P(float x, float y) => new(r.X + x * s, r.Y + y * s);
        using var pen = new Pen(color, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLine(pen, P(4, 9), P(28, 9));
        g.DrawLines(pen, [P(13, 9), P(13, 5), P(19, 5), P(19, 9)]);
        using var body = new GraphicsPath();
        body.AddLine(P(7, 9), P(7, 24));
        body.AddArc(r.X + 7 * s, r.Y + 21 * s, 6 * s, 6 * s, 180, -90);
        body.AddLine(P(10, 27), P(22, 27));
        body.AddArc(r.X + 19 * s, r.Y + 21 * s, 6 * s, 6 * s, 90, -90);
        body.AddLine(P(25, 24), P(25, 9));
        g.DrawPath(pen, body);
        g.DrawLine(pen, P(13, 14), P(13, 22));
        g.DrawLine(pen, P(19, 14), P(19, 22));
    }

    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWCP_ROUND = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// Windows 11 rounds the corners and draws a thin border; earlier versions ignore both.
    public static void RoundWindow(IntPtr hwnd)
    {
        int corners = DWMWCP_ROUND;
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corners, sizeof(int));
        int border = ColorTranslator.ToWin32(Line);
        DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref border, sizeof(int));
    }
}

/// The fonts of one control, sized from its Font (13 px at 100 %), so they follow it to other display scales.
internal sealed class FontSet : IDisposable
{
    public FontSet(Font baseFont)
    {
        Font Make(string family, float px, FontStyle style = FontStyle.Regular)
            => new(family, baseFont.Size * px / 13f, style, baseFont.Unit);
        string ui = baseFont.FontFamily.Name;
        Bold = Make(ui, 13, FontStyle.Bold);
        Title = Make(ui, 15, FontStyle.Bold);
        Heading = Make(ui, 18, FontStyle.Bold);
        Summary = Make(ui, 21, FontStyle.Bold);
        Small = Make(ui, 12);
        SmallBold = Make(ui, 12, FontStyle.Bold);
        Mono = Make("Consolas", 11);
        MonoBold = Make("Consolas", 11, FontStyle.Bold);
    }

    public Font Bold { get; }
    public Font Title { get; }
    public Font Heading { get; }
    public Font Summary { get; }
    public Font Small { get; }
    public Font SmallBold { get; }
    public Font Mono { get; }
    public Font MonoBold { get; }

    public void Dispose()
    {
        foreach (var f in new[] { Bold, Title, Heading, Summary, Small, SmallBold, Mono, MonoBold })
            f.Dispose();
    }
}
