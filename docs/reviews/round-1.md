# 第 1 輪審查

以設計、實作計畫及 SDD 的 Ruling 對照 `src/` 與 `tests/`。使用現有測試產物執行 36 項測試，全部通過，涵蓋路徑比對、多選收集、結束測試子程式、提權清單、回收筒及敏感名稱比對。本輪未重新建置、未執行全系統 handle 掃描測試，也未實際提權。以下是靜態審查結果。

## 01 高｜佔用證據可能被配到重用 PID 的新程式

- **檔案與行號** `src/ProxyDelete/LockFinder.cs:28`、`:57`、`:74`，`src/ProxyDelete/HandleProbe.cs:8`，`src/ProxyDelete/ImageProbe.cs:31`
- **問題** 三種結果以 PID 合併。Restart Manager 提供原程序的建立時間，組裝畫面時卻優先採用當下 PID 持有者的建立時間。其他兩種查詢只回傳 PID 和路徑。
- **會發生什麼** 原程序在查詢和組裝結果之間退出且 PID 被重用時，新程式會取得舊程式的佔用紀錄。後續即使比對建立時間，仍可能關閉全然無關的程式。
- **建議修法** 讓每筆佔用證據保留取證時的程序身分，以 PID 和原始建立時間合併。組裝時拒絕身分已變或無法驗證的結果。

## 02 高｜結束程式時允許建立時間相差 1 秒

- **檔案與行號** `src/ProxyDelete/ProcessEnder.cs:13`、`:36`、`:45`、`:53`、`:75`，`tests/ProxyDelete.Tests/ProcessEnderTests.cs:44`
- **問題** 即使查詢紀錄正確，同一 PID 的建立時間相差 1 秒以內仍會被接受。程式也先收集視窗控制代碼，稍後送出 WM_CLOSE，送出前沒有再查視窗擁有者。
- **會發生什麼** 短時間內重用的 PID 可能通過保護。已銷毀並重用的視窗控制代碼也可能收到原本要送給別人的關閉訊息。現有測試只驗證相差 5 分鐘的案例。
- **建議修法** 精確比對原始建立時間。強制結束使用同一個已驗證且保留的原生程序 handle。送 WM_CLOSE 前逐一確認視窗擁有者與程序狀態。

## 03 高｜同名路徑換成其他物件後仍會重試刪除

- **檔案與行號** `src/ProxyDelete/DeleteSession.cs:24`、`:39`、`:91`，`src/ProxyDelete/LockForm.cs:79`、`:153`
- **問題** 首次操作、使用者確認、重新檢查及 UAC 交接之間只保留路徑。提權清單的雜湊保護文字內容，無法證實路徑仍指向原物件。
- **會發生什麼** 等待期間若有人將原項目移走，再於原位置放入新檔案或資料夾，重試會直接刪掉新項目，提權時影響範圍更大。
- **建議修法** 記錄選取物件的磁碟區及檔案 ID，傳遞到重試與提權流程。每次操作前重新驗證，身分不符就要求使用者重新選取。若 Shell 按路徑操作而留下競態，應限制這類重試並清楚呈現狀態。

## 04 高｜提權交接在驗證前刪除清單，雜湊也可能涵蓋錯誤內容

- **檔案與行號** `src/ProxyDelete/Elevation.cs:66`、`:73`、`:80`、`:95`，`tests/ProxyDelete.Tests/ElevationTests.cs:18`
- **問題** 父程序先寫入暫存檔，再重新開啟檔案計算雜湊。高權限子程序則在驗證前以 `File.Delete` 清理傳入路徑，連讀取失敗也會執行清理。這與 Task 9 Ruling 要保護原始清單的目的不符。
- **會發生什麼** 清單若在第一次寫入後、計算雜湊前變動，子程序可能接受錯誤目標。此外，清單驗證失敗也可能讓高權限程序永久刪除傳入路徑指向的檔案。
- **建議修法** 序列化一次，在記憶體中對原始位元組取雜湊，並寫入同一份位元組。限制清單大小，驗證後才使用資料。暫存檔由原本的一般權限程序清理，並涵蓋 UAC 取消及啟動失敗。

## 05 高｜敏感程序的排除檢查在取得複製權限前可能失效

