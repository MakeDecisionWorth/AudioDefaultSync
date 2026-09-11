# AudioDefaultSync

常駐系統匣的小工具。當 Windows 的**預設音訊裝置**（「作為音訊使用」）變更時，自動把對應的**預設通訊裝置**（「作為通訊使用」）設成同一個。

輸出（喇叭／耳機）與輸入（麥克風）各自獨立處理：換喇叭只會同步喇叭的通訊裝置，換麥克風只會同步麥克風的通訊裝置。

---

## 系統需求

- Windows 10 / 11 x64
- 執行 `publish` 版本不需安裝 .NET（self-contained 單檔）

## 安裝與使用

1. 取得 `AudioDefaultSync.exe`（見下方「建置」，或 `publish/` 目錄）。
2. 放到任何固定位置，例如 `%LOCALAPPDATA%\Programs\AudioDefaultSync\`。
   > 之後若要移動位置，請先關閉「開機時啟動」再移動，移動後重新勾選一次，登錄檔中的路徑才會更新。
3. 直接執行。程式沒有主視窗，只會在系統匣出現一個喇叭圖示。

### 系統匣選單

| 項目 | 說明 |
|---|---|
| 輸出: … / 輸入: … | 目前的預設裝置（唯讀顯示） |
| 暫停同步 / 恢復同步 | 暫停時完全不動任何裝置設定，狀態會記住 |
| 開機時啟動 | 寫入 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` |
| 顯示通知 | 關閉後同步時不再跳氣泡通知 |
| 開啟記錄檔 | 以預設文字編輯器開啟 `log.txt` |
| 結束 | 解除註冊事件回呼後結束 |

圖示為藍色代表同步中，灰色代表已暫停。

### 檔案位置

```
%LOCALAPPDATA%\AudioDefaultSync\settings.json   設定
%LOCALAPPDATA%\AudioDefaultSync\log.txt         記錄（約 1 MB 滾動，保留一份 log.old.txt）
```

---

## 建置

需要 .NET 8 SDK 或更新版本（本專案以 .NET 9 SDK 建置 `net8.0-windows` 目標驗證過）。

一般建置：

```bash
dotnet build AudioDefaultSync.sln -c Release
```

產生 x64 single-file self-contained exe（輸出到 `publish/AudioDefaultSync.exe`，約 63 MB）：

```bash
dotnet publish src/AudioDefaultSync/AudioDefaultSync.csproj -c Release -o publish
```

RID、self-contained、single-file 等設定都寫在 `AudioDefaultSync.csproj` 裡，不需額外參數。

> **不要啟用 trimming。** 這個程式完全建立在 COM interop 上，trimming 會把 interop 需要的型別資訊移除。`PublishTrimmed` 已明確設為 `false`。

### 診斷工具 `AudioDefaultSync.Probe`

同一個方案裡附帶一支 console 工具，與主程式共用完全相同的 interop 宣告：

```bash
dotnet run --project src/Probe -- defaults   # 印出兩個 flow × 三個 role 目前的裝置
dotnet run --project src/Probe -- list       # 列出所有端點（含 id 與狀態）
dotnet run --project src/Probe -- listen     # 即時印出 IMMNotificationClient 事件
dotnet run --project src/Probe -- diag       # 逐一測試 PolicyConfig 的 CLSID/IID 組合
dotnet run --project src/Probe -- selftest   # 實際切換通訊裝置再還原，驗證 vtable 正確
```

驗收測試 1–2 可以用 `defaults` 取代目視檢查 `mmsys.cpl`。

---

## 實作說明

### 使用未文件化的 API

Windows **沒有**公開 API 可以設定預設音訊裝置。本程式與 NirCmd、SoundVolumeView、AudioDeviceCmdlets、EarTrumpet 一樣，使用未文件化的 `IPolicyConfig::SetDefaultEndpoint`。

**未來的 Windows 版本可能讓這個介面失效。** 監聽端（`IMMNotificationClient`）則是微軟公開文件化的 API，不受影響。

### CLSID / 介面的實測結果

實測 Windows 11 build 26200 (x64)，`CLSID_PolicyConfigClient` 已經**不再**提供 `IPolicyConfig`：

| CLSID | 介面 | 結果 |
|---|---|---|
| `CLSID_PolicyConfigClient` (`870af99c…`) | `IPolicyConfig` (`f8679f50…`) | `E_NOINTERFACE` |
| `CLSID_PolicyConfigClient` | `IPolicyConfigVista` (`568b9108…`) | `E_NOINTERFACE` |
| `CLSID_PolicyConfigVistaClient` (`294935ce…`) | `IPolicyConfigVista` | **`S_OK`** |

因此後備邏輯是走 **CLSID 與 IID 的組合**，而不只是換介面。程式啟動時會依序嘗試四種組合，並把實際採用的組合寫進記錄檔：

```
INFO  policy config interface: CLSID_PolicyConfigVistaClient + IPolicyConfigVista
```

如果之後在別台機器上失效，第一步請先看這一行，再用 `Probe diag` 確認。

### 事件行為

實測發現，**一次 `SetDefaultEndpoint` 呼叫會同時觸發 `eConsole` 與 `eMultimedia` 兩個通知**；而 Windows 設定 App 切換一次裝置會做兩次寫入，所以單一次使用者操作實際上會收到 **4 個事件**（其中 2 個是 `eMultimedia`），全部落在約 80 ms 內。

因此程式：

- 只對 `role == eMultimedia` 採取動作，`eConsole` 與 `eCommunications` 僅記錄；
- 用 250 ms 的靜默期（debounce）把整串事件收斂成一次動作，每個 flow 只處理最後一次；
- 另外記住「自己剛剛寫入的 (flow, deviceId)」2 秒，作為迴圈防護的第二道保險。

所有 MMDevice 與 PolicyConfig 呼叫都集中在一條專屬的 MTA 背景執行緒上。回呼本身只把事件丟進佇列——微軟文件明確禁止在 `IMMNotificationClient` 回呼中回頭呼叫 MMDevice API。
