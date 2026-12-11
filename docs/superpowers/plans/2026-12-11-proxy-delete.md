# 代理刪除（ProxyDelete）實作計畫

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 做一個右鍵選單「代理刪除」：刪得掉就放進資源回收筒，刪不掉就列出佔住它的程式，讓使用者選擇結束那些程式後再刪。

**Architecture:** 只有一個 WinForms exe。它用登錄檔把自己登記到右鍵選單，用 Restart Manager 和系統 handle 清單查出佔用的程式，用 `SHFileOperation` 把東西放進資源回收筒。刪除流程寫在 `DeleteSession` 裡，跟畫面分開，所以可以用整合測試搭配真的程式來測。

**Tech Stack:** .NET 10、C#、WinForms、xUnit、P/Invoke（`rstrtmgr.dll`、`ntdll.dll`、`kernel32.dll`、`shell32.dll`、`user32.dll`、`advapi32.dll`）

**Spec:** `docs/superpowers/specs/2026-12-11-proxy-delete-design.md`

## Global Constraints

- 目標框架：`net10.0-windows`；輸出依賴已安裝的 .NET runtime；`Nullable` 開啟。
- exe 檔名：`ProxyDelete.exe`；選單文字：`代理刪除`；畫面文字一律用繁體中文。
- 右鍵選單登記在 `HKCU\Software\Classes\AllFilesystemObjects\shell\ProxyDelete`，`MultiSelectModel` = `Player`。
- 刪除一律放進資源回收筒；沒有資源回收筒的位置要讓使用者先確認，才能永久刪除。
- 查 handle 時跳過的程式：Idle（PID 0）、System（PID 4）、`Registry`、`smss`、`csrss`、`wininit`、`winlogon`、`lsass`、`LsaIso`、`services`、`MsMpEng`、`NisSrv`、`MpDefenderCoreService`、`MsSense`、名稱開頭是 `Sense` 的程式，還有受保護的程序（PPL）。跳過的意思是不對它們呼叫要 `PROCESS_DUP_HANDLE` 權限的 `OpenProcess`。
- 結束程式時，先送 `WM_CLOSE`，最多等 5 秒；explorer.exe 不送 `WM_CLOSE`。
- 程式一啟動就把工作目錄改到 exe 所在的資料夾；查到的結果要排除自己的 PID。
- 輸出位置：`F:\CodingTest\del-agent\publish\`。
- 不 commit：這個資料夾不是 git repo，使用者也沒要求 commit。

## Review Focus

1. **路徑含中文或空白**，例如 `測試 資料夾\報告.txt`：右鍵傳進來、透過 pipe 轉交、查 handle、刪除，每一步都要正常。測試放在 Task 4 和 Task 8。
2. **查到之後、結束之前，程式已經自己結束，或 PID 已經被別的程式拿去用**：不能結束到別的程式，已經結束的視為成功。測試放在 Task 6。
3. **資料夾裡有 junction 指向別的地方**：列舉檔案時不能跟著 junction 走進去。不然可能把整個 `C:\` 都登記進 Restart Manager，也可能無限循環。測試放在 Task 5。
4. **資料夾裡有隱藏檔或系統檔**：.NET 的 `EnumerationOptions` 預設會跳過隱藏檔和系統檔，佔住的檔案如果是隱藏檔就會漏掉。測試放在 Task 5。
5. **資料夾很深，完整路徑超過 260 個字元**：查佔用不能出錯，也要找得到深層被佔住的檔案。測試放在 Task 4。

---

## 檔案結構

```
ProxyDelete.slnx
src/ProxyDelete/
  ProxyDelete.csproj        WinExe，net10.0-windows，UseWindowsForms，PerMonitorV2
  Program.cs                解析參數，串起整個流程（Task 10）
  PathMatch.cs              路徑正規化與比對（Task 1）
  ContextMenuRegistrar.cs   右鍵選單登記和移除（Task 2）
  RecycleBinDeleter.cs      放進資源回收筒（Task 3）
  SensitiveProcesses.cs     要跳過的程式清單、PPL 判斷（Task 4）
  HandleProbe.cs            列出系統 handle，比對路徑（Task 4）
  ImageProbe.cs             找出 exe 放在目標資料夾裡的程式（Task 4）
  RestartManagerProbe.cs    Restart Manager 查詢（Task 5）
  LockFinder.cs             合併查詢結果，判斷能不能結束（Task 5）
  LockingProcess.cs         查詢結果的資料型別（Task 5）
  ProcessEnder.cs           正常關閉或強制結束程式（Task 6）
  ExplorerRestarter.cs      確保檔案總管有在執行（Task 6）
  DeleteSession.cs          刪除、查佔用、結束程式、重試的流程（Task 7）
  PathCollector.cs          多選時合併成一個程式處理（Task 8）
  Elevation.cs              提權、偵錯權限、路徑暫存檔（Task 9）
  LockForm.cs               視窗（Task 10）
tests/LockHolder/
  LockHolder.csproj         測試用小程式：佔住檔案、停在資料夾、開視窗
  Program.cs
tests/ProxyDelete.Tests/
  ProxyDelete.Tests.csproj  xUnit，參考 ProxyDelete 和 LockHolder
  Holder.cs                 啟動 LockHolder 並等它準備好的測試輔助類別
  TempDir.cs                建立暫存資料夾，結束時清掉
  *Tests.cs                 每個元件一個測試檔
```

P/Invoke 宣告放在使用它的那個檔案裡，宣告成 `private static extern`，不另外建 `Native` 資料夾。

---

### Task 1: 建立方案和 PathMatch

**Files:**
- Create: `ProxyDelete.slnx`、`src/ProxyDelete/ProxyDelete.csproj`、`src/ProxyDelete/PathMatch.cs`
- Create: `tests/ProxyDelete.Tests/ProxyDelete.Tests.csproj`、`tests/ProxyDelete.Tests/TempDir.cs`
- Test: `tests/ProxyDelete.Tests/PathMatchTests.cs`

**Interfaces:**
- Produces:
  - `public static string PathMatch.Normalize(string path)`：轉成完整路徑；去掉 `\\?\`，把 `\\?\UNC\` 換成 `\\`；去掉結尾的 `\`，但磁碟根目錄（例如 `C:\`）保留。
  - `public static bool PathMatch.IsSameOrUnder(string candidate, string target)`：兩邊先正規化，再比對。不分大小寫；candidate 等於 target，或以 `target + "\"` 開頭時回傳 true。
  - `public sealed class TempDir : IDisposable { public string Path; public string File(string relative, string content = "x"); public string Dir(string relative); }`：在 `%TEMP%\ProxyDeleteTests\<guid>` 底下建立暫存資料夾；`Dispose` 時刪除資料夾，失敗也不丟例外。

- [ ] **Step 1: 建立方案和專案**

```bash
cd /f/CodingTest/del-agent
dotnet new sln -n ProxyDelete
dotnet new winforms -n ProxyDelete -o src/ProxyDelete -f net10.0
dotnet new xunit -n ProxyDelete.Tests -o tests/ProxyDelete.Tests -f net10.0
dotnet sln add src/ProxyDelete tests/ProxyDelete.Tests
dotnet add tests/ProxyDelete.Tests reference src/ProxyDelete
```

