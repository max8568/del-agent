namespace ProxyDelete;

/// What every window of ProxyDelete shares (docs/popup-ui-prototype.html design 01): no title bar; the app
/// icon and the window's Text at the top left; a round × at the top right; Windows 11 round corners and a thin
/// border; a light gray band along the bottom, from BandTop down, for the buttons. Dragged by its top.
internal abstract class StyledWindow : Form
{
    protected const int Pad = 20;          // left and right margin of everything
    protected const int HeadTop = 13;
    protected const int HeadHeight = 30;   // the × is this tall
    protected const int Gap = 12;          // between the parts of a window
    protected const int BandHeight = 53;

    private const int WM_NCHITTEST = 0x84;
    private const int HTCLIENT = 1, HTCAPTION = 2;
    private const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;
    private const int CS_DROPSHADOW = 0x00020000;

    private readonly bool _resizable;
    private readonly Font _baseFont;
    private readonly Icon? _icon;
    private FontSet? _fonts;

    protected StyledWindow(bool resizable)
    {
        _resizable = resizable;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.None;
        MaximizeBox = false;
        BackColor = Theme.Paper;
        ForeColor = Theme.Text;
        using (var system = SystemFonts.MessageBoxFont)   // a new Font on every call
            _baseFont = new Font((system ?? Font).FontFamily, 9.75f);   // 13 px at 100 %
        Font = _baseFont;
        DoubleBuffered = true;
        ResizeRedraw = true;
        _icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);   // the title bar is gone; the taskbar still shows it
        if (_icon is not null) Icon = _icon;
        CloseButton.Click += (_, _) => Close();
        Controls.Add(CloseButton);
    }

    /// Made before the Form constructor runs: setting AutoScaleDimensions there already lays the window out.
    protected StyledButton CloseButton { get; } = new("", ButtonKind.Close) { BackColor = Theme.Paper, TabStop = false, AccessibleName = "關閉" };

    protected FontSet Fonts => _fonts ??= new FontSet(Font);

    /// Where the gray band starts, in pixels; 0 for none.
    protected int BandTop { get; set; }

    /// Logical (100 %) pixels to this window's pixels.
    protected int Px(int logical) => LogicalToDeviceUnits(logical);

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ClassStyle |= CS_DROPSHADOW;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.RoundWindow(Handle);
    }

    protected override void OnFontChanged(EventArgs e)
    {
        _fonts?.Dispose();
        _fonts = null;
        base.OnFontChanged(e);
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        Invalidate();
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        CloseButton.Bounds = new Rectangle(ClientSize.Width - Px(Pad + HeadHeight), Px(HeadTop), Px(HeadHeight), Px(HeadHeight));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

        // The icon in a light blue tile, then the window's name.
        float tile = Px(27);
        var tileBox = new RectangleF(Px(Pad), Px(HeadTop) + (Px(HeadHeight) - tile) / 2, tile, tile);
        using (var shape = Theme.Rounded(tileBox, Px(8)))
        using (var wash = new SolidBrush(Theme.Wash))
            g.FillPath(wash, shape);
        float glyph = Px(17);
        Theme.DrawAppGlyph(g, new RectangleF(tileBox.X + (tile - glyph) / 2, tileBox.Y + (tile - glyph) / 2, glyph, glyph), Theme.Key, Px(15) / 10f);
        int textLeft = (int)tileBox.Right + Px(8);
        TextRenderer.DrawText(g, Text, Fonts.Title,
            new Rectangle(textLeft, Px(HeadTop), CloseButton.Left - Px(8) - textLeft, Px(HeadHeight)), Theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        if (BandTop > 0)
        {
            using var panel = new SolidBrush(Theme.Panel);
            g.FillRectangle(panel, 0, BandTop, ClientSize.Width, ClientSize.Height - BandTop);
            using var line = new Pen(Theme.Line, 1);
            g.DrawLine(line, 0, BandTop, ClientSize.Width, BandTop);
        }
        // Windows 11 draws its own border over this; Windows 10 shows only this one.
        using (var edge = new Pen(Theme.Line, 1))
            g.DrawRectangle(edge, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
    }

    /// The top drags the window; a resizable one is resized from its edges.
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != WM_NCHITTEST || m.Result != HTCLIENT)
            return;
        long lParam = m.LParam;
        var p = PointToClient(new Point((short)(lParam & 0xFFFF), (short)((lParam >> 16) & 0xFFFF)));
        if (_resizable)
        {
            int grip = Px(6);
            bool left = p.X < grip, right = p.X >= ClientSize.Width - grip;
            bool top = p.Y < grip, bottom = p.Y >= ClientSize.Height - grip;
            int edge = (top, bottom, left, right) switch
            {
                (true, _, true, _) => HTTOPLEFT,
                (true, _, _, true) => HTTOPRIGHT,
                (_, true, true, _) => HTBOTTOMLEFT,
                (_, true, _, true) => HTBOTTOMRIGHT,
                (true, _, _, _) => HTTOP,
                (_, true, _, _) => HTBOTTOM,
                (_, _, true, _) => HTLEFT,
                (_, _, _, true) => HTRIGHT,
                _ => 0,
            };
            if (edge != 0)
            {
                m.Result = edge;
                return;
            }
        }
        if (p.Y < Px(HeadTop + HeadHeight + 10))
            m.Result = HTCAPTION;
    }

    /// The window does not dispose a font or icon it was given; these were made here.
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        _fonts?.Dispose();
        _baseFont.Dispose();
        _icon?.Dispose();
    }
}
