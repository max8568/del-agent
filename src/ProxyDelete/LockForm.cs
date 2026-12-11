namespace ProxyDelete;

/// Asks the user before anything is forced. Called from worker threads.
internal sealed class DialogPrompts : IPrompts
{
    public Form? Owner { get; set; }

    public bool ConfirmForceKill(LockingProcess p)
        => Ask("強制結束程式", $"{p.DisplayName} 還在執行。強制結束後，未儲存的內容會遺失。", "強制結束");

    public bool ConfirmKillExplorer()
        => Ask("結束檔案總管", "所有檔案總管視窗都會關閉，工作列會暫時消失。刪除完成後會自動重新開啟。", "結束檔案總管");

    private bool Ask(string heading, string text, string action)
    {
        if (Owner is { InvokeRequired: true } owner) return owner.Invoke(() => Ask(heading, text, action));
        return MessageWindow.Confirm(Owner, heading, text, action);
    }
}

/// Shows who holds the targets and lets the user end them (docs/popup-ui-prototype.html design 01): a large
/// summary, the programs in a table, the items not deleted under it, and the buttons on the gray band. Its text
/// is in labels and controls that screen readers can read.
internal sealed class LockForm : StyledWindow
{
    private const int MinWidth = 560, MinHeight = 360;
    private const int MinList = 40;    // the least of the list that stays in view, at 100 %

    private readonly DeleteSession _session;
    private readonly string? _notice;
    private readonly bool _handOff;   // an administrator window started by a normal one, which deletes afterwards
    private readonly TextLabel _summary = new(21, FontStyle.Bold) { ForeColor = Theme.Text };
    private readonly TextLabel _subline = new() { ForeColor = Theme.Soft };
    private readonly TextLabel _status = new() { ForeColor = Theme.Soft, Centered = true, Text = "正在檢查…" };
    private readonly TextLabel _empty = new() { ForeColor = Theme.Soft, Text = "這次檢查沒有找到佔用程式。", Visible = false };
    private readonly TextLabel _detailsTitle = new(13, FontStyle.Bold) { ForeColor = Theme.Text, Text = "未刪除的項目", Visible = false };
    private readonly TextLabel _notes = new() { ForeColor = Theme.Warn, Visible = false };
    private TextBox? _notesScroll;     // instead of _notes when the notices would take more than about a third
    private readonly List<string> _notices = [];
    private readonly ProgramTable _table = new() { TabIndex = 0, Visible = false };
    private readonly TargetList _list = new() { Visible = false };
    private readonly StyledButton _cancel = new("取消") { BackColor = Theme.Panel, TabIndex = 1 };
    private readonly StyledButton _recheck = new("重新檢查") { BackColor = Theme.Panel, TabIndex = 2 };
    private readonly StyledButton _elevate = new("以系統管理員身分重新檢查") { BackColor = Theme.Panel, TabIndex = 3, Ink = Theme.Key };
    private readonly StyledButton _end = new("結束勾選的程式並刪除", ButtonKind.Primary) { BackColor = Theme.Panel, TabIndex = 4 };
    private bool _showStatus = true;   // the first check starts as soon as the window shows
    private bool _showPrograms;        // something is left to look up
    private bool _anyLockers;
    private bool _busy;
    private bool _fitted;
    private bool _arranging;
    private int _bodyTop;              // where the table starts, under the summary and notices
    private int _minBody;              // the table's tallest row and some of the list: what the window keeps under _bodyTop
    private int _contentHeight;        // what the window needs to show everything without scrolling
    private Rectangle _emptyBox;

    /// Administrator-mode run: every selected program was ended and the window closed by
    /// itself, so the normal window may delete. Closing it any other way deletes nothing.
    public bool HandBack { get; private set; }