把 `src/ProxyDelete/ProxyDelete.csproj` 改成：`OutputType` = `WinExe`、`TargetFramework` = `net10.0-windows`、`UseWindowsForms` = `true`、`Nullable` = `enable`、`AllowUnsafeBlocks` = `true`、`ApplicationHighDpiMode` = `PerMonitorV2`、`AssemblyName` = `ProxyDelete`。測試專案的 `TargetFramework` 改成 `net10.0-windows`。刪掉範本產生的 `Form1.cs` 和 `Form1.Designer.cs`。`Program.cs` 暫時改成空的 `Main`，Task 10 再填。

- [ ] **Step 2: 寫會失敗的測試**

```csharp
[Theory]
[InlineData(@"C:\a\b.txt", @"C:\a", true)]
[InlineData(@"c:\A\B.TXT", @"C:\a\", true)]
[InlineData(@"C:\a", @"C:\a", true)]
[InlineData(@"C:\ab\c.txt", @"C:\a", false)]   // 只是開頭字母相同，不算在底下
[InlineData(@"\\?\C:\a\b.txt", @"C:\a", true)]
[InlineData(@"\\?\UNC\srv\share\x", @"\\srv\share", true)]
[InlineData(@"C:\測試 資料夾\報告.txt", @"C:\測試 資料夾", true)]
public void IsSameOrUnder_Matches(string candidate, string target, bool expected)
    => Assert.Equal(expected, PathMatch.IsSameOrUnder(candidate, target));

[Fact] public void Normalize_KeepsDriveRoot() => Assert.Equal(@"C:\", PathMatch.Normalize(@"C:\"));
```

- [ ] **Step 3: 執行，確認失敗**

Run: `dotnet test --filter PathMatchTests`
Expected: 編譯失敗，訊息是 `PathMatch` 不存在。

- [ ] **Step 4: 實作 `PathMatch` 和 `TempDir`**

- [ ] **Step 5: 執行，確認通過**

Run: `dotnet test --filter PathMatchTests`
Expected: 8 個測試全部 PASS。

---

### Task 2: 右鍵選單的登記和移除

**Files:**
- Create: `src/ProxyDelete/ContextMenuRegistrar.cs`
- Test: `tests/ProxyDelete.Tests/ContextMenuRegistrarTests.cs`

**Interfaces:**
- Produces:
  - `public const string ContextMenuRegistrar.VerbKeyPath = @"AllFilesystemObjects\shell\ProxyDelete";`
  - `public static void ContextMenuRegistrar.Install(RegistryKey classesRoot, string exePath)`
  - `public static void ContextMenuRegistrar.Uninstall(RegistryKey classesRoot)`：key 不存在時什麼都不做。
  - 正式執行時，`classesRoot` 傳 `Registry.CurrentUser.CreateSubKey(@"Software\Classes")`。測試時傳一個暫時的 key，不要碰真正的右鍵選單。

- [ ] **Step 1: 寫會失敗的測試**

測試的 root 用 `HKCU\Software\ProxyDeleteTests\<guid>`，測完刪掉整個 `<guid>`。

```csharp
[Fact]
public void Install_WritesVerb()
{
    ContextMenuRegistrar.Install(root, @"C:\x y\ProxyDelete.exe");
    using var verb = root.OpenSubKey(ContextMenuRegistrar.VerbKeyPath)!;
    Assert.Equal("代理刪除", verb.GetValue(""));
    Assert.Equal("\"C:\\x y\\ProxyDelete.exe\",0", verb.GetValue("Icon"));
    Assert.Equal("Player", verb.GetValue("MultiSelectModel"));
    using var cmd = verb.OpenSubKey("command")!;
    Assert.Equal("\"C:\\x y\\ProxyDelete.exe\" \"%1\"", cmd.GetValue(""));
}

[Fact]
public void Uninstall_RemovesVerb_AndIsSafeTwice()
{
    ContextMenuRegistrar.Install(root, @"C:\p.exe");
    ContextMenuRegistrar.Uninstall(root);
    ContextMenuRegistrar.Uninstall(root);
    Assert.Null(root.OpenSubKey(ContextMenuRegistrar.VerbKeyPath));
}
```

- [ ] **Step 2: 執行，確認失敗**

Run: `dotnet test --filter ContextMenuRegistrarTests`
Expected: 編譯失敗，訊息是 `ContextMenuRegistrar` 不存在。

- [ ] **Step 3: 實作 `ContextMenuRegistrar`**

`Uninstall` 用 `DeleteSubKeyTree(VerbKeyPath, throwOnMissingSubKey: false)`。

- [ ] **Step 4: 執行，確認通過**

Run: `dotnet test --filter ContextMenuRegistrarTests`
Expected: 2 個測試 PASS。

---

### Task 3: 放進資源回收筒，以及 LockHolder 測試程式

**Files:**
- Create: `src/ProxyDelete/RecycleBinDeleter.cs`
- Create: `tests/LockHolder/LockHolder.csproj`、`tests/LockHolder/Program.cs`、`tests/ProxyDelete.Tests/Holder.cs`
- Test: `tests/ProxyDelete.Tests/RecycleBinDeleterTests.cs`

**Interfaces:**
- Produces:
  - `public enum DeleteStatus { Deleted, Missing, Cancelled, Failed }`
  - `public sealed record DeleteResult(DeleteStatus Status, string? Error);`
  - `public static DeleteResult RecycleBinDeleter.Delete(string path)`：
    - 項目本來就不存在：回傳 `Missing`，呼叫端當作成功。
    - 成功放進資源回收筒：回傳 `Deleted`。
    - 使用者在 Windows 的「永久刪除？」確認視窗按了否：回傳 `Cancelled`。
    - 其他情況：回傳 `Failed`，`Error` 是 Windows 的錯誤說明，用 `new Win32Exception(code).Message` 取得。
  - LockHolder 的指令（啟動並準備好之後，在 stdout 印出一行 `READY`，然後一直等到被結束）：
    - `hold <path>`：用 `FileShare.None` 開啟檔案。
    - `cwd <dir>`：把工作目錄設成 `dir`。
    - `window <path> [--ignore-close]`：用 `FileShare.None` 開啟檔案，並顯示一個 WinForms 視窗。收到關閉要求時，有 `--ignore-close` 就取消關閉，沒有就結束程式。
  - `public sealed class Holder : IDisposable { public static Holder Start(params string[] args); public int Pid; public DateTime StartTimeUtc; public bool HasExited; public bool WaitForExit(int ms); }`：用 `dotnet LockHolder.dll <args>` 啟動，最多等 10 秒讀到 `READY`；`Dispose` 時把程式整棵結束（`Kill(entireProcessTree: true)`）。

- [ ] **Step 1: 建立 LockHolder 專案**

```bash
dotnet new console -n LockHolder -o tests/LockHolder -f net10.0
dotnet sln add tests/LockHolder
dotnet add tests/ProxyDelete.Tests reference tests/LockHolder
```

把 LockHolder 改成 `net10.0-windows`，並設定 `UseWindowsForms` = `true`。`OutputType` 維持 `Exe`，這樣才讀得到 stdout。

- [ ] **Step 2: 寫會失敗的測試**

