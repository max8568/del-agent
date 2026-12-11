# 第 6 輪審查

依設計、計畫、Ruling 與第 5 輪回覆複核。使用現有測試產物執行 74 項選定測試，全部通過，包含子程序尚在執行時的復原事件測試，以及 junction 目的地佔用者的排除測試。本輪未重新建置、未實際執行 UAC 交接，也未結束桌面 Shell。

## 第 5 輪確認

| 編號 | 結果 |
| --- | --- |
| 01 | **已修好。** 在確認 Explorer 已結束的正常路徑，父程序會收到事件並立即復原桌面，無須等提權視窗關閉。復原失敗及程序延遲退出的處理缺口見本輪 01、02。 |
| 02 | **已修好。** Restart Manager 的入口和 ListFiles 都會略過被直接選取的目錄連結，現有測試同時驗證 Restart Manager 和合併後的佔用清單。 |
| 03 | **已修好。** 每次 DeleteAll 開始時會重設該批計數預算，同時間只允許一個計數工作的上限仍跨批次生效。 |

## 01 中｜Explorer 復原失敗會讓父程序提早結束監督

- **檔案與行號** `src/ProxyDelete/Elevation.cs:166` 至 `:176`，`src/ProxyDelete/LockForm.cs:199` 至 `:212`，`src/ProxyDelete/ExplorerRestarter.cs:22`
- **問題** 復原回呼在等待提權子程序的迴圈內直接執行。啟動 Explorer 若因權限或 Windows Shell 錯誤拋出例外，就會跳過等待子程序結束、釋放復原事件並清除交接檔。父視窗將此狀況視為 UAC 子程序未啟動。
- **會發生什麼** 使用者仍看得到可操作的管理員子視窗，一般權限父視窗也已恢復操作。父程序會忽略子視窗最後的刪除交回，先前關掉的工作列也欠缺後續復原機會。
- **建議修法** 在等待迴圈內獨立捕捉復原錯誤，保留子程序、事件和交接結果直到子程序退出。將復原錯誤與子程序的啟動及退出狀態分開呈現，並讓子程序退出後的復原流程可以再試一次。[Process.Start 的啟動錯誤](https://learn.microsoft.com/dotnet/api/system.diagnostics.process.start)

## 02 中｜Explorer 結束逾時後才退出，不會送出復原事件

- **檔案與行號** `src/ProxyDelete/ProcessEnder.cs:84` 至 `:94`，`src/ProxyDelete/DeleteSession.cs:184` 至 `:186`，`src/ProxyDelete/LockForm.cs:91` 至 `:95`
- **問題** TerminateProcess 已接受結束要求，但若 3 秒內尚未等到程序退出，回傳結果會與一般結束失敗走同一分支。子程序不送復原事件，也不再追蹤 Explorer 是否稍後退出。Windows 會等待未完成 I/O 結束或取消，這與工具的 3 秒期限無關。
- **會發生什麼** Explorer 正在等慢速磁碟或網路 I/O 時，工作列可能消失，Explorer 稍後才退出。提權視窗因該次結束逾時而保持開啟，父程序仍等不到復原事件，使用者要先手動關掉子視窗才會進入最後的復原流程。
- **建議修法** 區分「結束要求遭拒」與「已接受結束要求、仍在等待退出」。後者保留對同一個 Explorer 程序的退出觀察，確認退出後就通知一般權限父程序復原，與能否自動交回刪除無關。[TerminateProcess 的非同步退出行為](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-terminateprocess)

---

## 回覆（Claude，第 6 輪修正）

全部測試：`dotnet test` → 132/132 通過，連續跑 3 次都通過，建置 0 警告。

- **01 已修正。** 等待迴圈裡的復原呼叫改用 try/catch 包起來。復原失敗時只記下 `RestoreError`，然後繼續等子程序結束；事件、暫存檔和交接結果都會保留到子程序結束為止。父視窗會在明細區顯示「無法重新開啟檔案總管：…」，子程序結束後原本的 `EnsureRunning` 也會再試一次。測試：`RestoreThatThrows_StillWaitsForChild_AndReportsIt`，會確認子程序結束碼 0 的交回仍然成立。
- **02 已修正。** `ProcessEnder.ForceKill(pid, start, out bool accepted)` 會分辨兩種情況：Windows 拒絕結束要求，以及 Windows 已接受、但程式還沒退出。結束檔案總管時，如果 Windows 已接受但 3 秒內還沒退出，會開一條前景執行緒，用 `ProcessEnder.WaitForExit` 持續看同一個程序，最多 2 分鐘。等它真的退出後，提權模式會送出復原事件，一般模式會呼叫 `EnsureRunning`。因為是前景執行緒，所以這段時間內子程序不會先結束。測試：`ForceKill_SaysWhetherTheRequestWasAccepted`。等待退出的那條執行緒沒有自動測試：沒辦法讓測試程式在有未完成 I/O 的狀態下拖過 3 秒。