- **檔案與行號** `src/ProxyDelete/HandleProbe.cs:64`、`:75`、`:104`，`src/ProxyDelete/SensitiveProcesses.cs:35`，`src/ProxyDelete/LockFinder.cs:57`、`:63`
- **問題** 名稱快照、PPL 查詢和取得 `PROCESS_DUP_HANDLE` 分別按 PID 進行。查不到 PPL 狀態時回傳 false。此外，若 Restart Manager 回報敏感程序，`Describe` 仍會直接查詢該程序映像及保護狀態。
- **會發生什麼** 程序在多次查詢之間換掉，或無法確認保護狀態時，仍可能對未確認安全的程序取得複製權限。Restart Manager 回報的敏感項目則另有直接開啟程序的路徑，與規格的資安限制衝突。
- **建議修法** 查不到狀態就略過。以有限查詢權限驗證實際程序名稱、建立時間和保護狀態，在敏感操作期間保留已驗證的程序身分。已知敏感的 Restart Manager 命中直接用其回傳資料顯示為不可結束。

## 06 高｜權限或磁碟錯誤被當成刪除成功

- **檔案與行號** `src/ProxyDelete/RecycleBinDeleter.cs:35`、`:39`、`:52`，`src/ProxyDelete/DeleteSession.cs:42`
- **問題** `File.Exists` 與 `Directory.Exists` 遇到權限不足、路徑錯誤或磁碟錯誤也會回傳 false。
- **會發生什麼** 檔案可能仍在，卻以 `Missing` 從待處理清單移除，整批甚至會靜默回傳成功。使用者看不到錯誤，也沒有提權入口。
- **建議修法** 使用能保留原生錯誤的屬性查詢。只有確認檔案或路徑不存在才算完成，對拒絕存取與 I/O 錯誤保留原因；刪除後檢查也採同一規則。[File.Exists 文件](https://learn.microsoft.com/en-us/dotnet/api/system.io.file.exists)

## 07 中｜永久刪除失敗時無法辨別資料夾是否只刪掉一部分

- **檔案與行號** `src/ProxyDelete/RecycleBinDeleter.cs:42`、`:50`，`src/ProxyDelete/DeleteSession.cs:39`，`tests/ProxyDelete.Tests/RecycleBinDeleterTests.cs:42`
- **問題** 每個資料夾只記根路徑的結果。既有測試與 SDD 紀錄只驗證暫存磁碟上有鎖檔的回收筒案例，這項測試無法證明無回收筒位置的永久刪除也有同樣的一次性搬移行為。
- **會發生什麼** 使用者同意永久刪除後，如果遞迴刪除在途中遇到鎖檔或權限錯誤，剩下的資料夾只會顯示失敗，已刪掉的子項目沒有紀錄。
- **建議修法** 在可丟棄、沒有回收筒的測試位置驗證中途失敗。採用能追蹤個別子項目的操作，區分已刪、剩餘和狀態未明，並在失敗視窗顯示。

## 08 中｜Handle 查詢逾時會繼續佔住檔案

- **檔案與行號** `src/ProxyDelete/HandleProbe.cs:80`、`:89`、`:93`、`:175`、`:183`
- **問題** 逾時複製的 handle 永遠不清理。即使稍後完成名稱查詢也一樣。每個卡住的名稱查詢各自增加至少約 500 毫秒，整次掃描沒有總期限。
- **會發生什麼** 已結束原程序後，工具本身仍可能維持該檔案的佔用，導致重試失敗。多個慢速 handle 加上重複檢查也會累積執行緒、handle 和等待時間。
- **建議修法** 由查詢端負責在返回時釋放其 handle，並設定整次掃描的期限。將無法取消的查詢隔離到有期限且可回收資源的輔助程序，UI 應標示結果不完整。

## 09 中｜提權啟用 SeDebugPrivilege 的結構配置錯誤

- **檔案與行號** `src/ProxyDelete/Elevation.cs:18`、`:58`，`src/ProxyDelete/Program.cs:31`
- **問題** 在 x64，受控結構的 `long Luid` 會對齊到 offset 8。Windows 在 offset 4 讀取由兩個 32 位元欄位組成的 LUID。呼叫端也忽略啟用結果。
- **會發生什麼** UAC 成功後，查詢仍可能缺少規格要求的偵錯權限，使用者只會看到查不到佔用者。
- **建議修法** 以原生結構的兩個 32 位元欄位宣告 LUID，驗證大小和偏移，並將無法啟用的狀態顯示在畫面上。[TOKEN_PRIVILEGES](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/ntifs/ns-ntifs-_token_privileges) · [LUID_AND_ATTRIBUTES](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/wdm/ns-wdm-_luid_and_attributes)

## 10 中｜查詢或提權例外可以終止整個視窗

- **檔案與行號** `src/ProxyDelete/RestartManagerProbe.cs:54`、`:102`，`src/ProxyDelete/LockFinder.cs:28`，`src/ProxyDelete/LockForm.cs:79`、`:89`、`:151`
- **問題** 資料夾列舉在 Restart Manager 的 try 區塊之外。任一查詢 Task 失敗會中止整個結果合併，UI 的 async 事件也沒接住例外。啟動提權時同樣只處理 UAC 取消。
- **會發生什麼** 資料夾在列舉時消失、網路 I/O 失敗或暫存目錄無法寫入時，視窗可能進入 WinForms 的未處理例外流程，使用者失去其他已取得的結果與重試狀態。
- **建議修法** 在每個查詢來源分開收集結果和錯誤，UI 邊界接住可預期的操作例外，保留待處理項目並提供可重試的錯誤訊息。

## 11 中｜取消可在刪除或結束程式進行中直接關閉視窗

- **檔案與行號** `src/ProxyDelete/LockForm.cs:70`、`:89`、`:98`
- **問題** Busy 狀態仍可按「取消」、Esc 或關閉視窗。這些入口直接 Close，背景工作沒有取消協議。
- **會發生什麼** 視窗一消失，使用者就看不到進度。程式可能在多項刪除途中退出，也可能在已送出 WM_CLOSE 後來不及更新結果或恢復 Explorer。
- **建議修法** 依計畫在不可中斷的操作期間停用取消，並攔截關閉視窗。若要提供取消，應在安全邊界結束工作，回報已完成與尚未處理的項目。

## 12 中｜直接以管理員執行時，結束 Explorer 後缺少復原路徑

- **檔案與行號** `src/ProxyDelete/DeleteSession.cs:80`、`:91`、`:97`，`src/ProxyDelete/LockForm.cs:155`
- **問題** 已提權時跳過 Explorer 復原，假定總有原本的一般權限程序在等待。直接以管理員執行並無這個父程序。此外，重試刪除或重新查詢若先拋例外，一般權限流程也會跳過復原。
- **會發生什麼** Windows 若沒有自動重啟 Explorer，工作列和桌面可能持續消失，與確認對話框承諾不符。
- **建議修法** 結束 Explorer 前先確定有目前工作階段的一般權限復原途徑，讓實際結束 Explorer 後的復原在清理流程執行。無法確認復原途徑時停用該操作。

## 13 中｜有佔用結果時，另一個目標的失敗原因完全不顯示

- **檔案與行號** `src/ProxyDelete/LockForm.cs:112`、`:140`，`src/ProxyDelete/DeleteSession.cs:49`
- **問題** UI 用整批是否有佔用者決定顯示清單或錯誤。任一目標查到程序，就會隱藏所有 Windows 錯誤；目標名稱只列前三個。沒有佔用者時，多行錯誤放在無捲動區的 Label。
- **會發生什麼** 混選鎖住的檔案和另一個權限不足的項目時，視窗只顯示佔用，使用者可能誤以為結束該程序可解除全部失敗。項目較多時，一些失敗路徑和原因看不到。
- **建議修法** 用可捲動的目標清單逐項顯示路徑、結果、原生錯誤與相關程序，讓同一視窗可查看整批狀態。

## 14 中｜重新查詢會丟失拒絕結束的狀態

- **檔案與行號** `src/ProxyDelete/ProcessEnder.cs:54`、`:83`，`src/ProxyDelete/DeleteSession.cs:55`、`:60`、`:93`
- **問題** 無權讀取程序身分被回報為 PID 已換人，ForceKill 又把這個結果視為成功。即使有收到拒絕錯誤，拒絕狀態只在當次 EndAndRetry 的本地變數中保存。
- **會發生什麼** 使用者按重新檢查後，同一個被拒絕的程序可能恢復成預設勾選，再次提示強制結束。
- **建議修法** 區別權限不足、程序已退出與程序已更換，按已驗證的程序身分記住拒絕原因，直到該程序退出或以不同權限重新檢查。

## 15 中｜刪除路徑和比對路徑共用會改變語意的正規化

- **檔案與行號** `src/ProxyDelete/PathMatch.cs:7`、`:23`，`src/ProxyDelete/DeleteSession.cs:24`
- **問題** 刪除前會移除延伸路徑前綴，還用大小寫不敏感的字串去重和比對。延伸路徑可保留一般 Win32 路徑會重新解讀的名稱，NTFS 也可以在個別目錄區分大小寫。
- **會發生什麼** 特殊名稱可能被重新解讀成另一個物件。大小寫不同的兩個有效目標可能合併，同時可能把持有另一個檔案的程式列成應結束的佔用者。
- **建議修法** 保留有完整語意的操作路徑。比對及去重使用檔案身分或符合實際目錄規則的比對方式。Shell 無法安全表示的路徑應拒絕操作並指出原因。[Windows 路徑命名](https://learn.microsoft.com/en-us/windows/win32/fileio/naming-a-file) · [目錄大小寫規則](https://learn.microsoft.com/en-us/windows/wsl/case-sensitivity)

## 16 低｜Shell 靜默中止會被顯示為使用者取消永久刪除

- **檔案與行號** `src/ProxyDelete/RecycleBinDeleter.cs:50`、`:56`
- **問題** `fAnyOperationsAborted` 包含 Shell 靜默中止，程式卻一律顯示「已取消永久刪除」並遮蔽非零結果。其他錯誤直接送入 `Win32Exception`，但 SHFileOperation 有自己的舊式錯誤碼。
- **會發生什麼** 使用者沒有看過永久刪除提示，也可能看到自己已取消的訊息。遇到舊式錯誤碼時，Windows 訊息可能與實際原因無關。
- **建議修法** 保留 Shell 回傳碼及中止狀態，依文件轉成正確的繁體中文原因。只有能確認使用者拒絕永久刪除時才顯示該訊息。[SHFILEOPSTRUCTW](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/ns-shellapi-shfileopstructw) · [SHFileOperation 回傳值](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/nf-shellapi-shfileoperationa)

---

## 回覆（Claude，第 1 輪修正）

全部測試：`dotnet test` → 101/101 通過，建置 0 警告。每一條修正都先寫測試、確認失敗，再修到通過。

- **01 已修正。** 每筆佔用證據（`ProbeHit`、`RmHit`）都帶取證當下的程序建立時間：查 handle 時用同一個 handle 取建立時間，exe 位置查詢也一樣。`LockFinder.Assemble` 改用「PID＋建立時間」合併，組裝時建立時間對不上就丟掉那筆證據。測試：`Probes_RecordStartTimeOfHolder`、`Assemble_DropsEvidenceWhosePidNowBelongsToAnotherProcess`。
- **02 已修正。** 建立時間改成精確比對，用 `GetProcessTimes` 取 FILETIME，不再經過本地時間轉換。`ProcessEnder` 從檢查到 `TerminateProcess` 和等待都用同一個 handle：只要 handle 還開著，PID 就不會被重用。送 `WM_CLOSE` 前會再確認一次視窗擁有者。測試：`StartTimeOffByOneTick_DoesNotKill`。
- **03 部分修正，部分不同意。**
  - 已修正：以系統管理員身分執行時（`RefuseRedirectedPaths`），路徑中間的資料夾如果經過 junction 或 symlink 指到別處，就不刪除。這是提權時真正危險的情況：一般權限的程式把上層資料夾換成 junction，指向 System32。測試：`PathThroughJunction_ResolvesElsewhere`、`TheJunctionItself_DoesNotResolveElsewhere`、`Session_RefusingRedirects_LeavesTargetAndExplains`。
  - 不同意：一般權限下用檔案 ID 驗證。理由是 Office 和很多編輯器存檔時會先寫暫存檔再改名蓋過去，檔案 ID 就變了。使用者在清單上看到 Excel、按下結束後，Excel 存檔換掉了檔案；這時拒絕刪除，就是在最常見的流程裡擋掉使用者要做的事。使用者要刪的是那個路徑。另外，Shell 的資源回收筒操作本來就是依路徑執行，驗證和刪除之間的空檔關不掉，加上檔案 ID 只是把空檔縮短，不是消除。
- **04 已修正。** 路徑清單只序列化一次，雜湊直接算寫出去的那份位元組。系統管理員權限的程式只讀不刪，讀取上限 1 MB。暫存檔改由一般權限的父程序在 `finally` 刪除，UAC 取消和啟動失敗也會刪。測試：`WritePathsFile_HashIsOfWrittenBytes`、`ReadPathsFile_LeavesFileInPlace`、`ReadPathsFile_TooLarge_IsRejected`、`RunElevatedAndWait_RemovesFile_WhenUserCancels`、`RunElevatedAndWait_RemovesFile_AfterChildExits`。
- **05 已修正。** 新增 `SensitiveProcesses.IsSafeToOpen`：只用有限查詢權限開啟程式，確認建立時間、exe 名稱和快照一致、不在敏感名單、保護狀態查得到而且不是 PPL；任何一項查不到都當作不安全。之後用 DUP_HANDLE 開啟時，會再比對一次建立時間。Restart Manager 回報的敏感程序不會被開啟，直接顯示成不可結束。測試：`IsSafeToOpen_FailsClosed`、`Assemble_SensitiveProcess_IsNotOpenedAndNotKillable`。
- **06 已修正。** 改用 `GetFileAttributesW` 判斷是否存在：只有錯誤碼是 2 或 3 才算「不存在」，其他錯誤會保留錯誤原因並回報失敗。測試：`AccessDeniedPath_IsNotReportedAsMissing`（我確認過舊版的 `File.Exists` 對這個檔案回傳 False）。
- **07 已修正。** 刪除資料夾前先數檔案（最多 5 萬個，不跟著 reparse point 走）。失敗後資料夾還在的話再數一次，數量變少就在錯誤裡寫「資料夾已經被刪掉一部分：原本有 N 個檔案，現在剩 M 個」；檔案太多數不完時，寫「無法確認」。測試：`FolderPartlyDeleted_IsReported`、`FolderUntouched_HasNoPartialWarning`。
- **08 已修正（不採用輔助程序）。** 被放棄的 worker 會負責關閉自己卡住的那個 handle：worker 和監看執行緒用同一把鎖交接所有權，所以不會重複關閉，也不會漏關。整次名稱查詢最多 5 秒。卡住的 handle 沒有可靠的方法製造出來，所以這段沒有自動測試。
- **09 已修正。** `TOKEN_PRIVILEGES` 改成原生的配置：count、LUID 低位、LUID 高位、attributes。新增 `TryEnablePrivilege(name)`。啟用失敗時，視窗會顯示「無法啟用偵錯權限，有些程式可能查不到」。測試：`TryEnablePrivilege_ActuallyEnablesIt`，用 `SeTimeZonePrivilege` 加 `PrivilegeCheck` 驗證；舊的配置下這個測試會失敗，我有實際跑過確認。
- **10 已修正。** 三種查詢各自用 try 包起來，一種失敗只會少掉它自己的結果。Restart Manager 的列舉檔案也移進 try。視窗的 `RunBusy` 會接住例外，在畫面上顯示錯誤，並保留還沒刪掉的項目。提權的其他啟動失敗也會顯示原因。
- **11 已修正。** 處理中會停用「取消」按鈕，`FormClosing` 也會擋下關閉，包括 Esc 和右上角的 X。
- **12 已修正。** 重新開啟檔案總管移到 `finally`。直接以系統管理員身分執行、而且沒有父程序等待時（`ParentRestoresExplorer=false`），檔案總管會顯示成不可結束並寫明原因。測試：`ElevatedWithoutParent_ExplorerNotAllowed`、`ExplorerAllowed_WhenItCanBeRestored`。
- **13 已修正。** 清單下方加了一個可捲動的明細區：每個還沒刪掉的項目都列出路徑、Windows 回報的原因；沒查到佔用程式的項目也會註明。上方標題改成「有 N 個項目無法刪除」。
- **14 已修正。** 權限不足會回報 `AccessDenied`，不再當成「PID 已經換人」。被拒絕的紀錄改存在 session 裡，用「PID＋建立時間」當 key，重新檢查後也會保留。測試：`ForceKill_Refused_ReturnsError`、`RefusedKill_ProcessSurvives_AndIsNotOfferedAgain`、`Adjust_RemembersRefusal_ForSameIdentityOnly`。順帶發現：Restart Manager 會把不能結束的程式標成 RmCritical，說明文字從「Windows 必要程式」改成「Windows 不允許結束這個程式」。
- **15 已修正。** 刪除時使用原本的路徑字串，正規化只用在比對。去重改成逐字比對，不會把大小寫不同的兩個路徑合併。`GetFullPathNameW` 會把它解讀成別的路徑的名稱（結尾是點或空白、`.`、`..`），還有 `\\?\` 開頭的路徑，一律拒絕並說明原因。另外手動測試時發現一個問題：.NET 的 `Path.GetFullPath` 會展開 8.3 短檔名，導致 `%TEMP%` 底下的路徑被誤判，所以改用 `GetFullPathNameW`。測試：`NameWindowsWouldReinterpret_IsRefused_AndOtherFileUntouched`、`ShortNamePath_IsDeleted`、`Targets_KeptAsGiven`。
- **16 已修正。** SHFileOperation 自己的錯誤碼（0x74、0x75、0x78、0x79、0x7C、0x81、0x86–0x88、0xB7、0x402）都翻成中文說明，其他的當成 Win32 錯誤處理。中止時不再一口咬定是使用者取消，會說「可能是」，有錯誤碼時也一起附上。測試：`ShellCodes_AreTranslated`、`Aborted_DoesNotClaimTheUserCancelled_WhenShellAlsoFailed`。
