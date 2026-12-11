using System.Drawing.Drawing2D;

namespace ProxyDelete;

internal enum MessageSign { Warning, Error, Done }

/// A question or a notice in the windows' look, in place of MessageBox: a round sign, a heading, the text, and
/// the buttons at the right of the gray band. 390 wide at 100 %, as tall as its text; text too long for the
/// screen scrolls in a read-only box.
internal sealed class MessageWindow : StyledWindow
{
    private const int WindowWidth = 390;
    private const int SignSize = 30;

    private readonly MessageSign _sign;
    private readonly StyledButton[] _buttons;
    private readonly TextLabel _heading = new(18, FontStyle.Bold) { ForeColor = Theme.Text };
    private readonly TextLabel _message = new() { ForeColor = Theme.Soft };
    private TextBox? _longMessage;   // instead of _message when the text is taller than the screen allows
    private Rectangle _signBox;
    private bool _placed;            // shown where it is; until then, it will open over its owner or the cursor
    private Screen? _screen;

    private MessageWindow(string heading, string message, MessageSign sign, StyledButton[] buttons) : base(resizable: false)
    {
        _sign = sign;
        _buttons = buttons;
        Text = "代理刪除";
        AccessibleDescription = heading + "\r\n" + message;
        _heading.Text = heading;
        _message.Text = message;
        ClientSize = new Size(WindowWidth, 200);
        for (int i = 0; i < buttons.Length; i++)
        {
            buttons[i].BackColor = Theme.Panel;
            buttons[i].TabIndex = i;
        }
        Controls.AddRange([_heading, _message, .. buttons]);
    }

    /// Asks before something is forced. 略過 is the default for Enter, Esc and the ×: not forcing is the safe
    /// answer, as 否 was in the MessageBox this replaces.
    public static bool Confirm(IWin32Window? owner, string heading, string message, string action)
    {
        var skip = new StyledButton("略過") { DialogResult = DialogResult.No };
        var go = new StyledButton(action, ButtonKind.Danger) { DialogResult = DialogResult.Yes };
        using var window = new MessageWindow(heading, message, MessageSign.Warning, [skip, go]) { AcceptButton = skip, CancelButton = skip };
        return window.ShowFor(owner) == DialogResult.Yes;
    }

    public static void Notify(string heading, string message, MessageSign sign)
    {
        var ok = new StyledButton("確定") { DialogResult = DialogResult.OK };
        using var window = new MessageWindow(heading, message, sign, [ok]) { AcceptButton = ok, CancelButton = ok };
        window.ShowFor(null);
    }

    private DialogResult ShowFor(IWin32Window? owner)
    {
        ShowInTaskbar = owner is null;   // a notice on its own must be findable on the taskbar
        StartPosition = owner is null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
        return owner is null ? ShowDialog() : ShowDialog(owner);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Arrange();
        if (Owner is null) CenterToScreen();   // the height changed after Windows placed it
        else CenterToParent();
        _placed = true;
        _screen = Screen.FromControl(this);
        ActiveControl = (Control?)AcceptButton;
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Arrange();
    }

    /// Dragged onto another screen: its height may allow more or less text.
    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e);
        var screen = Screen.FromControl(this);
        if (screen.Equals(_screen)) return;
        _screen = screen;
        Arrange();
    }

    /// Sizes the window to its text, at most 85 % of the screen, and puts the buttons at the right of the band.
    private void Arrange()
    {
        int width = Px(WindowWidth);
        int top = Px(HeadTop + HeadHeight + 10 + 6);
        _signBox = new Rectangle(Px(Pad), top, Px(SignSize), Px(SignSize));
        int textLeft = _signBox.Right + Px(10);
        int textWidth = width - Px(Pad) - textLeft;
        _heading.Bounds = new Rectangle(textLeft, top, textWidth, _heading.HeightFor(textWidth));
        int messageTop = _heading.Bottom + Px(5);

        // One work area for the height and then the position: a taller window may overlap another screen more.
        var area = (_placed ? Screen.FromControl(this) : Owner is { } owner ? Screen.FromControl(owner) : Screen.FromPoint(Cursor.Position)).WorkingArea;
        int room = area.Height * 85 / 100 - messageTop - Px(16) - Px(BandHeight);
        int messageHeight = _message.HeightFor(textWidth);
        bool scroll = messageHeight > room;
        _message.Visible = !scroll;
        if (scroll)
        {
            _longMessage ??= LongMessage();
            _longMessage.Bounds = new Rectangle(textLeft, messageTop, textWidth, Math.Max(Px(40), room));
            messageHeight = _longMessage.Height;
        }
        else
            _message.Bounds = new Rectangle(textLeft, messageTop, textWidth, messageHeight);
        if (_longMessage is not null)
            _longMessage.Visible = scroll;

        BandTop = Math.Max(_signBox.Bottom, messageTop + messageHeight) + Px(16);
        ClientSize = new Size(width, BandTop + Px(BandHeight));
        int right = width - Px(Pad);
        for (int i = _buttons.Length - 1; i >= 0; i--)
        {
            var button = _buttons[i];
            var size = button.GetPreferredSize(Size.Empty);
            button.Bounds = new Rectangle(right - size.Width, BandTop + (Px(BandHeight) - size.Height) / 2, size.Width, size.Height);
            right = button.Left - Px(6);
        }
        // Taller after a move or a new display scale: back up onto the screen, band and all.
        if (_placed)
            Top = Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - Height));
        Invalidate();
    }

    private TextBox LongMessage()
    {
        var box = new TextBox
        {
            Text = _message.Text.ReplaceLineEndings("\r\n"), ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.None, BackColor = Theme.Paper, ForeColor = Theme.Soft,
            TabIndex = _buttons.Length,   // after the buttons, which keep the first focus; Tab reaches it to scroll or copy
        };
        Controls.Add(box);
        return box;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var circle = new RectangleF(_signBox.X + 0.5f, _signBox.Y + 0.5f, _signBox.Width - 1, _signBox.Height - 1);
        using (var fill = new SolidBrush(Theme.Panel))
            g.FillEllipse(fill, circle);
        using (var ring = new Pen(Theme.Line, 1))
            g.DrawEllipse(ring, circle);
        DrawSign(g, _signBox);
    }

    /// ! for a question, × for an error, ✓ when done, in the prototype's brown.
    private void DrawSign(Graphics g, Rectangle box)
    {
        if (_sign == MessageSign.Warning)
        {
            TextRenderer.DrawText(g, "!", Fonts.Bold, box, Theme.Warn,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            return;
        }
        float cx = box.X + box.Width / 2f, cy = box.Y + box.Height / 2f, h = Px(5);
        using var pen = new Pen(Theme.Warn, Px(18) / 10f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        if (_sign == MessageSign.Error)
        {
            g.DrawLine(pen, cx - h, cy - h, cx + h, cy + h);
            g.DrawLine(pen, cx + h, cy - h, cx - h, cy + h);
        }
        else
            g.DrawLines(pen, [new PointF(cx - h, cy), new PointF(cx - h / 3, cy + h * 0.7f), new PointF(cx + h, cy - h * 0.7f)]);
    }
}