    public LockForm(DeleteSession session, string? notice = null) : base(resizable: true)
    {
        _session = session;
        _notice = notice;
        _handOff = session.EndOnly && session.ParentWaits();
        Text = session.EndOnly ? "代理刪除（系統管理員）" : "代理刪除";
        if (session.EndOnly) _end.Text = _handOff ? "結束程式並返回原視窗" : "結束勾選的程式";
        _summary.Text = $"有 {session.Remaining.Count + session.Refused.Count} 個項目無法刪除";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(990, 400);   // the width the user chose; the height follows the content
        _elevate.Visible = !Elevation.IsElevated();
        Controls.AddRange([_summary, _subline, _notes, _status, _empty, _table, _detailsTitle, _list, _cancel, _recheck, _elevate, _end]);

        AcceptButton = _end;
        CancelButton = _cancel;
        _table.CheckedChanged += (_, _) => UpdateEnd();
        _table.RowsFitted += (_, _) =>
        {
            PerformLayout();
            UpdateMinimumSize();
        };
        _cancel.Click += (_, _) => Close();
        // Closing mid-operation would end the process while programs are being ended or
        // items deleted, and Explorer might not come back.
        FormClosing += (_, e) => { if (_busy) e.Cancel = true; };
        _end.Click += async (_, _) =>
        {
            var selected = _table.CheckedPrograms.ToList();
            if (selected.Count == 0) return;
            bool allEnded = false;
            bool ok = await RunBusy(_session.EndOnly ? "正在結束程式…" : "正在結束程式並刪除…", () => allEnded = _session.EndAndRetry(selected));
            if (!_session.EndOnly) return;
            // Hand back only when everything went through; otherwise stay so the reasons can be
            // read, and "取消" then deletes nothing.
            if (ok && allEnded) { HandBack = true; Close(); }
        };
        _recheck.Click += async (_, _) =>
            await RunBusy("正在檢查…", () => { if (!_session.DeleteAll()) _session.FindLockers(); });
        _elevate.Click += async (_, _) => await HandToElevated();
        Shown += async (_, _) =>
        {
            Activate();
            await RunBusy("正在檢查…", _session.FindLockers);
        };
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        UpdateMinimumSize();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        PerformLayout();
        UpdateMinimumSize();
    }

    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e);
        UpdateMinimumSize();   // narrower, the notices may wrap onto more lines
    }

    /// Room for the summary, the notices, the table's tallest row, some of the list, and the band; never past
    /// the screen. The window moves as far as needed to keep its top and its band on the screen.
    private void UpdateMinimumSize()
    {
        var area = Screen.FromControl(this).WorkingArea;
        int height = Math.Min(area.Height, Math.Max(Px(MinHeight), _bodyTop + _minBody + Px(Gap) + Px(BandHeight)));
        MinimumSize = new Size(Px(MinWidth), height);
        if (Height > area.Height)
            Height = area.Height;   // e.g. moved from a taller screen; the table and list give up the room
        // Top and band both on the screen: the top is where the window is dragged and closed.
        Top = Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - Height));
    }

    /// False when the work threw; the error is shown and the state kept.
    private async Task<bool> RunBusy(string message, Action work)
    {
        SetBusy(true, message);
        string? failure = null;
        try { await Task.Run(work); }
        catch (Exception e) { failure = "發生錯誤：" + e.Message; }
        SetBusy(false, "");
        if (failure is null && _session.Done) { Close(); return true; }
        Fill(failure);
        return failure is null;
    }

    private void SetBusy(bool busy, string message)
    {
        _busy = busy;
        foreach (var b in new[] { _end, _recheck, _elevate, _cancel, CloseButton }) b.Enabled = !busy;
        UseWaitCursor = busy;
        if (busy)
        {
            _status.Text = message;
            _showStatus = _status.Visible = true;
            _table.Visible = _list.Visible = _empty.Visible = _detailsTitle.Visible = false;
            PerformLayout();
            Invalidate();
        }
    }

    private void UpdateEnd() => _end.Enabled = !_busy && _table.CheckedPrograms.Any();

    private void Fill(string? failure)
    {
        var remaining = _session.Remaining;
        var lockers = _session.Lockers;
        bool elevated = Elevation.IsElevated();
        _anyLockers = lockers.Count > 0;
        _showPrograms = remaining.Count > 0;
        _summary.Text = $"有 {remaining.Count + _session.Refused.Count} 個項目無法刪除";
        _subline.Text = remaining.Count == 0 ? "下方列出沒有刪除的原因。"
            : !_anyLockers ? (elevated ? "沒有查到佔用程式。" : "沒有查到佔用程式，可能是權限較高的程式或系統服務佔住，可以用系統管理員身分重新檢查。")
            : _handOff ? "結束佔用程式後，將回到原視窗刪除。"
            : "下列程式正在使用這些項目。";

        _table.SetPrograms(lockers);

        // Every remaining item, also when other items have lockers.
        var items = new List<(string, IReadOnlyList<string>)>();
        bool someUnexplained = false;
        foreach (var target in remaining)
        {
            // Held by a program in the table: that is the reason, Windows' message would only repeat it.
            // Held by none found: Windows' message is all there is to go on.
            var reasons = new List<string>();
            if (!lockers.Any(p => p.HeldPaths.Any(h => PathMatch.IsSameOrUnder(h, target))))
            {
                if (_session.Errors.TryGetValue(target, out var error)) reasons.Add(error);
                reasons.Add("沒有查到佔用它的程式。");
                someUnexplained = true;
            }
            items.Add((target, reasons));
        }
        foreach (var (target, why) in _session.Refused)
            items.Add((target, [why]));
        _list.SetItems(items);

        var notices = new List<string>();
        if (_lasting is { } lasting) notices.Add(lasting);
        if (failure is not null) notices.Add(failure);
        if (_notice is not null) notices.Add(_notice);
        if (_session.LookupIncomplete) notices.Add("有些程式查詢逾時或失敗，下面的清單可能不完整。");
        // With no program found at all, the line under the summary already says this.
        if (someUnexplained && !elevated && _anyLockers)
            notices.Add("可能是權限較高的程式或系統服務佔住，可以用系統管理員身分重新檢查。");
        SetNotices(notices);

        _showStatus = _status.Visible = false;
        _table.Visible = _showPrograms && _anyLockers;
        _empty.Visible = _showPrograms && !_anyLockers;
        _list.Visible = _detailsTitle.Visible = true;
        UpdateEnd();
        // Nothing left to look up (only refused items): there is nothing to check again.
        _recheck.Enabled = _elevate.Enabled = remaining.Count > 0;
        PerformLayout();
        UpdateMinimumSize();
        Invalidate();
        // After the table has fitted its rows to the width it was just given, which it does right after.
        BeginInvoke(FitHeightOnce);
    }

    private void SetNotices(IEnumerable<string> notices)
    {
        _notices.Clear();
        _notices.AddRange(notices);
        ShowNotices();
    }

    /// One notice a line, under the summary in brown.
    private void ShowNotices()
    {
        _notes.Text = string.Join("\r\n", _notices).ReplaceLineEndings("\r\n");   // the scrolling box breaks lines only at \r\n
        if (_notesScroll is not null) _notesScroll.Text = _notes.Text;
    }

    /// After the first check, makes the window as tall as its content (within the screen), around its center.
    /// Later checks keep whatever size it has, so a window the user resized stays that way.
    private void FitHeightOnce()
    {
        if (_fitted || IsDisposed) return;
        _fitted = true;
        var area = Screen.FromControl(this).WorkingArea;
        int height = Math.Clamp(_contentHeight, MinimumSize.Height, Math.Max(MinimumSize.Height, area.Height * 85 / 100));
        int top = Math.Clamp(Top + (Height - height) / 2, area.Top, Math.Max(area.Top, area.Bottom - height));
        Bounds = new Rectangle(Left, top, Width, height);
    }

    private void ShowNotice(string message)
    {
        if (_notices.Contains(message)) return;
        _notices.Insert(0, message);
        ShowNotices();
        PerformLayout();
        UpdateMinimumSize();
        Invalidate();
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (_arranging) return;
        _arranging = true;
        try { Arrange(); }
        finally { _arranging = false; }
    }

    /// Stacks summary, notices, table and list from the top and the buttons in the band. Nothing goes past the
    /// band: when everything does not fit, the list keeps about a third of the room and both scroll.
    private void Arrange()
    {
        int pad = Px(Pad), gap = Px(Gap), width = ClientSize.Width - 2 * pad;
        BandTop = ClientSize.Height - Px(BandHeight);
        ArrangeButtons();
        int bottom = BandTop - gap;

        // What the table and list need at this width, first: the notices get only what that leaves.
        int emptyHeight = _empty.HeightFor(width - 2 * Px(10)) + 2 * Px(10) + 2;
        int programsNeed = !_showPrograms ? 0 : _anyLockers ? _table.ContentHeight : emptyHeight;
        int programsMin = !_showPrograms ? 0 : _anyLockers ? _table.MinimumUsefulHeight : emptyHeight;
        int programsGap = _showPrograms ? gap : 0;
        int titleHeight = _detailsTitle.HeightFor(width);
        int listTop = titleHeight + Px(5);
        int listNeed = _list.HeightFor(width);
        _minBody = _showStatus ? Px(80) : programsMin + programsGap + listTop + Math.Min(listNeed, Px(MinList));

        int y = Px(HeadTop + HeadHeight + Gap);
        y = Place(_summary, pad, y, width) + Px(4);
        y = Place(_subline, pad, y, width);
        y = PlaceNotes(pad, y, width);
        y += gap;
        _bodyTop = y;

        _emptyBox = Rectangle.Empty;
        if (_showStatus)
        {
            _status.Bounds = new Rectangle(pad, y, width, Math.Max(0, bottom - y));
            _contentHeight = y + Px(80) + gap + Px(BandHeight);
            return;
        }
        _contentHeight = y + programsNeed + programsGap + listTop + listNeed + gap + Px(BandHeight);

        int room = bottom - y;
        int programsHeight = programsNeed, listHeight = listNeed;
        if (programsNeed + programsGap + listTop + listNeed > room)
        {
            int shared = Math.Max(0, room - programsGap - listTop);
            int wanted = Math.Min(listNeed, Math.Max(Px(MinList), shared * 35 / 100));
            programsHeight = Math.Min(programsNeed, Math.Max(shared - wanted, Math.Min(programsMin, shared)));
            listHeight = Math.Min(listNeed, Math.Max(0, shared - programsHeight));
        }

        if (_showPrograms && _anyLockers)
            _table.Bounds = new Rectangle(pad, y, width, programsHeight);
        else if (_showPrograms)
        {
            _emptyBox = new Rectangle(pad, y, width, programsHeight);
            int inset = Px(10);
            _empty.Bounds = new Rectangle(pad + inset, y + inset, Math.Max(0, width - 2 * inset), Math.Max(0, programsHeight - 2 * inset));
        }
        y += programsHeight + programsGap;
        _detailsTitle.Bounds = new Rectangle(pad, y, width, titleHeight);
        _list.Bounds = new Rectangle(pad, y + listTop, width, listHeight);
    }

    /// The notices under the summary. More than about a third of the room, or than what the table and list
    /// need at least leave, scroll in a box: the window's minimum height then holds after one layout. Returns
    /// their bottom.
    private int PlaceNotes(int x, int y, int width)
    {
        bool any = _notices.Count > 0;
        int top = y + Px(4);
        int room = ClientSize.Height - Px(BandHeight) - Px(Gap) - top;
        int most = Math.Max(Px(40), Math.Min(room * 35 / 100, room - _minBody - Px(Gap)));
        int height = any ? _notes.HeightFor(width) : 0;
        bool scroll = height > most;
        _notes.Visible = any && !scroll;
        if (scroll)
        {
            _notesScroll ??= NotesScroll();
            _notesScroll.Bounds = new Rectangle(x, top, width, most);
            height = most;
        }
        else if (any)
            _notes.Bounds = new Rectangle(x, top, width, height);
        if (_notesScroll is not null) _notesScroll.Visible = scroll;
        return any ? top + height : y;
    }

    private TextBox NotesScroll()
    {
        var box = new TextBox
        {
            Text = _notes.Text, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.None, BackColor = Theme.Paper, ForeColor = Theme.Warn, TabIndex = 5,
        };
        Controls.Add(box);
        Controls.SetChildIndex(box, Controls.GetChildIndex(_notes));   // read right after the summary
        return box;
    }

    /// Puts the label at this width and as tall as its text; returns its bottom.
    private static int Place(TextLabel label, int x, int y, int width)
    {
        label.Bounds = new Rectangle(x, y, width, label.Text.Length == 0 ? 0 : label.HeightFor(width));
        return label.Bottom;
    }

    /// 取消, 重新檢查 and the administrator button from the left; the main button at the right.
    private void ArrangeButtons()
    {
        int x = Px(Pad);
        foreach (var button in new[] { _cancel, _recheck, _elevate })
        {
            if (!button.Visible) continue;
            var size = button.GetPreferredSize(Size.Empty);
            button.Bounds = new Rectangle(x, BandTop + (Px(BandHeight) - size.Height) / 2, size.Width, size.Height);
            x = button.Right + Px(6);
        }
        var end = _end.GetPreferredSize(Size.Empty);
        _end.Bounds = new Rectangle(ClientSize.Width - Px(Pad) - end.Width, BandTop + (Px(BandHeight) - end.Height) / 2, end.Width, end.Height);
    }

    /// The dashed box around 這次檢查沒有找到佔用程式。
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_emptyBox.IsEmpty || !_empty.Visible) return;
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var dashed = new Pen(Theme.Line, 1) { DashPattern = [3, 3] };
        using var shape = Theme.Rounded(new RectangleF(_emptyBox.X + 0.5f, _emptyBox.Y + 0.5f, _emptyBox.Width - 1, _emptyBox.Height - 1), Px(8));
        g.DrawPath(dashed, shape);
    }

    /// A message that must survive every refresh (e.g. the taskbar could not be brought back).
    /// Settable from any thread.
    private volatile string? _lasting;

    private void ShowLater(string message)
    {
        _lasting = message;
        if (IsDisposed) return;
        try { BeginInvoke(() => { if (Visible && !_busy) ShowNotice(message); }); }
        catch (InvalidOperationException) { }   // window already gone
    }

    private async Task HandToElevated()
    {
        if (_session.Remaining.Count == 0) return;
        SetBusy(true, "正在等待系統管理員權限的程式…");
        var paths = _session.Remaining.ToList();
        Elevation.ElevatedRun run;
        try
        {
            run = await Task.Run(() => Elevation.RunElevatedAndWait(paths, () => BeginInvoke(new Action(Hide)),
                onRestoreExplorer: () => ExplorerRestarter.EnsureRunning(TimeSpan.FromSeconds(3))));
        }
        catch (Exception e) { run = new Elevation.ElevatedRun(false, e.Message); }

        _lasting = null;   // a new hand-off starts with a clean slate
        string? note = null;
        if (run.RestoreError is not null) _lasting = "無法重新開啟檔案總管：" + run.RestoreError;
        try
        {
            // Restart Explorer from here, with normal rights: an admin Explorer would make the
            // taskbar admin too. Needed whatever the elevated run did.
            if (run.Started) await Task.Run(() => ExplorerRestarter.EnsureRunning(TimeSpan.FromSeconds(3)));
        }
        catch (Exception e) { _lasting = "無法重新開啟檔案總管：" + e.Message; }
        finally
        {
            Show();
            Activate();
            SetBusy(false, "");
        }
        // Separate from the attempt above: an Explorer the elevated run ended is still on its
        // way out, so keep watching whatever happened just now.
        if (run.PendingExplorer is var (pid, start))
            DeleteSession.RestoreAfterExit(pid, start, TimeSpan.FromMinutes(2),
                () => ExplorerRestarter.EnsureRunning(TimeSpan.FromSeconds(3)),
                onFailure: error => ShowLater("無法重新開啟檔案總管，請自行執行 explorer.exe：" + error));

        if (run.HandedBack)
        {
            // The elevated run ended programs; delete from here, with normal rights.
            await RunBusy("正在刪除…", () => { if (!_session.DeleteAll()) _session.FindLockers(); });
        }
        else
        {
            // Closed without ending anything, failed to start, or crashed: delete nothing.
            await RunBusy("正在檢查…", _session.FindLockers);
            note ??= run.Error is not null ? "無法用系統管理員身分執行：" + run.Error
                   : run.Started && run.ExitCode != 3 ? $"系統管理員權限的程式異常結束（代碼 {run.ExitCode}），沒有刪除任何東西。"
                   : null;
        }
        if (note is not null && Visible) ShowNotice(note);
    }
}
