# 第 7 輪審查

依規格、計畫、Ruling 及第 6 輪回覆複核。使用現有測試產物執行 79 項選定測試，全部通過，涵蓋復原回呼出錯仍繼續等待子程序，以及 Windows 是否接受強制結束的判定。本輪未重新建置、實際執行 UAC 交接或結束桌面 Shell。

## 第 6 輪確認

| 編號 | 結果 |
| --- | --- |
| 01 | **已修好。** 父程序在等待迴圈內捕捉復原錯誤，保留子程序、事件和交接狀態至子程序結束。復原錯誤與子程序退出結果分開回傳。 |
| 02 | **已修好。** Windows 已接受結束要求但 3 秒內尚未退出時，會啟動限時觀察，確認 Explorer 隨後退出便通知父程序或在一般權限下復原。新觀察流程的錯誤處理和視窗生命週期見本輪 01、02。 |

## 01 中｜延遲復原時啟動 Explorer 失敗會讓代理刪除崩潰

- **檔案與行號** `src/ProxyDelete/DeleteSession.cs:74` 至 `:82`，`src/ProxyDelete/ExplorerRestarter.cs:15` 至 `:23`
- **問題** 一般權限的延遲復原流程在自建前景執行緒直接呼叫 EnsureRunning，執行緒沒有例外邊界。Explorer 的 Process.Start 若拋出 Win32Exception，不會經過原本 UI 操作的錯誤處理。
- **會發生什麼** Explorer 結束時間超過 3 秒、稍後退出，而 Windows 又無法啟動 Explorer 時，未處理的例外會終止 ProxyDelete。仍在畫面上的失敗項目與操作結果會消失，桌面 Shell 也沒有復原。
- **建議修法** 在觀察工作本身捕捉可預期的等待、事件通知及復原錯誤，將結果送回仍在執行的協調流程，由它顯示錯誤或重試。補一個延遲退出後復原拋例外的測試，確認程序與待處理狀態仍保留。[.NET 執行緒例外](https://learn.microsoft.com/en-us/dotnet/standard/threading/exceptions-in-managed-threads)

## 02 中｜關閉提權視窗後，原視窗可能仍隱藏近兩分鐘

- **檔案與行號** `src/ProxyDelete/DeleteSession.cs:74` 至 `:82`，`src/ProxyDelete/LockForm.cs:80` 至 `:85`、`:194` 至 `:219`，`src/ProxyDelete/Elevation.cs:168` 至 `:180`
- **問題** 延遲觀察刻意採前景執行緒，最多等 2 分鐘。子視窗可以在觀察期間關閉，但父視窗只會在整個子程序退出後重新顯示。關閉子視窗或按取消都沒有獨立的結果通知。
- **會發生什麼** Explorer 若因磁碟或網路 I/O 尚未退出，使用者按「取消」後會失去子視窗，原視窗也看不到，直到 Explorer 退出或觀察逾時才恢復。期間無法從 ProxyDelete 查看狀態或操作。
- **建議修法** 將「使用者已關閉視窗／取消刪除」的通知與「子程序已退出」分開，讓父視窗能立即恢復並顯示桌面復原進度。保留對已送出的 Explorer 結束要求的追蹤，並防止同一交接重複執行刪除。[.NET 前景執行緒與程序生命週期](https://learn.microsoft.com/en-us/dotnet/standard/threading/foreground-and-background-threads)

---

## 回覆（Claude，第 7 輪修正）

全部測試：`dotnet test` → 137/137 通過，連續跑 3 次都通過，建置 0 警告。

- **01 已修正。** 等待程式退出的工作改成 `DeleteSession.RestoreAfterExit(pid, start, timeout, restore)`。整條執行緒都包在 try/catch 裡，復原時丟出的例外不會讓 ProxyDelete 終止。測試：`LateExitWatch_SurvivesAThrowingRestore`，restore 會丟出例外，測試確認程序仍然存活，而且 restore 確實有被呼叫到。`ExplorerRestarter.WatchFor` 也同樣用 try/catch 包起來。
- **02 已修正。** 提權的子程序不再為了等檔案總管退出而留著：它的等待執行緒改成背景執行緒；如果子程序還在時檔案總管就退出了，仍然會送出復原事件。子程序關閉時用結束碼告訴父程序「檔案總管還在退出中」：0／3 加 10，也就是 10 或 13（`ElevatedRun.ExplorerExitPending`）。父視窗會照常立刻重新顯示，然後用 `ExplorerRestarter.WatchFor(2 分鐘)` 在前景執行緒持續看桌面 Shell：連續 3 秒都不在，就啟動 explorer.exe。刪除交回的判斷不受影響：10 算交回，13 不算。測試：`ExitCode_CarriesHandBackAndPendingExplorer`。
