# 代理刪除（ProxyDelete）

Windows 說檔案「正在使用中」而刪不掉時，這個工具會列出是哪些程式佔住它，讓你選擇結束那些程式，然後刪除。

它是檔案總管右鍵選單裡的一個項目，檔案和資料夾都能用，也可以一次選多個。

## 安裝

需要 64 位元的 Windows 11 和 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。如果只是執行已經建好的 exe，裝 .NET 10 Desktop Runtime 就夠了。

1. 在專案根目錄建置：

   ```powershell
   dotnet publish src/ProxyDelete -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
   ```

2. 加入右鍵選單，不需要系統管理員權限：

   ```powershell
   .\publish\ProxyDelete.exe --install
   ```

選單記錄的是 exe 目前的位置。搬動 exe 之後，要在新位置重新執行一次 `--install`。

要從右鍵選單移除：

```powershell
.\publish\ProxyDelete.exe --uninstall
```

## 使用

1. 在檔案或資料夾上按右鍵，選「顯示其他選項」→「代理刪除」。按住 Shift 再按右鍵，可以直接打開完整選單。
2. 刪得掉的話，項目會放進資源回收筒，不會跳出視窗。
3. 刪不掉的話，會跳出視窗列出佔用的程式。勾選要結束的程式，再按「結束勾選的程式並刪除」。

結束程式的方式：

| 程式 | 做法 |
|---|---|
| 有視窗的程式 | 先請它自己關閉，跟按右上角的 X 一樣，所以它可以問你要不要存檔。5 秒後還在執行，才問你要不要強制結束 |
| 沒有視窗的程式 | 直接問你要不要強制結束。沒存檔的內容會遺失 |
| 檔案總管 | 先問過你才結束。所有檔案總管視窗會關閉，工作列會消失幾秒，之後自動重新開啟 |
| Windows 核心、Windows 服務、防毒軟體等受保護的程式 | 不能結束，視窗會寫出原因 |

### 查不到佔用的程式時

一般權限查不到權限較高的程式和部分系統服務。這時按「以系統管理員身分重新檢查」，同意 UAC 之後會開啟另一個視窗重新檢查。

系統管理員視窗只負責結束程式，不會刪除任何東西。勾選的程式都結束之後，它會自己關閉，由原本的視窗刪除。

## 使用前要知道的事

- **沒有資源回收筒的位置**（例如網路磁碟）：程式設定成由 Windows 先問你要不要永久刪除。這個情況還沒有實際測試過。
- **刻意不檢查的程式**：查檔案佔用時會跳過 `lsass.exe`、Microsoft Defender 等敏感程式，避免被資安軟體當成攻擊行為。如果是它們佔住檔案，可能會查不到。
- **超過 5000 個檔案的資料夾**：不使用 Restart Manager 查詢，只靠另外兩種方法，所以可能漏掉載入了資料夾裡 DLL 的程式。
- **結尾是點或空白的名稱**：不會刪除，因為 Windows 會把它解讀成另一個路徑。

## 開發

```powershell
dotnet test
```

測試會啟動 `tests/LockHolder` 這個小程式來佔住暫存檔，過程中可能短暫出現視窗，也會把一些暫存檔放進資源回收筒。

| 位置 | 內容 |
|---|---|
| `src/ProxyDelete` | 主程式（C#、WinForms） |
| `tests/ProxyDelete.Tests` | 測試（xUnit） |
| `tests/LockHolder` | 測試用的佔用程式 |
| `docs/superpowers/specs` | 設計文件：為什麼這樣做、哪些事不做 |
| `docs/reviews` | 每一輪程式碼審查的紀錄 |

查佔用的程式時，同時用三種方法，再把結果合併：

- **Restart Manager**（`RestartManagerProbe.cs`）：Windows 內建的查詢功能，也查得到把檔案當成 DLL 或 EXE 載入的程式。
- **掃描系統裡開啟中的檔案**（`HandleProbe.cs`）：查得到資料夾本身被開著的情況，例如命令列視窗的目前目錄停在裡面。
- **比對執行檔位置**（`ImageProbe.cs`）：找出 exe 放在目標資料夾裡、而且正在執行的程式。