```csharp
[Fact] public void Delete_File_GoesAway()          { var f = tmp.File("a.txt"); Assert.Equal(DeleteStatus.Deleted, RecycleBinDeleter.Delete(f).Status); Assert.False(File.Exists(f)); }
[Fact] public void Delete_Missing_ReportsMissing() => Assert.Equal(DeleteStatus.Missing, RecycleBinDeleter.Delete(Path.Combine(tmp.Path, "nope")).Status);
[Fact] public void Delete_ChinesePath_Works()      { var d = tmp.Dir("測試 資料夾"); tmp.File(@"測試 資料夾\報告.txt"); Assert.Equal(DeleteStatus.Deleted, RecycleBinDeleter.Delete(d).Status); }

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

// 規格要求實測：資料夾裡有一個檔案被佔住時，整個資料夾都不能動
[Fact]
public void Delete_FolderWithLockedFile_LeavesEverythingInPlace()
{
    var d = tmp.Dir("f"); var a = tmp.File(@"f\a.txt"); var b = tmp.File(@"f\b.txt");
    using var h = Holder.Start("hold", b);
    Assert.Equal(DeleteStatus.Failed, RecycleBinDeleter.Delete(d).Status);
    Assert.True(File.Exists(a)); Assert.True(File.Exists(b));
}
```

- [ ] **Step 3: 執行，確認失敗**

Run: `dotnet test --filter RecycleBinDeleterTests`
Expected: 編譯失敗，訊息是 `RecycleBinDeleter` 不存在。

- [ ] **Step 4: 實作 `RecycleBinDeleter.Delete`、LockHolder 和 `Holder`**

- 呼叫 `SHFileOperationW`，`wFunc` = `FO_DELETE`。
- `fFlags` = `FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT | FOF_WANTNUKEWARNING`。其中 `FOF_WANTNUKEWARNING` 讓 Windows 在無法放進資源回收筒時，自己跳出「永久刪除？」的確認視窗。
- `pFrom` 的結尾要有兩個 `\0`。
- 判斷結果：
  - `fAnyOperationsAborted` 是 true：回傳 `Cancelled`。
  - 回傳值是 0，而且路徑已經不存在：回傳 `Deleted`。
  - 其他情況：回傳 `Failed`。

- [ ] **Step 5: 執行，確認通過**

Run: `dotnet test --filter RecycleBinDeleterTests`
Expected: 5 個測試 PASS。

如果 `Delete_FolderWithLockedFile_LeavesEverythingInPlace` 失敗，代表資料夾可能只被刪掉一部分。這時先停下來回報，不要改測試；規格要求在這種情況下，視窗要列出哪些已經刪掉、哪些還在，所以設計要跟著改。

---

### Task 4: 查 handle、要跳過的程式、exe 位置

**Files:**
- Create: `src/ProxyDelete/SensitiveProcesses.cs`、`src/ProxyDelete/HandleProbe.cs`、`src/ProxyDelete/ImageProbe.cs`
- Test: `tests/ProxyDelete.Tests/HandleProbeTests.cs`、`tests/ProxyDelete.Tests/SensitiveProcessesTests.cs`

**Interfaces:**
- Consumes: `PathMatch.IsSameOrUnder`、`Holder`、`TempDir`
- Produces:
  - `public sealed record ProbeHit(int Pid, string HeldPath);`：`HeldPath` 是正規化過、被佔住的實際路徑。
  - `public static bool SensitiveProcesses.ShouldSkip(int pid, string processName)`：`processName` 的格式跟 `Process.ProcessName` 一樣，不含 `.exe`，比對時不分大小寫。
  - `public static bool SensitiveProcesses.IsProtected(int pid)`：只用 `PROCESS_QUERY_LIMITED_INFORMATION` 開啟程式，再用 `GetProcessInformation(ProcessProtectionLevelInfo)` 判斷。開不了或查不到時回傳 false。
  - `public static IReadOnlyList<ProbeHit> HandleProbe.Find(IReadOnlyList<string> targets)`
  - `public static IReadOnlyList<ProbeHit> ImageProbe.Find(IReadOnlyList<string> targets)`：找出 exe 放在目標底下的程式，用 `QueryFullProcessImageNameW` 取得 exe 路徑。

- [ ] **Step 1: 寫會失敗的測試**

```csharp
[Theory]
[InlineData(4, "System", true)] [InlineData(0, "Idle", true)]
[InlineData(100, "lsass", true)] [InlineData(100, "LSASS", true)] [InlineData(100, "csrss", true)]
[InlineData(100, "MsMpEng", true)] [InlineData(100, "SenseNdr", true)] [InlineData(100, "MsSense", true)]
[InlineData(100, "EXCEL", false)] [InlineData(100, "cmd", false)] [InlineData(100, "explorer", false)]
public void ShouldSkip(int pid, string name, bool expected) => Assert.Equal(expected, SensitiveProcesses.ShouldSkip(pid, name));

[Fact] public void Find_LockedFile()        { var f = tmp.File("a.txt"); using var h = Holder.Start("hold", f); Assert.Contains(HandleProbe.Find([f]), x => x.Pid == h.Pid); }
[Fact] public void Find_FileInsideFolder()  { var d = tmp.Dir("d"); var f = tmp.File(@"d\sub\a.txt"); using var h = Holder.Start("hold", f);
                                              var hit = Assert.Single(HandleProbe.Find([d]), x => x.Pid == h.Pid); Assert.Equal(PathMatch.Normalize(f), hit.HeldPath, ignoreCase: true); }
[Fact] public void Find_ProcessStandingInFolder() { var d = tmp.Dir("d"); using var h = Holder.Start("cwd", d); Assert.Contains(HandleProbe.Find([d]), x => x.Pid == h.Pid); }
[Fact] public void Find_ChinesePath()       { var f = tmp.File(@"測試 資料夾\報告.txt"); using var h = Holder.Start("hold", f); Assert.Contains(HandleProbe.Find([f]), x => x.Pid == h.Pid); }
[Fact] public void Find_DeepPathOver260()   { var rel = string.Join('\\', Enumerable.Repeat(new string('d', 40), 8)) + @"\a.txt"; var f = tmp.File(rel);
                                              using var h = Holder.Start("hold", f); Assert.Contains(HandleProbe.Find([tmp.Path]), x => x.Pid == h.Pid); }
[Fact] public void Find_ExcludesSelf()      { var f = tmp.File("a.txt"); using var s = File.Open(f, FileMode.Open, FileAccess.Read, FileShare.None);
                                              Assert.DoesNotContain(HandleProbe.Find([f]), x => x.Pid == Environment.ProcessId); }
[Fact] public void Find_UnlockedFile_Empty() { var f = tmp.File("a.txt"); Assert.Empty(HandleProbe.Find([f])); }
[Fact] public void Find_UnderOneSecondish() { var f = tmp.File("a.txt"); var sw = Stopwatch.StartNew(); HandleProbe.Find([f]); Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), sw.Elapsed.ToString()); }
```

`Find_DeepPathOver260` 會用到超過 260 個字元的路徑，所以 `TempDir.File` 要能建立長路徑。.NET 本身支援長路徑，不需要額外處理。

- [ ] **Step 2: 執行，確認失敗**

Run: `dotnet test --filter "HandleProbeTests|SensitiveProcessesTests"`
Expected: 編譯失敗，訊息是型別不存在。

- [ ] **Step 3: 實作 `SensitiveProcesses`**

固定的名單照 Global Constraints，比對時不分大小寫。PID 0 和 4 一律跳過。另外，名稱開頭是 `Sense` 的程式也要跳過。

- [ ] **Step 4: 實作 `HandleProbe.Find`**

這段的做法沒辦法從函式簽章看出來，所以寫在這裡：

