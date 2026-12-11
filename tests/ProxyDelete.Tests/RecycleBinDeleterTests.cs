namespace ProxyDelete.Tests;

public sealed class RecycleBinDeleterTests : IDisposable
{
    private readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    [Fact]
    public void Delete_File_GoesAway()
    {
        var f = tmp.File("a.txt");
        Assert.Equal(DeleteStatus.Deleted, RecycleBinDeleter.Delete(f).Status);
        Assert.False(File.Exists(f));
    }

    [Fact]
    public void Delete_Missing_ReportsMissing()
        => Assert.Equal(DeleteStatus.Missing, RecycleBinDeleter.Delete(Path.Combine(tmp.Path, "nope")).Status);

    [Fact]
    public void Delete_ChinesePath_Works()
    {
        var d = tmp.Dir("測試 資料夾");
        tmp.File(@"測試 資料夾\報告.txt");
        Assert.Equal(DeleteStatus.Deleted, RecycleBinDeleter.Delete(d).Status);
        Assert.False(Directory.Exists(d));
    }

    [Fact]
    public void Delete_LockedFile_FailsWithMessage()
    {
        var f = tmp.File("locked.txt");
        using var h = Holder.Start("hold", f);
        var r = RecycleBinDeleter.Delete(f);
        Assert.Equal(DeleteStatus.Failed, r.Status);
        Assert.False(string.IsNullOrWhiteSpace(r.Error));
        Assert.True(File.Exists(f));
    }

    // Spec asks to verify: with one file inside held open, the whole folder stays put.
    [Fact]
    public void Delete_FolderWithLockedFile_LeavesEverythingInPlace()
    {
        var d = tmp.Dir("f");
        var a = tmp.File(@"f\a.txt");
        var b = tmp.File(@"f\b.txt");
        using var h = Holder.Start("hold", b);
        Assert.Equal(DeleteStatus.Failed, RecycleBinDeleter.Delete(d).Status);
        Assert.True(File.Exists(a));
        Assert.True(File.Exists(b));
    }
}

public sealed class RecycleBinDeleterReviewTests : IDisposable
{
    private readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    // Review 06: "cannot look" is not "not there".
    [Fact]
    public void AccessDeniedPath_IsNotReportedAsMissing()
    {
        var dir = tmp.Dir("locked-down");
        var f = tmp.File(@"locked-down\secret.txt");
        Icacls($"\"{f}\" /inheritance:r /deny *S-1-1-0:(F)");
        Icacls($"\"{dir}\" /deny *S-1-1-0:(RD)");
        try
        {
            var r = RecycleBinDeleter.Delete(f);
            Assert.Equal(DeleteStatus.Failed, r.Status);
            Assert.False(string.IsNullOrEmpty(r.Error));
        }
        finally
        {
            Icacls($"\"{dir}\" /remove:d *S-1-1-0");
            Icacls($"\"{f}\" /reset");
        }
    }

