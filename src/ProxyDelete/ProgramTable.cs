using System.Drawing.Drawing2D;

namespace ProxyDelete;

/// The programs holding the targets, as in the prototype: the name with its check box, PID, the program's
/// path, the item it holds, and why it cannot be ended. Long paths wrap; a checked row is tinted blue; a program
/// that cannot be ended is gray and cannot be checked. Clicking the name or pressing Space toggles the check.
/// A row grows to at most five lines: the grid scrolls by whole rows, so a taller one could not be read to its
/// end. Longer text ends in …; the cell's tooltip and Ctrl+C give all of it. Every column can be resized by
/// dragging its edge in the header, where faint lines show the edges; a width set that way stays through
/// later checks. Double-clicking the edge of the name or PID fits it to its text.
internal sealed class ProgramTable : DataGridView
{
    private const int CellX = 8, CellY = 6, Box = 15, BoxGap = 6, Radius = 8, MaxLines = 5;
    // Widths at 100 %, as the user set them in a window 990 wide: name and PID fixed, the other three sharing
    // the rest in this proportion, which gives exactly these widths at 990.
    private static readonly (string Header, int Width)[] ColumnWidths =
        [("程式名稱", 106), ("PID", 53), ("程式路徑", 445), ("佔住的項目", 236), ("說明", 110)];
    private const TextFormatFlags Line1 = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
    private const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix;
    private const TextFormatFlags WrapCut = Wrap | TextFormatFlags.EndEllipsis;

    private IReadOnlyList<LockingProcess> _programs = [];
    private bool[] _checked = [];
    private FontSet? _fonts;
    private bool _fitting;
    private bool _fitQueued;
    private bool _settingWidths;
    private readonly bool[] _userWidth = new bool[2];   // name and PID: dragged by the user, so not fitted again

    public ProgramTable()
    {
        DoubleBuffered = true;
        BorderStyle = BorderStyle.None;
        BackgroundColor = Theme.Paper;
        CellBorderStyle = DataGridViewCellBorderStyle.None;
        ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        EnableHeadersVisualStyles = false;
        RowHeadersVisible = false;
        AllowUserToAddRows = AllowUserToDeleteRows = AllowUserToResizeRows = AllowUserToOrderColumns = false;
        AllowUserToResizeColumns = true;
        ReadOnly = true;
        MultiSelect = false;
        SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        ScrollBars = ScrollBars.Vertical;
        StandardTab = true;
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        AccessibleName = "佔用程式";
        foreach (var (header, width) in ColumnWidths)
        {
            var column = new DataGridViewTextBoxColumn { HeaderText = header, SortMode = DataGridViewColumnSortMode.NotSortable };
            if (Columns.Count < 2)
                column.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;   // width set in Fit
            else
                column.FillWeight = width;
            Columns.Add(column);
        }
    }

    public event EventHandler? CheckedChanged;

    /// The rows changed height after a width change, a moment after it: the window sizes the table to them.
    public event EventHandler? RowsFitted;

    public IEnumerable<LockingProcess> CheckedPrograms => _programs.Where((_, i) => _checked[i]);

    /// Header, every row and the frame's bottom line: the height that needs no scroll bar.
    public int ContentHeight => ColumnHeadersHeight + Rows.Cast<DataGridViewRow>().Sum(r => r.Height) + 1;

    /// Header and the tallest row: less than this and some row cannot be seen whole.
    public int MinimumUsefulHeight => ColumnHeadersHeight + (Rows.Count == 0 ? 0 : Rows.Cast<DataGridViewRow>().Max(r => r.Height)) + 1;

    private FontSet Fonts => _fonts ??= new FontSet(Font);