```
1. 呼叫 NtQuerySystemInformation(SystemExtendedHandleInformation = 64)。
   如果回傳 STATUS_INFO_LENGTH_MISMATCH (0xC0000004)，就把緩衝區加倍再試。
   緩衝區的格式：
     開頭：NumberOfHandles (nuint)、Reserved (nuint)
     每一筆：Object (nint)、UniqueProcessId (nuint)、HandleValue (nuint)、
             GrantedAccess (uint)、CreatorBackTraceIndex (ushort)、ObjectTypeIndex (ushort)、
             HandleAttributes (uint)、Reserved (uint)
     在 x64 上每筆 40 bytes。
2. 找出「檔案」這種 handle 的類型編號：
   自己先開一個暫存檔，在清單裡找到自己這個 PID 和這個 handle 值的那一筆，
   讀出它的 ObjectTypeIndex。
3. 用 Process.GetProcesses() 建立 PID 對應程式名稱的表。
   下面這些 PID 不處理：
     - 自己的 PID
     - SensitiveProcesses.ShouldSkip 回傳 true 的
     - SensitiveProcesses.IsProtected 回傳 true 的
4. 只處理 ObjectTypeIndex 等於檔案類型的 handle：
   - 每個 PID 只呼叫一次 OpenProcess(PROCESS_DUP_HANDLE) 並把結果記下來；開不了就跳過那個 PID。
   - DuplicateHandle 到自己這個程式，用 DUPLICATE_SAME_ACCESS。
   - GetFileType(dup) 不是 FILE_TYPE_DISK (1) 的就跳過。這一步是為了避開 named pipe。
   - 用 GetFinalPathNameByHandleW(dup, FILE_NAME_NORMALIZED | VOLUME_NAME_DOS) 取得路徑。
     這個呼叫要放在一條專用的背景執行緒上，每次最多等 500 ms：
     逾時就放棄那條執行緒，改開一條新的繼續處理。
   - 路徑跟任一個目標比對 PathMatch.IsSameOrUnder 成立，就記成 ProbeHit。
   - 最後關閉 dup。
5. 同一個 (Pid, HeldPath) 只回傳一次。
```

- [ ] **Step 5: 實作 `ImageProbe.Find`**

對每個不在跳過名單裡的程式，用 `PROCESS_QUERY_LIMITED_INFORMATION` 開啟，再呼叫 `QueryFullProcessImageNameW`。exe 路徑在目標底下的，就記成 `ProbeHit(pid, exe 路徑)`。

測試：

```csharp
[Fact] public void ImageProbe_FindsExeRunningFromFolder()
{   // 把 LockHolder 的輸出資料夾整個複製到 tmp\bin，然後從那裡啟動 LockHolder.exe cwd C:\
    using var h = Holder.StartCopiedExe(tmp.Dir("bin"), "cwd", @"C:\");
    Assert.Contains(ImageProbe.Find([tmp.Path]), x => x.Pid == h.Pid);
}
```

`Holder.StartCopiedExe(string destDir, params string[] args)` 也加在 `Holder.cs` 裡。它會把 `LockHolder.dll` 所在資料夾的全部檔案複製到 `destDir`，然後直接執行 `destDir\LockHolder.exe`。

- [ ] **Step 6: 執行，確認通過**

Run: `dotnet test --filter "HandleProbeTests|SensitiveProcessesTests"`
Expected: 全部 PASS，`Find_UnderOneSecondish` 在 3 秒內完成。

---

### Task 5: Restart Manager 和 LockFinder

**Files:**
- Create: `src/ProxyDelete/RestartManagerProbe.cs`、`src/ProxyDelete/LockingProcess.cs`、`src/ProxyDelete/LockFinder.cs`
- Test: `tests/ProxyDelete.Tests/LockFinderTests.cs`

**Interfaces:**
- Consumes: `HandleProbe.Find`、`ImageProbe.Find`、`SensitiveProcesses`、`PathMatch`
- Produces:
  - `public sealed record RmHit(int Pid, DateTime StartTimeUtc, string AppName, string? ServiceName, int AppType, string Target);`：`Target` 是使用者選的那個項目。
  - `public const int RestartManagerProbe.MaxFilesPerFolder = 5000;`
  - `public static IReadOnlyList<RmHit> RestartManagerProbe.Find(IReadOnlyList<string> targets)`
  - `public static IReadOnlyList<string> RestartManagerProbe.ListFiles(string folder, int max)`：列出資料夾裡的檔案。不進入 reparse point（junction、symlink），但要包含隱藏檔和系統檔。超過 `max` 個時回傳空清單，表示這個資料夾不交給 Restart Manager 處理。
  - `public enum Killability { Allowed, Kernel, Service, Protected, Critical, Denied }`
  - `public sealed record LockingProcess(int Pid, DateTime StartTimeUtc, string ProcessName, string DisplayName, string? ImagePath, IReadOnlyList<string> HeldPaths, Killability Killability, string? Reason);`
    - `ProcessName` 含 `.exe`，例如 `EXCEL.EXE`。
    - `HeldPaths` 至少有一筆。
    - `Reason` 是畫面上顯示的中文說明；`Killability` 是 `Allowed` 時，`Reason` 是 null。
  - `public static IReadOnlyList<LockingProcess> LockFinder.Find(IReadOnlyList<string> targets)`

- [ ] **Step 1: 寫會失敗的測試**

```csharp
[Fact] public void Rm_FindsHolderOfFile() { var f = tmp.File("a.txt"); using var h = Holder.Start("hold", f); Assert.Contains(RestartManagerProbe.Find([f]), x => x.Pid == h.Pid); }

[Fact] public void ListFiles_IncludesHiddenAndSystem()
{ var f = tmp.File(@"d\h.txt"); File.SetAttributes(f, FileAttributes.Hidden | FileAttributes.System);
  Assert.Contains(RestartManagerProbe.ListFiles(tmp.Path, 100), x => x.EndsWith("h.txt")); }

[Fact] public void ListFiles_DoesNotFollowJunction()
{ using var other = new TempDir(); other.File("outside.txt");
  // symlink 需要額外權限，所以改用 junction
  Process.Start("cmd", $"/c mklink /J \"{Path.Combine(tmp.Path, "j")}\" \"{other.Path}\"")!.WaitForExit();
  Assert.DoesNotContain(RestartManagerProbe.ListFiles(tmp.Path, 100), x => x.EndsWith("outside.txt")); }

[Fact] public void ListFiles_OverMax_ReturnsEmpty() { for (int i = 0; i < 6; i++) tmp.File($"f{i}.txt"); Assert.Empty(RestartManagerProbe.ListFiles(tmp.Path, 5)); }

[Fact] public void Find_MergesSameProcessOnce()
{ var f = tmp.File("a.txt"); using var h = Holder.Start("hold", f);
  var p = Assert.Single(LockFinder.Find([f]), x => x.Pid == h.Pid);
  Assert.Equal(Killability.Allowed, p.Killability); Assert.Equal(h.StartTimeUtc, p.StartTimeUtc, TimeSpan.FromSeconds(1));
  Assert.Contains(PathMatch.Normalize(f), p.HeldPaths, StringComparer.OrdinalIgnoreCase); }

[Fact] public void Find_FolderHeldByCwd_ListsFolderAsHeld()
{ var d = tmp.Dir("d"); using var h = Holder.Start("cwd", d);
  Assert.Contains(LockFinder.Find([d]), x => x.Pid == h.Pid); }

[Fact] public void Classify_Kernel() => Assert.Equal(Killability.Kernel, LockFinder.Classify(pid: 4, sessionId: 0, rmAppType: null, isProtected: false).Killability);
[Fact] public void Classify_Session0IsService() => Assert.Equal(Killability.Service, LockFinder.Classify(1234, 0, null, false).Killability);
[Fact] public void Classify_RmService() => Assert.Equal(Killability.Service, LockFinder.Classify(1234, 1, 3, false).Killability);
[Fact] public void Classify_RmCritical() => Assert.Equal(Killability.Critical, LockFinder.Classify(1234, 1, 1000, false).Killability);
[Fact] public void Classify_Protected() => Assert.Equal(Killability.Protected, LockFinder.Classify(1234, 1, null, true).Killability);
```

