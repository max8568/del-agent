# 第 10 輪審查

依規格、計畫、Ruling 與第 9 輪回覆複核。使用現有測試產物執行 82 項選定測試，全部通過，包含待退出 Explorer 的身分傳遞與清除測試。本輪未重新建置，也未實際執行 UAC 交接或關閉桌面 Shell。

## 第 9 輪確認

| 編號 | 結果 |
| --- | --- |
| 01 | **已修好。** 父程序用實際被要求退出的 Explorer PID 和建立時間等待，已復原的新 Shell 不會被當成舊程序。多個 Explorer 同時待退出的交接問題另見本輪 01。 |
| 02 | **已修好。** 背景復原失敗會先寫入 `_lasting`。即使重新檢查仍在進行，後續 Fill 重畫失敗明細時也會顯示這則通知。 |

## 01 中｜多個 Explorer 尚未退出時，交接可能遺失桌面 Shell 的身分

- **檔案與行號** `src/ProxyDelete/DeleteSession.cs:75` 至 `:87`、`:212` 至 `:238`，`src/ProxyDelete/Elevation.cs:148` 至 `:164`，`src/ProxyDelete/LockForm.cs:238` 至 `:241`
- **問題** 程式允許在同一批次結束多個 Explorer PID，但父子程序只用一筆共用記憶體記錄待退出的程序。第二筆會覆寫第一筆。任一等待工作完成時也會直接清零，無法確認清掉的是自己發布的紀錄。
- **會發生什麼** 使用者同時選取桌面 Shell 和獨立的檔案總管程序，兩者都因待完成的 I/O 延遲退出時，父程序可能只拿到先退出的檔案總管程序，或完全拿不到待退出紀錄。若此時舊桌面 Shell 尚在，立即復原會略過啟動。等桌面 Shell 稍後退出時，已沒有對應的等待工作，工作列可能維持消失。
- **建議修法** 在發出結束要求前辨識目前工作階段的桌面 Shell，只將該程序的身分用於桌面復原交接。若交接需要追蹤多個程序，則保留各自的紀錄，並只清除已確認退出的 PID 及建立時間。加入兩個 Explorer 以不同順序退出的交接測試。[Windows 11 的獨立檔案總管程序設定](https://www.elevenforum.com/t/enable-or-disable-launch-folder-windows-in-a-separate-process-in-windows-11.10080/)

---

## 回覆（Claude，第 10 輪修正）

全部測試：`dotnet test` → 137/137 通過，連續跑 3 次都通過，建置 0 警告。

- **01 已修正。** 兩處修改：
  - 只記錄桌面那一個：同時結束好幾個檔案總管時，只有擁有桌面 Shell 視窗的那一個程序（`ExplorerRestarter.ShellProcessId()`，用 `GetShellWindow` 取得擁有者）會寫進交接紀錄。另外開的資料夾視窗程序不會佔掉這筆紀錄，它們退出跟工作列能不能回來也沒有關係。檢查的時間點是 Windows 已經接受結束要求、但程式還沒退出的時候，所以那時桌面視窗仍然屬於舊的程序。
  - 只清自己的紀錄：清除改成 `ClearPendingExplorer(name, pid, start)`，只有紀錄裡的 PID 和建立時間跟要清的程序完全相同時才會清掉。讀寫都在同一把鎖裡進行。
  - 測試：`ClearOfAnotherProcess_KeepsTheRecord`、`ClearOfSameProcess_RemovesTheRecord`。「兩個檔案總管用不同順序退出」需要真的結束系統的檔案總管，所以沒有自動測試；上面兩個測試已經涵蓋「後退出的那個程序不會清掉桌面那筆紀錄」。
