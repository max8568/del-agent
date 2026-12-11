using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace ProxyDelete;

internal enum ButtonKind { Normal, Primary, Danger, Close }

/// A button drawn like the prototype's: 6 px corners and a thin border, white; Primary is blue and Danger red,
/// both in bold; Close is the round × at a window's top right. It is still a Button, so Enter, Space,
/// AcceptButton and CancelButton work as usual. BackColor is the color around it, for the corners.
internal sealed class StyledButton : Button
{
    private bool _hover;
    private bool _down;
    private Font? _bold;

    public StyledButton(string text, ButtonKind kind = ButtonKind.Normal)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Text = text;
        Kind = kind;
    }

    public ButtonKind Kind { get; }

    /// Text color of a Normal button.
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Ink { get; init; } = Theme.Text;

    private Font TextFont => Kind is ButtonKind.Primary or ButtonKind.Danger ? _bold ??= new Font(Font, FontStyle.Bold) : Font;

    public override Size GetPreferredSize(Size proposedSize)
    {
        if (Kind == ButtonKind.Close)
            return new Size(LogicalToDeviceUnits(30), LogicalToDeviceUnits(30));
        var text = TextRenderer.MeasureText(Text, TextFont, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        return new Size(text.Width + LogicalToDeviceUnits(2 * 10), Math.Max(LogicalToDeviceUnits(31), text.Height + LogicalToDeviceUnits(10)));
    }

    protected override void OnFontChanged(EventArgs e)
    {
        _bold?.Dispose();
        _bold = null;
        base.OnFontChanged(e);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = _down = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        _down = e.Button == MouseButtons.Left;
        Invalidate();
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        _down = false;
        Invalidate();
        base.OnMouseUp(e);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        _hover = _down = false;   // a disabled button gets no mouse-leave
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.Half;

        bool lit = _hover || _down;
        var (fill, border, ink) = Kind switch
        {
            ButtonKind.Primary => (lit ? Theme.Mix(Theme.Key, Theme.Paper, 0.86f) : Theme.Key, Theme.Key, Color.White),
            ButtonKind.Danger => (lit ? Theme.Mix(Theme.Hot, Color.Black, 0.85f) : Theme.Hot, Theme.Hot, Color.White),
            ButtonKind.Close => (lit ? Theme.Wash : Theme.Panel, Theme.Line, Theme.Soft),
            _ => (lit ? Theme.Wash : Theme.Paper, Theme.Line, lit ? Theme.Text : Ink),
        };
        if (!Enabled)   // drawn at 55 % over what is around it
            (fill, border, ink) = (Theme.Mix(fill, BackColor, 0.55f), Theme.Mix(border, BackColor, 0.55f), Theme.Mix(ink, BackColor, 0.55f));

        var box = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
        float radius = Kind == ButtonKind.Close ? Height / 2f : LogicalToDeviceUnits(6);
        using (var shape = Theme.Rounded(box, radius))
        using (var brush = new SolidBrush(fill))
        using (var pen = new Pen(border, 1))
        {
            g.FillPath(brush, shape);
            g.DrawPath(pen, shape);
        }
        if (Focused && ShowFocusCues)
        {
            bool filled = Kind is ButtonKind.Primary or ButtonKind.Danger;
            float inset = filled ? LogicalToDeviceUnits(3) : 1.5f;
            using var ring = new Pen(filled ? Color.White : Theme.Key, filled ? 1.5f : 2);
            using var outline = Theme.Rounded(RectangleF.Inflate(box, -inset + 0.5f, -inset + 0.5f), Math.Max(1, radius - inset));
            g.DrawPath(ring, outline);
        }

        if (Kind == ButtonKind.Close)
        {
            float half = LogicalToDeviceUnits(5);
            float cx = Width / 2f, cy = Height / 2f;
            using var pen = new Pen(ink, LogicalToDeviceUnits(15) / 10f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(pen, cx - half, cy - half, cx + half, cy + half);
            g.DrawLine(pen, cx + half, cy - half, cx - half, cy + half);
            return;
        }
        TextRenderer.DrawText(g, Text, TextFont, ClientRectangle, ink,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _bold?.Dispose();
        base.Dispose(disposing);
    }
}