所以 `LockFinder` 還要對外提供：`public static (Killability Killability, string? Reason) LockFinder.Classify(int pid, int sessionId, int? rmAppType, bool isProtected)`。判斷順序和每一種的 `Reason` 文字：

| 條件 | 結果 | `Reason` |
|---|---|---|
| PID 是 0 或 4 | `Kernel` | 系統核心，無法結束 |
| `isProtected` | `Protected` | 受保護的程序，無法結束 |
| `rmAppType` 是 1000 | `Critical` | Windows 必要程式，無法結束 |
| `rmAppType` 是 3，或 `sessionId` 是 0 | `Service` | 這是 Windows 服務，無法結束 |
| 其他 | `Allowed` | null |

- [ ] **Step 2: 執行，確認失敗**

Run: `dotnet test --filter LockFinderTests`
Expected: 編譯失敗，訊息是型別不存在。

- [ ] **Step 3: 實作 `RestartManagerProbe`**

- 每個目標各開一個 session（`RmStartSession`），這樣才知道每個程式佔住的是哪一個目標。
- 目標是檔案：登記那個檔案。
- 目標是資料夾：登記 `ListFiles(folder, MaxFilesPerFolder)` 列出的檔案。
- 呼叫 `RmGetList` 時，如果回傳 `ERROR_MORE_DATA`，就加大陣列再呼叫一次。
- Restart Manager 的任何錯誤都不要丟出例外，那個目標就當作沒查到。
- 呼叫 `ListFiles` 時，用 `new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }`。

- [ ] **Step 4: 實作 `LockFinder.Find` 和 `Classify`**

- 合併三種查詢的結果：`HandleProbe.Find`、`ImageProbe.Find`、`RestartManagerProbe.Find`。同一個 PID 合成一筆，`HeldPaths` 取聯集。只有 Restart Manager 查到的程式，`HeldPaths` 填使用者選的那個項目。
- 拿掉自己的 PID，也拿掉其他 `ProxyDelete.exe`：規格要求查到的結果裡不能出現本工具。
- `DisplayName` 的取法：
  - explorer.exe 一律顯示「檔案總管」。
  - Restart Manager 有提供 `AppName` 時用它。
  - 其他情況用 `ProcessName`。
- `StartTimeUtc` 用 `Process.StartTime.ToUniversalTime()` 取得。讀不到時，用 Restart Manager 回傳的時間。
- `sessionId` 用 `ProcessIdToSessionId` 取得。

- [ ] **Step 5: 執行，確認通過**

Run: `dotnet test --filter LockFinderTests`
Expected: 全部 PASS。

---

### Task 6: 結束程式，以及重新啟動檔案總管

**Files:**
- Create: `src/ProxyDelete/ProcessEnder.cs`、`src/ProxyDelete/ExplorerRestarter.cs`
- Test: `tests/ProxyDelete.Tests/ProcessEnderTests.cs`

**Interfaces:**
- Consumes: `Holder`
- Produces:
  - `public enum CloseOutcome { Exited, StillRunning, NoWindows, AlreadyGone, Replaced }`：`Replaced` 表示這個 PID 現在屬於另一個程式，因為啟動時間對不上。
  - `public static CloseOutcome ProcessEnder.TryCloseGracefully(int pid, DateTime startTimeUtc, TimeSpan timeout)`：對這個 PID 所有可見的頂層視窗 `PostMessage(WM_CLOSE)`，然後最多等 `timeout`。
  - `public static string? ProcessEnder.ForceKill(int pid, DateTime startTimeUtc)`：成功、程式已經不在、或 PID 已經換成別的程式時，回傳 null，而且不會結束任何程式。被拒絕時回傳錯誤說明。
  - `public static void ExplorerRestarter.EnsureRunning(TimeSpan waitForAutoRestart)`：在 `waitForAutoRestart` 這段時間內，每 250 ms 檢查一次目前的工作階段有沒有 explorer.exe；時間到了還是沒有，就用 `Process.Start("explorer.exe")` 啟動它。

- [ ] **Step 1: 寫會失敗的測試**

```csharp
[Fact] public void Graceful_WindowThatCloses_Exits()
{ using var h = Holder.Start("window", tmp.File("a.txt"));
  Assert.Equal(CloseOutcome.Exited, ProcessEnder.TryCloseGracefully(h.Pid, h.StartTimeUtc, TimeSpan.FromSeconds(5))); }

[Fact] public void Graceful_WindowThatRefuses_StillRunning_ThenForceKillWorks()
{ using var h = Holder.Start("window", tmp.File("a.txt"), "--ignore-close");
  Assert.Equal(CloseOutcome.StillRunning, ProcessEnder.TryCloseGracefully(h.Pid, h.StartTimeUtc, TimeSpan.FromSeconds(1)));
  Assert.Null(ProcessEnder.ForceKill(h.Pid, h.StartTimeUtc));
  Assert.True(h.WaitForExit(3000)); }

[Fact] public void Graceful_NoWindow_ReportsNoWindows()
{ using var h = Holder.Start("hold", tmp.File("a.txt"));
  Assert.Equal(CloseOutcome.NoWindows, ProcessEnder.TryCloseGracefully(h.Pid, h.StartTimeUtc, TimeSpan.FromSeconds(1))); }

[Fact] public void AlreadyExited_IsGone_AndKillIsNoop()
{ var h = Holder.Start("hold", tmp.File("a.txt")); int pid = h.Pid; var st = h.StartTimeUtc; h.Dispose();
  Assert.Equal(CloseOutcome.AlreadyGone, ProcessEnder.TryCloseGracefully(pid, st, TimeSpan.FromSeconds(1)));
  Assert.Null(ProcessEnder.ForceKill(pid, st)); }

[Fact] public void WrongStartTime_DoesNotKill()
{ using var h = Holder.Start("hold", tmp.File("a.txt"));
  Assert.Equal(CloseOutcome.Replaced, ProcessEnder.TryCloseGracefully(h.Pid, h.StartTimeUtc.AddMinutes(-5), TimeSpan.FromSeconds(1)));
  Assert.Null(ProcessEnder.ForceKill(h.Pid, h.StartTimeUtc.AddMinutes(-5)));
  Assert.False(h.HasExited); }
```

`ExplorerRestarter` 不寫自動測試，因為測試時不能結束真的檔案總管。改在 Task 10 用手動方式驗證。

- [ ] **Step 2: 執行，確認失敗**

Run: `dotnet test --filter ProcessEnderTests`
Expected: 編譯失敗，訊息是型別不存在。

- [ ] **Step 3: 實作 `ProcessEnder` 和 `ExplorerRestarter`**

- 比對啟動時間時，誤差在 1 秒內就算同一個程式。
- 找視窗：用 `EnumWindows` 搭配 `GetWindowThreadProcessId` 找出屬於這個 PID 的視窗，只留下 `IsWindowVisible` 為 true 的。
- `EnsureRunning` 只看目前工作階段裡的 explorer.exe，用 `Process.SessionId` 比對。

- [ ] **Step 4: 執行，確認通過**

Run: `dotnet test --filter ProcessEnderTests`
Expected: 5 個測試 PASS。

---

### Task 7: DeleteSession 刪除流程