    /// Shows these programs; the ones that can be ended start checked.
    public void SetPrograms(IReadOnlyList<LockingProcess> programs)
    {
        _programs = programs;
        _checked = programs.Select(p => p.Killability == Killability.Allowed).ToArray();
        Rows.Clear();
        for (int i = 0; i < programs.Count; i++)
        {
            var p = programs[i];
            Rows.Add(State(i), p.Pid.ToString(), p.ImagePath ?? "", Held(p), p.Reason ?? "");
            foreach (DataGridViewCell cell in Rows[i].Cells)
                cell.ToolTipText = cell.ColumnIndex == 0 ? p.DisplayName : cell.Value as string ?? "";
        }
        Fit();
        CheckedChanged?.Invoke(this, EventArgs.Empty);
    }

    /// The first cell's value, which screen readers and Ctrl+C get; the cell itself paints the name and a check box.
    private string State(int row)
        => _programs[row].DisplayName + (_programs[row].Killability != Killability.Allowed ? "，無法結束" : _checked[row] ? "，已勾選" : "，未勾選");

    private static string Held(LockingProcess p)
        => p.HeldPaths.Count > 1 ? $"{p.HeldPaths[0]} 等 {p.HeldPaths.Count} 個" : p.HeldPaths[0];

    private void Toggle(int row)
    {
        if (row < 0 || row >= _programs.Count || _programs[row].Killability != Killability.Allowed)
            return;
        _checked[row] = !_checked[row];
        Rows[row].Cells[0].Value = State(row);
        InvalidateRow(row);
        CheckedChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnCellMouseClick(DataGridViewCellMouseEventArgs e)
    {
        base.OnCellMouseClick(e);
        if (e.Button == MouseButtons.Left && e.ColumnIndex == 0)
            Toggle(e.RowIndex);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space && e.Modifiers == Keys.None && CurrentCell is { } cell)
        {
            Toggle(cell.RowIndex);
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    /// Enter presses the window's main button, as it did with the old list, instead of moving down a row.
    protected override bool ProcessDataGridViewKey(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter && e.Modifiers == Keys.None && FindForm()?.AcceptButton is { } accept)
        {
            accept.PerformClick();
            return true;
        }
        return base.ProcessDataGridViewKey(e);
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData == Keys.Enter && FindForm()?.AcceptButton is { } accept)
        {
            accept.PerformClick();
            return true;
        }
        return base.ProcessDialogKey(keyData);
    }

    protected override void OnFontChanged(EventArgs e)
    {
        _fonts?.Dispose();
        _fonts = null;
        base.OnFontChanged(e);
        Fit();
    }

    /// Fill columns change width while the grid is still sizing them, when rows must not change height; fit
    /// them right after.
    protected override void OnColumnWidthChanged(DataGridViewColumnEventArgs e)
    {
        base.OnColumnWidthChanged(e);
        // Dragged in the header: the grid holds the mouse while the user resizes a column.
        if (!_settingWidths && Capture && e.Column.Index < _userWidth.Length)
            _userWidth[e.Column.Index] = true;
        if (_fitQueued || !IsHandleCreated) return;
        _fitQueued = true;
        BeginInvoke(() =>
        {
            _fitQueued = false;
            FitRows();
        });
    }

    /// Double-clicking a column's edge: name or PID fits its longest text, and keeps that width like a drag; the
    /// others keep sharing the rest.
    protected override void OnColumnDividerDoubleClick(DataGridViewColumnDividerDoubleClickEventArgs e)
    {
        e.Handled = true;
        if (e.ColumnIndex is not (0 or 1)) return;
        int box = LogicalToDeviceUnits(Box) + LogicalToDeviceUnits(BoxGap);
        int text = Measure(Columns[e.ColumnIndex].HeaderText, Fonts.SmallBold).Width;
        foreach (var p in _programs)
            text = Math.Max(text, e.ColumnIndex == 0 ? box + Measure(p.DisplayName, Fonts.SmallBold).Width : Measure(p.Pid.ToString(), Fonts.Mono).Width);
        _settingWidths = true;
        try { Columns[e.ColumnIndex].Width = text + 2 * LogicalToDeviceUnits(CellX); }
        finally { _settingWidths = false; }
        _userWidth[e.ColumnIndex] = true;
    }

    protected override void OnScroll(ScrollEventArgs e)
    {
        base.OnScroll(e);
        Invalidate();   // the round frame is drawn over the cells and must not scroll with them
    }

