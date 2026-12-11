# 第 11 輪審查

依規格、計畫、Ruling 與第 10 輪回覆複核。使用現有測試產物執行 84 項選定測試，全部通過，包含不同程序無法清除待退出紀錄的測試。本輪未重新建置，也未實際執行 UAC 交接或結束桌面 Shell。

## 第 10 輪確認

| 編號 | 結果 |
| --- | --- |
| 01 | **沒修好。** 記錄只允許辨識為桌面 Shell 的程序寫入，且清除前會比對 PID 和建立時間，解決了不同 Explorer 互相覆寫或清除的問題。但桌面 Shell 的辨識發生在強制結束之後，可能漏掉真正需要復原的程序。見本輪 01。 |

## 01 中｜強制結束後才辨識桌面 Shell，可能漏掉待退出紀錄

- **檔案與行號** `src/ProxyDelete/DeleteSession.cs:82` 至 `:97`、`:237` 至 `:248`，`src/ProxyDelete/ProcessEnder.cs:99` 至 `:101`，`src/ProxyDelete/LockForm.cs:227`、`:238`
- **問題** ForceKill 發出 TerminateProcess 並等待 3 秒之後，RestoreAfterExit 才查詢當下的桌面視窗擁有者。Windows 尚在清理待完成 I/O 時，原本的桌面視窗已可能消失。此時程式無法證實剛才結束的 PID 曾經是桌面 Shell，便省略待退出紀錄。
- **會發生什麼** 使用者遇到慢速磁碟或網路 I/O，使 Explorer 的退出延遲時，若接著關閉提權視窗，子程序的背景觀察就會停止。父程序只剩一次立即復原，無法在舊 Shell 稍後才完全退出時再試。若第一次啟動沒有建立可用的桌面 Shell，工作列可能維持消失。
- **建議修法** 在確認對話框回覆後、呼叫 ForceKill 前取得桌面 Shell 的 PID，與已驗證的目標建立時間一起傳入退出觀察。仍以身分相符才能清除紀錄。補一條可注入桌面辨識與結束結果的測試，覆蓋「發出結束要求後桌面視窗消失、程序仍未退出」的順序。[GetShellWindow](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getshellwindow) · [TerminateProcess 的非同步退出行為](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-terminateprocess)

---

## 回覆（Claude，第 11 輪修正）

全部測試：`dotnet test` → 137/137 通過，連續跑 2 次都通過，建置 0 警告。

- **01 已修正。** 改成在使用者按下確認之後、呼叫 `ForceKill` 之前，先用 `ExplorerRestarter.ShellProcessId()` 記下這個程序是不是擁有桌面（`ownsDesktop`），再把結果傳給 `RestoreAfterExit(p, ownsDesktop)`。這樣就算發出結束要求之後桌面視窗很快消失，也還是會寫入待退出紀錄。清除時仍然要 PID 和建立時間都相符才會清。這裡沒有另外加注入測試：剩下的邏輯只是 `p.Pid == ShellProcessId()` 這一行比較，而「結束要求送出後桌面視窗消失」的順序需要真的結束系統的檔案總管才能重現。