**Files:**
- Create: `src/ProxyDelete/DeleteSession.cs`
- Test: `tests/ProxyDelete.Tests/DeleteSessionTests.cs`

**Interfaces:**
- Consumes: `RecycleBinDeleter`、`LockFinder`、`ProcessEnder`、`ExplorerRestarter`、`Elevation.IsElevated()`（Task 9 才做，這個 task 先在 `Elevation.cs` 放一個 `IsElevated()`，Task 9 再補其他部分）
- Produces:
  - `public interface IPrompts { bool ConfirmForceKill(LockingProcess p); bool ConfirmKillExplorer(); }`
  - `public enum EndPlan { GracefulThenForce, ForceOnly, NotAllowed }`
  - `public static EndPlan DeleteSession.PlanFor(LockingProcess p)`：
    - `Killability` 不是 `Allowed`：回傳 `NotAllowed`。
    - `ProcessName` 是 `explorer.exe`（不分大小寫）：回傳 `ForceOnly`。
    - 其他情況：回傳 `GracefulThenForce`。
  - `public sealed class DeleteSession`
    - `public DeleteSession(IEnumerable<string> targets, IPrompts prompts)`：建構時會把目標正規化並去掉重複的。
    - `public IReadOnlyList<string> Remaining { get; }`
    - `public IReadOnlyDictionary<string, string> Errors { get; }`：還沒刪掉的路徑，對應 Windows 回報的錯誤說明。
    - `public IReadOnlyList<LockingProcess> Lockers { get; }`
    - `public bool DeleteAll()`：每個還沒刪掉的項目都試刪一次。`Deleted` 和 `Missing` 從 `Remaining` 移除；`Failed` 和 `Cancelled` 留下來，並寫進 `Errors`。`Remaining` 變成空的時回傳 true。
    - `public void FindLockers()`：`Lockers = LockFinder.Find(Remaining)`。
    - `public void EndAndRetry(IReadOnlyList<LockingProcess> selected)`

- [ ] **Step 1: 寫會失敗的測試**

測試用的 `FakePrompts` 會記錄自己被問了什麼，並回傳預先設定的答案。`Fake(processName, killability)` 用來建立一個 `LockingProcess`，其他欄位都填假值。

```csharp
[Fact] public void DeleteAll_Unlocked_Completes()
{ var s = new DeleteSession([tmp.File("a.txt"), tmp.File("b.txt")], new FakePrompts()); Assert.True(s.DeleteAll()); Assert.Empty(s.Remaining); }

[Fact] public void DeleteAll_Missing_CountsAsDone()
{ var s = new DeleteSession([Path.Combine(tmp.Path, "gone")], new FakePrompts()); Assert.True(s.DeleteAll()); }

[Fact] public void Locked_StaysRemaining_AndLockerFound()
{ var f = tmp.File("a.txt"); using var h = Holder.Start("hold", f);
  var s = new DeleteSession([f, tmp.File("ok.txt")], new FakePrompts());
  Assert.False(s.DeleteAll()); Assert.Single(s.Remaining); Assert.True(s.Errors.ContainsKey(s.Remaining[0]));
  s.FindLockers(); Assert.Contains(s.Lockers, x => x.Pid == h.Pid); }

[Fact] public void EndAndRetry_NoWindow_AsksForce_ThenDeletes()
{ var f = tmp.File("a.txt"); using var h = Holder.Start("hold", f);
  var prompts = new FakePrompts { ForceAnswer = true };
  var s = new DeleteSession([f], prompts); s.DeleteAll(); s.FindLockers();
  s.EndAndRetry(s.Lockers.Where(x => x.Pid == h.Pid).ToList());
  Assert.Single(prompts.ForceAsked); Assert.Empty(s.Remaining); Assert.False(File.Exists(f)); }

[Fact] public void EndAndRetry_WindowThatCloses_DoesNotAskForce()
{ var f = tmp.File("a.txt"); using var h = Holder.Start("window", f);
  var prompts = new FakePrompts(); var s = new DeleteSession([f], prompts); s.DeleteAll(); s.FindLockers();
  s.EndAndRetry(s.Lockers.Where(x => x.Pid == h.Pid).ToList());
  Assert.Empty(prompts.ForceAsked); Assert.Empty(s.Remaining); }

[Fact] public void EndAndRetry_ForceDeclined_KeepsProcess_AndRefreshesLockers()
{ var f = tmp.File("a.txt"); using var h = Holder.Start("hold", f);
  var s = new DeleteSession([f], new FakePrompts { ForceAnswer = false }); s.DeleteAll(); s.FindLockers();
  s.EndAndRetry(s.Lockers.Where(x => x.Pid == h.Pid).ToList());
  Assert.False(h.HasExited); Assert.Single(s.Remaining); Assert.Contains(s.Lockers, x => x.Pid == h.Pid); }

[Fact] public void PlanFor_Explorer_IsForceOnly() => Assert.Equal(EndPlan.ForceOnly, DeleteSession.PlanFor(Fake("explorer.exe", Killability.Allowed)));
[Fact] public void PlanFor_Service_IsNotAllowed() => Assert.Equal(EndPlan.NotAllowed, DeleteSession.PlanFor(Fake("svc.exe", Killability.Service)));
[Fact] public void PlanFor_Normal_IsGraceful() => Assert.Equal(EndPlan.GracefulThenForce, DeleteSession.PlanFor(Fake("EXCEL.EXE", Killability.Allowed)));
```

- [ ] **Step 2: 執行，確認失敗**

Run: `dotnet test --filter DeleteSessionTests`
Expected: 編譯失敗，訊息是型別不存在。

- [ ] **Step 3: 實作 `DeleteSession`**

`EndAndRetry` 的順序：

```
1. 依 PlanFor 把選取的程式分成兩組：GracefulThenForce 和 ForceOnly。NotAllowed 的略過。
2. GracefulThenForce 這一組：同時對每個程式呼叫 TryCloseGracefully(pid, startTime, 5 秒)，
   總共最多等 5 秒，不是每個程式各等 5 秒。
   結果是 StillRunning 或 NoWindows 的程式：
     prompts.ConfirmForceKill(p) 回傳 true 才呼叫 ForceKill。
3. ForceOnly 這一組（explorer.exe）：
     prompts.ConfirmKillExplorer() 回傳 true 才呼叫 ForceKill，並記下 explorerKilled = true。
4. ForceKill 回傳錯誤時，把那個程式在 Lockers 裡的資料改成
   Killability = Denied、Reason = "結束時被拒絕：" + 錯誤說明。
5. 呼叫 DeleteAll()。如果 Remaining 不是空的，就呼叫 FindLockers()。
   第 4 步標記成 Denied 的程式，如果還在新的清單裡，要保留 Denied 標記。
6. 如果 explorerKilled 是 true，而且 Elevation.IsElevated() 是 false，
   就呼叫 ExplorerRestarter.EnsureRunning(3 秒)。
```

- [ ] **Step 4: 執行，確認通過**

Run: `dotnet test --filter DeleteSessionTests`
Expected: 全部 PASS。

---

### Task 8: PathCollector 多選合併

**Files:**
- Create: `src/ProxyDelete/PathCollector.cs`
- Test: `tests/ProxyDelete.Tests/PathCollectorTests.cs`

**Interfaces:**
- Produces:
  - `public static string PathCollector.DefaultChannel { get; }`：值是 `"ProxyDelete-" + WindowsIdentity.GetCurrent().User!.Value`。
  - `public static IReadOnlyList<string>? PathCollector.Collect(string myPath, string channel, TimeSpan quiet)`：如果自己是主程式，回傳收集到的全部路徑，包含自己的；如果已經把路徑交給別的程式，回傳 null。