    private static void Icacls(string args)
    {
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("icacls", args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    // Review 15: Win32 would trim the trailing dot and act on a different file.
    [Fact]
    public void NameWindowsWouldReinterpret_IsRefused_AndOtherFileUntouched()
    {
        var other = tmp.File("report");
        var r = RecycleBinDeleter.Delete(other + ".");
        Assert.Equal(DeleteStatus.Refused, r.Status);
        Assert.True(File.Exists(other));
    }

    // Review 16: SHFileOperation's own codes are not Win32 codes.
    [Fact]
    public void ShellCodes_AreTranslated()
    {
        Assert.Contains("權限不足", RecycleBinDeleter.DescribeShellError(0x78));
        Assert.Contains("路徑太長", RecycleBinDeleter.DescribeShellError(0x79));
        Assert.DoesNotContain("0x20", RecycleBinDeleter.DescribeShellError(0x20).Split('（')[0]);
    }

    [Fact]
    public void Aborted_DoesNotClaimTheUserCancelled_WhenShellAlsoFailed()
    {
        var f = tmp.File("a.txt");
        var r = RecycleBinDeleter.Delete(f, _ => (0x78, true));
        Assert.Equal(DeleteStatus.Cancelled, r.Status);
        Assert.Contains("權限不足", r.Error);
    }

    // Review 07: a folder that lost some files but not all must say so.
    [Fact]
    public void FolderPartlyDeleted_IsReported()
    {
        var d = tmp.Dir("d");
        var a = tmp.File(@"d\a.txt");
        tmp.File(@"d\b.txt");
        tmp.File(@"d\sub\c.txt");
        var r = RecycleBinDeleter.Delete(d, _ => { File.Delete(a); return (0x20, false); });
        Assert.Equal(DeleteStatus.Failed, r.Status);
        Assert.Contains("已經被刪掉一部分", r.Error);
        Assert.Contains("3", r.Error);
        Assert.Contains("2", r.Error);
    }

    [Fact]
    public void FolderUntouched_HasNoPartialWarning()
    {
        var d = tmp.Dir("d");
        tmp.File(@"d\a.txt");
        var r = RecycleBinDeleter.Delete(d, _ => (0x20, false));
        Assert.DoesNotContain("一部分", r.Error);
    }
}

public sealed class DeleteSessionPathTests : IDisposable
{
    private readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    // Review 15: targets are kept exactly as given; only identical strings are merged.
    [Fact]
    public void Targets_KeptAsGiven()
    {
        var f = tmp.File("A.txt");
        using var h = Holder.Start("hold", f);
        var s = new DeleteSession([f, f, f.ToLowerInvariant()], new NoPrompts());
        s.DeleteAll();
        Assert.Equal([f, f.ToLowerInvariant()], s.Remaining);
    }

    private sealed class NoPrompts : IPrompts
    {
        public bool ConfirmForceKill(LockingProcess p) => false;
        public bool ConfirmKillExplorer() => false;
    }
}

public sealed class RecycleBinDeleterShortNameTests : IDisposable
{
    private readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern uint GetShortPathNameW(string longPath, System.Text.StringBuilder shortPath, uint size);

    // Found by hand: %TEMP% often contains 8.3 names (HANHON~1); those are valid, not reinterpreted.
    [Fact]
    public void ShortNamePath_IsDeleted()
    {
        var f = tmp.File(@"a long folder name\a.txt");
        var sb = new System.Text.StringBuilder(1024);
        Assert.NotEqual(0u, GetShortPathNameW(f, sb, (uint)sb.Capacity));
        var shortPath = sb.ToString();
        if (shortPath == f) return;   // 8.3 names are disabled on this volume: nothing to check
        Assert.Equal(DeleteStatus.Deleted, RecycleBinDeleter.Delete(shortPath).Status);
        Assert.False(File.Exists(f));
    }
}

public sealed class RecycleBinDeleterRound2Tests : IDisposable
{
    private readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    // Review 2-10: deleting page.html must not also take page_files along.
    [Fact]
    public void ConnectedFilesFolder_IsNotDeletedAlong()
    {
        var html = tmp.File("page.html", "<html></html>");
        var files = tmp.Dir("page_files");
        tmp.File(@"page_files\style.css");
        Assert.Equal(DeleteStatus.Deleted, RecycleBinDeleter.Delete(html).Status);
        Assert.True(Directory.Exists(files));
    }

    // Review 2-12: documented shell codes keep their own meaning.
    [Theory]
    [InlineData(0x71)] [InlineData(0x76)] [InlineData(0x85)] [InlineData(0x10000)]
    public void DocumentedShellCodes_AreNotWin32Messages(int code)
        => Assert.DoesNotContain(new System.ComponentModel.Win32Exception(code).Message, RecycleBinDeleter.DescribeShellError(code));

    [Fact]
    public void AbortedWithCode_DoesNotGuessAtPermanentDelete()
    {
        var f = tmp.File("a.txt");
        var r = RecycleBinDeleter.Delete(f, _ => (0x78, true));
        Assert.DoesNotContain("永久刪除", r.Error);
        Assert.Contains("權限不足", r.Error);
    }

    // Review 2-04: unknown counts never show up as numbers.
    [Theory]
    [InlineData(5, -1)] [InlineData(-1, 3)]
    public void PartialNote_UnknownCount_SaysCannotTell(int before, int after)
    {
        var note = RecycleBinDeleter.PartialNote(before, after);
        Assert.Contains("無法確認", note);
        Assert.DoesNotContain("-1", note);
    }

    [Fact] public void PartialNote_Fewer_SaysPartly() => Assert.Contains("已經被刪掉一部分", RecycleBinDeleter.PartialNote(5, 3));
    [Fact] public void PartialNote_Same_SaysNothing() => Assert.Equal("", RecycleBinDeleter.PartialNote(3, 3));

    // Review 2-04: removing only an (empty) subfolder counts as partly deleted.
    [Fact]
    public void OnlyEmptySubfolderGone_IsReported()
    {
        var d = tmp.Dir("d");
        tmp.File(@"d\a.txt");
        var sub = tmp.Dir(@"d\empty");
        var r = RecycleBinDeleter.Delete(d, _ => { Directory.Delete(sub); return (0x20, false); });
        Assert.Contains("已經被刪掉一部分", r.Error);
    }

    // Review 2-03: a name Windows would reinterpret is refused, not "failed".
    [Fact]
    public void ReinterpretedName_IsRefused()
        => Assert.Equal(DeleteStatus.Refused, RecycleBinDeleter.Delete(tmp.File("x") + ".").Status);
}

public sealed class RecycleBinDeleterRound3Tests : IDisposable
{
    private readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    // Review 3-08: a removed junction (the link itself) counts as a removed entry.
    [Fact]
    public void RemovedJunction_IsReportedAsPartial()
    {
        using var other = new TempDir();
        var d = tmp.Dir("d");
        tmp.File(@"d\a.txt");
        var j = Path.Combine(d, "j");
        System.Diagnostics.Process.Start("cmd", $"/c mklink /J \"{j}\" \"{other.Path}\"")!.WaitForExit();
        var r = RecycleBinDeleter.Delete(d, _ => { Directory.Delete(j); return (0x20, false); });
        Assert.Contains("已經被刪掉一部分", r.Error);
    }

    // Review 3-08: a subtree we cannot list makes the count unknown, not "complete".
    [Fact]
    public void UnlistableSubfolder_MakesCountUnknown()
    {
        var d = tmp.Dir("d");
        var sub = tmp.Dir(@"d\sub");
        tmp.File(@"d\sub\x.txt");
        Icacls($"\"{sub}\" /deny *S-1-1-0:(RD)");
        try
        {
            var r = RecycleBinDeleter.Delete(d, _ => (0x20, false));
            Assert.Contains("無法確認", r.Error);
        }
        finally { Icacls($"\"{sub}\" /remove:d *S-1-1-0"); }
    }

    // Review 3-10: neutral abort text, distinct meanings, original code kept.
    [Fact]
    public void ZeroCodeAbort_DoesNotGuess()
        => Assert.DoesNotContain("永久刪除", RecycleBinDeleter.Delete(tmp.File("a.txt"), _ => (0, true)).Error);

    [Theory]
    [InlineData(0x72, 0x7A)] [InlineData(0x76, 0x7D)] [InlineData(0x82, 0x84)]
    public void DifferentCodes_HaveDifferentText(int a, int b)
        => Assert.NotEqual(RecycleBinDeleter.DescribeShellError(a), RecycleBinDeleter.DescribeShellError(b));

    [Fact]
    public void ShellText_KeepsTheCode() => Assert.Contains("0x78", RecycleBinDeleter.DescribeShellError(0x78));

    private static void Icacls(string args)
    {
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("icacls", args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }
}

public sealed class RecycleBinDeleterRound4Tests : IDisposable
{
    private readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    // Review 4-06: a selected junction is one item; what it points to is not counted.
    [Fact]
    public void SelectedJunction_IsNotEntered()
    {
        using var other = new TempDir();
        var inside = other.File("big.txt");
        other.File("more.txt");
        var j = Path.Combine(tmp.Path, "j");
        System.Diagnostics.Process.Start("cmd", $"/c mklink /J \"{j}\" \"{other.Path}\"")!.WaitForExit();
        var r = RecycleBinDeleter.Delete(j, _ => { File.Delete(inside); return (0x20, false); });
        Assert.DoesNotContain("一部分", r.Error);
    }
}
