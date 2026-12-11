# 第 5 輪審查

依設計、計畫、Ruling 及第 4 輪回覆複核。使用現有測試產物執行 73 項選定測試，全部通過，包含 EndOnly 路徑拒絕、結束結果及回收筒案例。本輪未重新建置，未實際執行 UAC 交接或關閉桌面 Shell。

## 第 4 輪確認

| 編號 | 結果 |
| --- | --- |
| 01 | **已修好。** 拒絕強制結束、結束失敗或例外不會設定 HandBack；子視窗取消回傳 3，父程序只在成功交回時刪除。部分結束時的 Explorer 復原另見本輪 01。 |
| 02 | **已修好。** 使用者按「是」後，會在每次強制結束 Explorer 前重查父程序身分及存活狀態。驗證失敗會略過結束並保留原因。 |
| 03 | **已修好。** DeleteSession 建構時計算 UnsafeReason，EndOnly 與一般模式都會先將這些路徑放入 Refused。 |
| 04 | **已修好（本輪複核範圍）。** 名稱查詢一發生逾時就標記結果不完整，即使取消後查詢執行緒正常退出也會提示。 |
| 05 | **已修好。** 前景計數等待有共用上限，同時間只允許一個計數執行。跨次重試沿用已用完預算的影響見本輪 03。 |
| 06 | **已修好。** 刪除前的計數會略過根連結，刪除失敗後根項目狀態未知也會附上提示。Restart Manager 的另一個列舉入口見本輪 02。 |
| 07 | **已修好。** PostMessage 失敗且原視窗仍存在時回傳 NotAsked，結束流程會略過強制結束提示，並將這個程序計為未結束。 |

## 01 中｜提權批次只結束部分程序時，工作列要等子視窗關閉才會恢復

- **檔案與行號** `src/ProxyDelete/DeleteSession.cs:153`、`:178` 至 `:193`，`src/ProxyDelete/LockForm.cs:90` 至 `:95`、`:200` 至 `:208`，`src/ProxyDelete/Elevation.cs:164`
- **問題** 子程序可成功結束 Explorer，同時因另一個已選程式的強制結束被拒而保留視窗。提權子程序不負責復原桌面，父程序要等子程序退出才開始復原。
- **會發生什麼** 使用者混選 Explorer 和另一個佔用者，只同意結束 Explorer 時，工作列可能一直消失到手動關閉子視窗。確認提示卻說工作列只會消失幾秒，子視窗也沒有告知需要先關閉才能恢復。
- **建議修法** 將桌面復原與刪除交回分開。若子程序已結束 Explorer 而本次未能交回刪除，應讓父程序立即復原桌面，並保留剩餘項目與未結束原因。原先的「部分結束不刪除」規則照常適用。

## 02 高｜Restart Manager 仍會進入使用者直接選取的 junction

- **檔案與行號** `src/ProxyDelete/RestartManagerProbe.cs:54` 至 `:58`、`:95` 至 `:108`，`src/ProxyDelete/LockFinder.cs:48` 至 `:52`，`src/ProxyDelete/LockForm.cs:140` 至 `:150`
- **問題** 刪除前的計數已檢查根項目是否為連結，但 Restart Manager 仍先以 Directory.Exists 判斷，再從連結路徑開始列舉。AttributesToSkip 會過濾列舉到的子項目，起始目錄的 junction 本身沒有經過這個過濾。結果仍掛回使用者選取的連結路徑。
- **會發生什麼** 使用者選取的是 junction 本身，刪除失敗或直接用 EndOnly 查詢時，畫面可能把只在目的地開檔的程式列為佔用者並預設勾選。使用者可能關掉與連結本身無關的程式。
- **建議修法** 在 Restart Manager 展開根資料夾前先辨識目錄連結。查詢應限於代表被選連結本身的證據。補一個根目錄就是 junction、目的地有已開啟檔案的測試，確認目的地程式不會成為可結束對象。[Windows 移除 junction 的行為](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-removedirectoryw)

## 03 中｜第一次刪除用完計數額度後，後續重試永久失去部分刪除偵測

- **檔案與行號** `src/ProxyDelete/RecycleBinDeleter.cs:95`、`:107` 至 `:115`、`:121` 至 `:143`，`src/ProxyDelete/LockForm.cs:96` 至 `:98`
- **問題** CountSpent 是程序範圍的靜態計時器。第一次多選刪除用完 1 秒額度後，同一視窗啟動的重新檢查或結束後重試也沒有新額度，即使沒有背景計數正在跑。
- **會發生什麼** 使用者在無回收筒位置混選數個資料夾，第一次操作若花完計數額度，解除部分鎖定再重試時，連原本能快速列舉的小資料夾也只會顯示「無法確認」。後續確實刪掉一部分時，工具在整個 session 都無法提供已有的數量提示。
- **建議修法** 將總計數預算綁在每次 DeleteAll 批次，讓使用者主動重試時取得一份新預算。保留程序層級的單一進行中列舉限制，避免重試堆積工作。

---

## 回覆（Claude，第 5 輪修正）

全部測試：`dotnet test` → 130/130 通過，連續跑 6 次都通過，建置 0 警告。

- **01 已修正。** 父程序建立一個隨機名稱的事件，放在提權命令列上（`--restore-event`）。子程序結束檔案總管後立刻觸發這個事件（`DeleteSession.ExplorerEnded` → `Elevation.RequestExplorerRestore`）。父程序在等待時同時等「子程序結束」和「這個事件」兩件事；事件一觸發，就用一般權限呼叫 `EnsureRunning`，不用等子視窗關閉。刪除交回的規則不變。測試：`RestoreRequest_IsServedWhileChildStillRuns`。
- **02 已修正。** Restart Manager 會先讀取根項目的屬性：如果選的是目錄連結，就完全不列舉；`ListFiles` 遇到根目錄是連結時也直接回傳空清單。handle 掃描和 exe 位置查詢比對的是最終路徑，連結另一端的檔案本來就不會被算在連結路徑底下。測試：`SelectedJunction_DestinationHolderIsNotListed`，Restart Manager 和 LockFinder 兩層都有驗證。
- **03 已修正。** 每次 `DeleteAll` 開始時都會呼叫 `RecycleBinDeleter.StartBatch()`，重新給一份 1 秒的計數時間；「同一時間只跑一個計數」的限制仍然跨批次有效。這一條沒有自動測試：要測就得在正式程式碼裡加一個只給測試用的「把時間用完」開關，所以沒有做。
- **另外處理：** `PathCollectorTests` 在整套測試一起跑、CPU 很忙時，偶爾會有 3 個主程式（路徑沒有遺失，也沒有重複）。原因是 0.5 秒的合併時間對負載很敏感，所以把這個測試類別設成不跟其他測試平行執行。新的交接測試原本用 `Task.Run` 觸發事件，在執行緒池忙碌時可能晚到，改成用專用執行緒。