- [ ] **Step 1: 寫會失敗的測試**

每個測試用 `Guid.NewGuid()` 當 channel 名稱，避免跟真的右鍵選單互相干擾。

```csharp
[Fact] public void Alone_ReturnsOwnPath()
  => Assert.Equal(["C:\\a"], PathCollector.Collect("C:\\a", ch, TimeSpan.FromMilliseconds(300)));

[Fact] public void TwentyConcurrent_ExactlyOnePrimaryGetsAll()
{ var paths = Enumerable.Range(0, 20).Select(i => $"C:\\測試 {i}").ToArray();
  var results = paths.AsParallel().WithDegreeOfParallelism(20).Select(p => PathCollector.Collect(p, ch, TimeSpan.FromMilliseconds(500))).ToArray();
  var all = results.Where(r => r != null).SelectMany(r => r!).ToList();
  Assert.Equal(paths.OrderBy(x => x), all.OrderBy(x => x));          // 一個都沒少，也沒有重複
  Assert.InRange(results.Count(r => r != null), 1, 2); }             // 允許晚到的那一個自己當主程式

[Fact] public void LateArrival_AfterQuiet_BecomesOwnPrimary()
{ Assert.NotNull(PathCollector.Collect("C:\\a", ch, TimeSpan.FromMilliseconds(200)));
  Assert.Equal(["C:\\b"], PathCollector.Collect("C:\\b", ch, TimeSpan.FromMilliseconds(200))); }
```

- [ ] **Step 2: 執行，確認失敗**

Run: `dotnet test --filter PathCollectorTests`
Expected: 編譯失敗，訊息是 `PathCollector` 不存在。

- [ ] **Step 3: 實作 `PathCollector.Collect`**

```
主程式（用 new Mutex(true, @"Local\" + channel, out createdNew) 拿到 mutex 的那個）：
  1. 開一個 NamedPipeServerStream(channel)，一次處理一個連線。
     讀一行 UTF-8 文字當作路徑，回傳 1 byte 的 ack，然後開下一個 server instance。
  2. 每收到一個路徑，就把 quiet 計時器重新計算。
  3. 超過 quiet 時間沒有新的連線：關掉 server、ReleaseMutex、回傳收集到的清單。
  mutex 必須在同一條執行緒上取得和釋放，所以整個 Collect 是同步的。

非主程式：
  1. 用 1000 ms 逾時連線到 pipe，送出 myPath 加換行，然後等 ack。等 ack 最多 1000 ms。
  2. 收到 ack：回傳 null。
  3. 連不上，或沒收到 ack：再試著拿一次 mutex；拿到就照主程式的流程做；
     還是拿不到，就只處理自己的路徑，回傳 [myPath]。
```

- [ ] **Step 4: 執行，確認通過**

Run: `dotnet test --filter PathCollectorTests`
Expected: 3 個測試 PASS。連續跑 5 次都要通過：`for i in 1 2 3 4 5; do dotnet test --filter PathCollectorTests || break; done`

---

### Task 9: 提權

**Files:**
- Modify: `src/ProxyDelete/Elevation.cs`（Task 7 已經建立，裡面有 `IsElevated`）
- Test: `tests/ProxyDelete.Tests/ElevationTests.cs`

**Interfaces:**
- Produces:
  - `public static bool Elevation.IsElevated()`：用 `TokenElevation` 判斷。
  - `public static bool Elevation.TryEnableDebugPrivilege()`：用 `AdjustTokenPrivileges` 開啟 `SeDebugPrivilege`。
  - `public static string Elevation.WritePathsFile(IReadOnlyList<string> paths)`：寫到 `%TEMP%\ProxyDelete-<guid>.txt`，每行一個路徑，用 UTF-8。
  - `public static IReadOnlyList<string> Elevation.ReadPathsFile(string file)`：讀完就刪掉檔案。
  - `public static Process? Elevation.RelaunchElevated(IReadOnlyList<string> paths)`：用 `Verb = "runas"`、`UseShellExecute = true` 啟動 `Environment.ProcessPath`，參數是 `--paths-file "<file>"`。使用者在 UAC 視窗按「否」時（`Win32Exception.NativeErrorCode == 1223`），要刪掉暫存檔並回傳 null。

- [ ] **Step 1: 寫會失敗的測試**

```csharp
[Fact] public void PathsFile_RoundTrip_AndDeletes()
{ string[] p = [@"C:\測試 資料夾\a b.txt", @"D:\x"]; var f = Elevation.WritePathsFile(p);
  Assert.Equal(p, Elevation.ReadPathsFile(f)); Assert.False(File.Exists(f)); }

[Fact] public void TestHost_IsNotElevated() => Assert.False(Elevation.IsElevated());
```

`RelaunchElevated` 和 `TryEnableDebugPrivilege` 不寫自動測試，因為會跳出 UAC 視窗。改在 Task 10 手動驗證。

- [ ] **Step 2: 執行，確認失敗**

Run: `dotnet test --filter ElevationTests`
Expected: 編譯失敗，訊息是 `WritePathsFile` 不存在。

- [ ] **Step 3: 實作 `Elevation`**

- [ ] **Step 4: 執行，確認通過**

Run: `dotnet test --filter ElevationTests`
Expected: 2 個測試 PASS。

---

### Task 10: 視窗、Program 串接、發佈

**Files:**
- Create: `src/ProxyDelete/LockForm.cs`
- Modify: `src/ProxyDelete/Program.cs`
- Test: `tests/ProxyDelete.Tests/EndToEndTests.cs`

**Interfaces:**
- Consumes: 前面所有 task。
- Produces: `ProxyDelete.exe`。結束代碼：
  - 0：全部刪掉了。
  - 1：使用者取消了，或還有項目沒刪掉。
  - 2：參數錯誤。

- [ ] **Step 1: 寫會失敗的端對端測試**

用 `dotnet <測試輸出資料夾>\ProxyDelete.dll <args>` 啟動程式，最多等 15 秒讓它結束。

```csharp
// 規格：工具不能自己佔住要刪的資料夾。檔案總管可能會把工作目錄設成目標資料夾本身。
[Fact] public void LaunchedWithCwdInsideTarget_StillDeletesIt()
{ var d = tmp.Dir("目標 資料夾"); tmp.File(@"目標 資料夾\a.txt");
  var exit = RunProxyDelete(workingDirectory: d, args: [d]);
  Assert.Equal(0, exit); Assert.False(Directory.Exists(d)); }

[Fact] public void ThreeAtOnce_AllDeleted()
{ var files = new[] { tmp.File("1.txt"), tmp.File("2.txt"), tmp.File("3.txt") };
  var exits = files.AsParallel().Select(f => RunProxyDelete(tmp.Path, [f])).ToArray();
  Assert.All(exits, e => Assert.Equal(0, e)); Assert.All(files, f => Assert.False(File.Exists(f))); }

[Fact] public void NoArgs_ExitCode2() => Assert.Equal(2, RunProxyDelete(tmp.Path, []));
```

- [ ] **Step 2: 執行，確認失敗**

Run: `dotnet test --filter EndToEndTests`
Expected: FAIL，因為 `Program.Main` 還是空的，結束代碼是 0，資料夾也還在。

- [ ] **Step 3: 實作 `Program.Main`**

