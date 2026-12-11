namespace ProxyDelete;

/// The items that were not deleted, as in the prototype: each path in bold mono with its reasons under it, on
/// light gray rows split by thin lines, in a round frame. Scrolls when taller than its space; right-click copies
/// the whole text, which the old text box allowed.
internal sealed class TargetList : ScrollableControl
{
    private const int PadX = 9, PadY = 5, Radius = 8;
    private const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix;

    private IReadOnlyList<(string Path, IReadOnlyList<string> Reasons)> _items = [];
    private Rectangle[][] _boxes = [];   // per item: its row, then the path, then each reason
    private FontSet? _fonts;

    public TargetList()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AutoScroll = true;
        BackColor = Theme.Line;   // shows between the rows as the lines
        AccessibleName = "未刪除的項目";
        var copy = new ToolStripMenuItem("複製");
        copy.Click += (_, _) => { if (AllText.Length > 0) Clipboard.SetText(AllText); };
        ContextMenuStrip = new ContextMenuStrip();
        ContextMenuStrip.Items.Add(copy);
    }

    /// Each path with its reasons indented under it, as the old text box showed them.
    public string AllText => string.Join("\r\n",
        _items.Select(i => string.Join("\r\n", i.Reasons.Prepend(i.Path).Select((t, n) => n == 0 ? t : "    " + t))));

    /// Frame, rows and lines at this control width: the height that needs no scroll bar.
    public int HeightFor(int width) => Stack(width, null);

    private FontSet Fonts => _fonts ??= new FontSet(Font);

    public void SetItems(IReadOnlyList<(string Path, IReadOnlyList<string> Reasons)> items)
    {
        _items = items;
        Arrange();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        _fonts?.Dispose();
        _fonts = null;
        base.OnFontChanged(e);
        Arrange();
    }

    protected override void OnClientSizeChanged(EventArgs e)
    {
        base.OnClientSizeChanged(e);
        Arrange();
    }

    protected override void OnScroll(ScrollEventArgs se)
    {
        base.OnScroll(se);
        Invalidate();   // the round frame stays put while the rows scroll
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        Invalidate();
    }

    /// Stacks the rows for the current width and sets how far the list scrolls.
    private void Arrange()
    {
        var boxes = new List<Rectangle[]>();
        int height = Stack(ClientSize.Width, boxes);
        _boxes = [.. boxes];
        AutoScrollMinSize = new Size(0, height);
        Invalidate();
    }

    /// The rows stacked from the top for a control this wide; their boxes go to <paramref name="boxes"/>.
    private int Stack(int controlWidth, List<Rectangle[]>? boxes)
    {
        int padX = LogicalToDeviceUnits(PadX), padY = LogicalToDeviceUnits(PadY);
        int width = Math.Max(1, controlWidth - 2 - 2 * padX);
        int y = 1;
        for (int i = 0; i < _items.Count; i++)
        {
            var (path, reasons) = _items[i];
            var parts = new Rectangle[reasons.Count + 2];
            int top = y;
            y += padY;
            int h = TextRenderer.MeasureText(path, Fonts.MonoBold, new Size(width, int.MaxValue), Wrap).Height;
            parts[1] = new Rectangle(1 + padX, y, width, h);
            y += h;
            for (int r = 0; r < reasons.Count; r++)
            {
                h = TextRenderer.MeasureText(reasons[r], Fonts.Small, new Size(width, int.MaxValue), Wrap).Height;
                parts[r + 2] = new Rectangle(1 + padX, y, width, h);
                y += h;
            }
            y += padY;
            parts[0] = new Rectangle(1, top, controlWidth - 2, y - top);
            y += 1;   // the line under it, or the frame after the last one
            boxes?.Add(parts);
        }
        return Math.Max(y, 2);
    }

    /// Screen readers get the whole text, which is painted.
    protected override AccessibleObject CreateAccessibilityInstance() => new TextAccessible(this);

    private sealed class TextAccessible(TargetList owner) : ControlAccessibleObject(owner)
    {
        public override AccessibleRole Role => AccessibleRole.Text;
        public override AccessibleStates State => base.State | AccessibleStates.ReadOnly;
        public override string? Value => owner.AllText;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        var offset = AutoScrollPosition;
        using var panel = new SolidBrush(Theme.Panel);
        for (int i = 0; i < _boxes.Length; i++)
        {
            var parts = _boxes[i];
            var row = parts[0];
            row.Offset(offset);
            if (!row.IntersectsWith(e.ClipRectangle))
                continue;
            g.FillRectangle(panel, row);
            var path = parts[1];
            path.Offset(offset);
            TextRenderer.DrawText(g, _items[i].Path, Fonts.MonoBold, path, Theme.Text, Wrap);
            for (int r = 2; r < parts.Length; r++)
            {
                var reason = parts[r];
                reason.Offset(offset);
                TextRenderer.DrawText(g, _items[i].Reasons[r - 2], Fonts.Small, reason, Theme.Soft, Wrap);
            }
        }
        Theme.RoundFrame(g, ClientRectangle, LogicalToDeviceUnits(Radius), Parent?.BackColor ?? Theme.Paper);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _fonts?.Dispose();
            ContextMenuStrip?.Dispose();
        }
        base.Dispose(disposing);
    }
}