    protected override void OnCurrentCellChanged(EventArgs e)
    {
        base.OnCurrentCellChanged(e);
        Invalidate();
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    /// Name and PID as wide as their longest text; the header as tall as its text; rows as tall as theirs.
    private void Fit()
    {
        if (Columns.Count == 0)
            return;
        _settingWidths = true;
        try
        {
            Columns[0].MinimumWidth = LogicalToDeviceUnits(60);
            Columns[1].MinimumWidth = LogicalToDeviceUnits(44);
            foreach (var column in Columns.Cast<DataGridViewColumn>().Skip(2))
                column.MinimumWidth = LogicalToDeviceUnits(70);
            for (int c = 0; c < _userWidth.Length; c++)
                if (!_userWidth[c]) Columns[c].Width = LogicalToDeviceUnits(ColumnWidths[c].Width);
        }
        finally { _settingWidths = false; }
        ColumnHeadersHeight = Measure("程式", Fonts.SmallBold).Height + 2 * LogicalToDeviceUnits(CellY);
        FitRows();
    }

    private void FitRows()
    {
        if (_fitting || Rows.Count != _programs.Count)
            return;
        _fitting = true;
        try
        {
            int before = ContentHeight;
            int padY = 2 * LogicalToDeviceUnits(CellY);
            int oneLine = Math.Max(Measure("程式", Fonts.SmallBold).Height, Measure("0", Fonts.Mono).Height);
            int most = MaxLines * oneLine;
            for (int i = 0; i < _programs.Count; i++)
            {
                int height = Math.Max(oneLine, LogicalToDeviceUnits(Box));
                for (int c = 2; c < Columns.Count; c++)
                    height = Math.Max(height, Math.Min(most, Measure(CellText(i, c), CellFont(c), TextWidth(c), Wrap).Height));
                Rows[i].Height = height + padY + 1;   // + the line above the row
            }
            if (ContentHeight != before)
                RowsFitted?.Invoke(this, EventArgs.Empty);
        }
        finally { _fitting = false; }
    }

    private int TextWidth(int column) => Math.Max(1, Columns[column].Width - 2 * LogicalToDeviceUnits(CellX));

    private string CellText(int row, int column)
    {
        string text = Rows[row].Cells[column].Value as string ?? "";
        return column >= 2 && text.Length == 0 ? "—" : text;
    }

    private Font CellFont(int column) => column switch
    {
        0 => Fonts.SmallBold,
        4 => Fonts.Small,
        _ => Fonts.Mono,
    };

    private static Size Measure(string text, Font font, int width = int.MaxValue, TextFormatFlags flags = Line1)
        => TextRenderer.MeasureText(text, font, new Size(width, int.MaxValue), flags);

    protected override void OnCellPainting(DataGridViewCellPaintingEventArgs e)
    {
        e.Handled = true;
        var g = e.Graphics!;
        var cell = e.CellBounds;
        int x = LogicalToDeviceUnits(CellX);
        if (e.RowIndex < 0)
        {
            if (e.ColumnIndex < 0)
                return;
            using (var panel = new SolidBrush(Theme.Panel))
                g.FillRectangle(panel, cell);
            TextRenderer.DrawText(g, Columns[e.ColumnIndex].HeaderText, Fonts.SmallBold,
                new Rectangle(cell.X + x, cell.Y, cell.Width - 2 * x, cell.Height), Theme.Soft, Line1 | TextFormatFlags.VerticalCenter);
            if (e.ColumnIndex < Columns.Count - 1)   // shows where to drag to resize
            {
                using var divider = new Pen(Theme.Mix(Theme.Line, Theme.Soft, 0.75f), 1);
                int inset = LogicalToDeviceUnits(8);
                g.DrawLine(divider, cell.Right - 1, cell.Top + inset, cell.Right - 1, cell.Bottom - inset);
            }
            return;
        }

        int row = e.RowIndex;
        var p = _programs[row];
        bool allowed = p.Killability == Killability.Allowed;
        using (var back = new SolidBrush(_checked[row] ? Theme.CheckedRow : Theme.Paper))
            g.FillRectangle(back, cell);
        using (var line = new Pen(Theme.Line, 1))
            g.DrawLine(line, cell.Left, cell.Top, cell.Right, cell.Top);

        var inner = new Rectangle(cell.X + x, cell.Y + 1, cell.Width - 2 * x, cell.Height - 1);
        var ink = allowed && e.ColumnIndex != 4 ? Theme.Text : Theme.Soft;
        if (e.ColumnIndex == 0)
        {
            int size = LogicalToDeviceUnits(Box);
            var box = new Rectangle(inner.X, inner.Y + (inner.Height - size) / 2, size, size);
            DrawCheckBox(g, box, _checked[row], allowed, Focused && ShowFocusCues && CurrentCell?.RowIndex == row);
            int textLeft = box.Right + LogicalToDeviceUnits(BoxGap);
            TextRenderer.DrawText(g, p.DisplayName, Fonts.SmallBold, new Rectangle(textLeft, inner.Y, inner.Right - textLeft, inner.Height),
                ink, Line1 | TextFormatFlags.VerticalCenter);
            return;
        }
        string text = e.ColumnIndex == 1 ? p.Pid.ToString() : CellText(row, e.ColumnIndex);
        var flags = e.ColumnIndex == 1 ? Line1 : Wrap;
        int room = inner.Height - 2 * LogicalToDeviceUnits(CellY);
        int height = Measure(text, CellFont(e.ColumnIndex), inner.Width, flags).Height;
        if (height > room)   // past the row's five lines
            (height, flags) = (room, WrapCut);
        TextRenderer.DrawText(g, text, CellFont(e.ColumnIndex),
            new Rectangle(inner.X, inner.Y + Math.Max(0, (inner.Height - height) / 2), inner.Width, height), ink, flags);
    }

    /// Like the browser's check box with the blue accent: blue with a white check when checked, white with a
    /// gray border when not, faded when the program cannot be ended.
    private void DrawCheckBox(Graphics g, Rectangle box, bool on, bool enabled, bool focused)
    {
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(box.X + 0.5f, box.Y + 0.5f, box.Width - 1, box.Height - 1);
        float radius = LogicalToDeviceUnits(3);
        var gray = Color.FromArgb(0x76, 0x76, 0x76);
        using (var shape = Theme.Rounded(r, radius))
        {
            if (!enabled)
            {
                using var fill = new SolidBrush(Theme.Mix(Color.FromArgb(0xEF, 0xEF, 0xEF), Theme.Paper, 0.6f));
                using var pen = new Pen(Theme.Mix(gray, Theme.Paper, 0.3f), 1);
                g.FillPath(fill, shape);
                g.DrawPath(pen, shape);
            }
            else if (on)
            {
                using var fill = new SolidBrush(Theme.Key);
                g.FillPath(fill, shape);
                using var check = new Pen(Color.White, box.Width / 7.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                g.DrawLines(check, [
                    new PointF(r.Left + r.Width * 0.24f, r.Top + r.Height * 0.52f),
                    new PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.70f),
                    new PointF(r.Left + r.Width * 0.77f, r.Top + r.Height * 0.32f),
                ]);
            }
            else
            {
                using var fill = new SolidBrush(Theme.Paper);
                using var pen = new Pen(gray, 1);
                g.FillPath(fill, shape);
                g.DrawPath(pen, shape);
            }
        }
        if (focused)
        {
            using var ring = new Pen(Theme.Key, 1.5f);
            using var outline = Theme.Rounded(RectangleF.Inflate(r, 2.5f, 2.5f), radius + 2.5f);
            g.DrawPath(ring, outline);
        }
        g.SmoothingMode = smoothing;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Theme.RoundFrame(e.Graphics, ClientRectangle, LogicalToDeviceUnits(Radius), Parent?.BackColor ?? Theme.Paper);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _fonts?.Dispose();
        base.Dispose(disposing);
    }
}