```
1. 第一行：Directory.SetCurrentDirectory(AppContext.BaseDirectory)
2. 依參數處理：
   --install：
     ContextMenuRegistrar.Install(HKCU\Software\Classes, Environment.ProcessPath!)
     MessageBox 顯示「已加入右鍵選單」
     回傳 0
   --uninstall：
     ContextMenuRegistrar.Uninstall(...)
     MessageBox 顯示「已移除右鍵選單」
     回傳 0
   --paths-file <f>：
     Elevation.TryEnableDebugPrivilege()
     paths = Elevation.ReadPathsFile(f)
     跳到第 3 步
   一個路徑：
     paths = PathCollector.Collect(path, PathCollector.DefaultChannel, 0.5 秒)
     paths 是 null 時回傳 0
   其他情況：回傳 2
3. session = new DeleteSession(paths, prompts)
   session.DeleteAll() 回傳 true 時，回傳 0，不顯示任何視窗
4. Application.Run(new LockForm(session))
   全部刪掉了就回傳 0，否則回傳 1
```

`Main` 要加上 `[STAThread]`，回傳型別是 `int`。

- [ ] **Step 4: 實作 `LockForm`**

畫面配置照規格的草圖：

```
- 上方標題：
    「無法刪除：」加上 session.Remaining，最多列 3 個，超過時加上「等 N 個」。
- ListView：CheckBoxes = true、View = Details
  - 欄位依序是：程式名稱、PID、程式路徑、佔住的項目、說明
  - 「佔住的項目」欄：顯示 HeldPaths 的第一筆，超過一筆時加上「等 N 個」。
  - 「說明」欄：顯示 Reason。
  - Killability 不是 Allowed 的列：不勾選，用灰色字，而且在 ItemCheck 時阻止勾選。
  - 其他的列預設勾選。
- Lockers 是空的時候：
  - 改成顯示文字：每個 Errors 的內容。
  - 沒有提權時，再加一句：「可能是權限較高的程式或系統服務佔住，可以用系統管理員身分重新檢查。」
- 視窗剛打開時，先顯示「正在檢查…」，然後在 Task.Run 裡呼叫 session.FindLockers()，查完再顯示清單。
- 按鈕：
  [結束勾選的程式並刪除]
    停用所有按鈕，在 Task.Run 裡呼叫 session.EndAndRetry(勾選的程式)。
    Remaining 變成空的就關閉視窗；否則重新整理清單。
  [重新檢查]
    在 Task.Run 裡呼叫 session.DeleteAll()。
    回傳 true 就關閉視窗；否則呼叫 session.FindLockers()，再重新整理清單。
  [以系統管理員身分重新檢查]
    已經是系統管理員時不顯示。
    呼叫 Elevation.RelaunchElevated(session.Remaining)。
    回傳 null（使用者在 UAC 視窗按了否）就不做任何事。
    否則先 Hide() 視窗，在背景等提權後的程式結束，
    然後呼叫 ExplorerRestarter.EnsureRunning(3 秒)，最後 Close()。
    在這裡呼叫 EnsureRunning，是為了讓檔案總管一定從一般權限的程式啟動。
  [取消]
    關閉視窗。
- IPrompts 由 LockForm 實作。對話框要用 Invoke 回到 UI 執行緒顯示。
  - ConfirmForceKill：「{DisplayName} 沒有自己關閉，要強制結束嗎？沒存檔的內容會不見。」
  - ConfirmKillExplorer：「要結束檔案總管嗎？所有檔案總管視窗都會關閉，工作列會消失幾秒，刪除完成後會自動重新開啟。」
```

- [ ] **Step 5: 執行全部測試**

Run: `dotnet test`
Expected: 全部 PASS。

- [ ] **Step 6: 發佈**

Run: `dotnet publish src/ProxyDelete -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish`
Expected: 產生 `publish\ProxyDelete.exe`，檔案大小小於 2 MB。

- [ ] **Step 7: 自己能做的手動檢查**

```
1. 執行 publish\ProxyDelete.exe --install。
   用 reg query 確認 HKCU\Software\Classes\AllFilesystemObjects\shell\ProxyDelete 的值都寫對了。
2. 建一個暫存資料夾，開一個命令列視窗停在裡面（start cmd /k cd /d <dir>）。
   執行 publish\ProxyDelete.exe <dir>。
   應該看到視窗列出 cmd.exe。勾選它，按「結束勾選的程式並刪除」，
   應該會先問要不要強制結束（因為 cmd 沒有自己的視窗），按「是」，資料夾就會進資源回收筒。
```

右鍵選單的實際操作、UAC 流程、結束檔案總管後自動重新開啟，這三件事交給使用者在 Task 11 之後手動確認。

---

### Task 11: 用 codex 審查，修正後重複審查，直到沒有問題

使用者指定的流程：用 herdr（指令是 `hc`）請另一個 tab 的 codex（`t2t`，工作資料夾是 `F:\CodingTest\del-agent`）審查。修正後再交給它檢查，一直重複到所有問題都修好。

- [ ] **Step 1: 確認 codex 有空**

Run: `hc get t2t`
Expected: `status.app` = `codex`，`status.state` = `idle`。如果不是，先回報使用者，不要硬送。

- [ ] **Step 2: 送出第 N 輪審查（N 從 1 開始）**

```bash
hc send --if idle t2t "請審查 F:\CodingTest\del-agent 這個專案（第 N 輪）。規格：docs/superpowers/specs/2026-12-11-proxy-delete-design.md；計畫：docs/superpowers/plans/2026-12-11-proxy-delete.md；程式碼：src/ 和 tests/。只讀，不要改任何檔案，也不要開其他 agent。找出 bug、跟規格不符的地方、會讓使用者出事的情況（例如結束到錯的程式、刪錯東西、資料夾只刪一半卻沒說）。把結果寫到 docs/reviews/round-N.md：每一條寫 嚴重程度（高/中/低）、檔案:行、問題、會發生什麼、建議修法；沒有問題就只寫一行「沒有問題」。第 2 輪起，也要逐條確認上一輪的問題是否已修好。寫完後執行 hc send t2s \"round-N 完成\"。"
```

- [ ] **Step 3: 等 codex 做完**

Run: `hc wait t2t --timeout 600`。回傳 timeout 就再執行一次，一次 tool call 只放一個 `hc wait`。
Expected: 收到 `round-N 完成`，而且 `docs/reviews/round-N.md` 存在。

- [ ] **Step 4: 逐條處理**

- 問題成立：照 TDD 先寫一個會重現問題的測試，再修正，最後跑 `dotnet test` 全部通過。
- 不同意的問題：在 `docs/reviews/round-N.md` 那一條底下加「回覆：」寫明理由，不改程式碼。
- 同一條問題被 codex 連續兩輪堅持，而且我還是不同意：停下來，把雙方的理由交給使用者決定。

- [ ] **Step 5: 重新發佈，然後回到 Step 2，N 加 1**

Run: `dotnet publish src/ProxyDelete -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish`

`round-N.md` 只寫「沒有問題」時結束這個循環。

- [ ] **Step 6: 交給使用者手動確認**

告訴使用者：

1. 執行 `publish\ProxyDelete.exe --install`。
2. 在檔案總管對一個被佔住的資料夾按右鍵，選「顯示其他選項」→「代理刪除」。
3. 依序試這幾種情況：
   - 一次選三個檔案，其中一個被佔住，應該只跳出一個視窗。
   - 按「以系統管理員身分重新檢查」，確認 UAC 流程正常。
   - 選擇結束檔案總管，確認工作列會自己回來。
