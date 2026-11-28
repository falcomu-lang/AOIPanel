# AOI 離線還原版 R2

原始碼標籤為 `offline-r2-20261128`，提交為 `0d219b1390f8bdb265bb743b6bba14647dad52af`。此版包含每機最多三幅的跨盤排程、格線校正、單雙三機配方與測試原圖。現場相機、米輪、DI 與正式檢測 DLL 使用各自的安裝及驗收流程。

## 直接啟動

在 Windows x64、.NET Framework 4.7.2 以上的電腦上，將 [離線程式 ZIP](AoiStation-offline-x64.zip) 解開至新資料夾，執行 `AoiStation.exe`。選「離線回放」及「僅取像」。要操作隨版本保存的三機範例，可從下方原始碼副本的 `samples\三機16384x20000` 載入主配方及三張 TIFF。僅取像盤顯示「未檢測」。

## 從完整備份還原並重跑

本機交付包位於專案內 `備份交付\AOI-offline-r2`。其中的 `source.bundle` 包含完整 Git 歷史、原始碼、配方範例、測試資料與當時已提交的驗收紀錄。EXE 壓縮包可單獨使用。先以 `Get-FileHash -Algorithm SHA256` 逐一比對 [SHA256SUMS.txt](SHA256SUMS.txt)。清單第三列對應解壓後的 EXE。

在正式專案根目錄執行下列指令。`TestRuns\r2-new` 須為新的目錄。建置使用 Visual Studio MSBuild、.NET 桌面工具及 4.7.2 targeting pack。

```powershell
git clone --branch offline-r2-20261128 .\備份交付\AOI-offline-r2\source.bundle .\TestRuns\r2-new
Set-Location .\TestRuns\r2-new
git rev-parse HEAD
git fsck --full --no-dangling
$env:SaperaManaged = Join-Path $PWD 'no-sdk\Sapera.dll'
$env:VisionAutoLibs = ''
$env:Lsi8181Dll = ''
.\verify.ps1
.\Acceptance\bin\x64\Release\Acceptance.exe .\TestRuns\overlap --schedule-full
.\Acceptance\bin\x64\Release\Acceptance.exe .\TestRuns\history --triple-full
.\verify.ps1 -Soak
.\verify.ps1 -LargeImages
```

這三個環境變數只用於目前 PowerShell 工作階段。每次重跑專項時使用新的測試輸出目錄。完整回歸中的中斷測試會終止它自己啟動的測試寫入程序，再開新的程序核對歷史盤號、有效行及還原像素。

## 檢查跨盤是否真的同時運算

在[跨盤實測輸出](schedule-full.txt)找 `FULL overlap`，可看到同時運算的幅數及 A、B 兩個盤號。測試暫扣每機 A 盤的第 38、39 幅回傳，再檢查同一支相機已開始 B 盤第 1 幅。當該相機的三個名額都在使用中，新盤仍能收圖，B1 在下一個名額釋出時開始。[雙盤畫面](full-size-overlap.png)

要單獨重測第 17 幅還在運算時，第 18 幅能否先完成，可在還原副本建置後執行下列指令。它使用能暫停與放行指定幅的測試核心，會同時驗證積壓警示與歷史歸屬。

```powershell
.\Acceptance\bin\x64\Release\Acceptance.exe .\TestRuns\schedule-order --inspection-schedule
```

僅取像回放的範例與模擬核心排程各自有獨立盤號。[逐格點選紀錄](slots.csv)的 `page` 欄區分監控與歷史；`column` 是整盤列號，`camera` 和 `localColumn` 是點選後顯示的來源相機及機內列號。[三機回放及像素比對](triple-full.txt)

## 本版驗收結果

| 項目 | 結果與證據 |
|---|---|
| 還原與 Windows 回歸 | 通過。還原提交與交付 EXE 相符，T01～T05、亂序回傳、警示、跨盤及四種程序中斷復原均通過。[還原雜湊](restore.txt) · [Windows 回歸](windows.txt) |
| 三機全尺寸、監控與歷史 | 通過。A38、A39 仍在運算時三機都已開始 B1，兩盤六張 TIFF 吻合。僅取像測試中監控及歷史各點 90 格，單步 40 次。[送檢時序](schedule-full.txt) · [逐格回放](triple-full.txt) |
| 三機大圖其他入口 | 通過。[取像及回放](large-images.txt)、[模擬設備連續三盤](large-equipment.txt)、[單拍調機與波形](large-tuning.txt)、[高熵圖](large-noise.txt)均保存並驗證解碼像素。 |
| 慢磁碟首輪 | 失敗。30 次中受理 23 盤；第 30 次到達時兩盤仍占用容量，拒收原因已記錄。69 張 TIFF 正確。慢磁碟刷新最久 600 ms。[輸出](soak-first.txt) · [觸發](soak-first-offers.csv) · [逐次事件](soak-first-events.jsonl) · [像素](soak-first-pixels.csv) |
| 慢磁碟獨立複測 | 通過。相同程式及容量，正常、慢磁碟及恢復階段各受理 10、4、10 盤；72 張 TIFF 像素吻合、6 次拒收皆可追溯、待寫歸零。慢磁碟刷新最久 218 ms。[輸出](soak-repeat.txt) · [觸發](soak-offers.csv) · [逐次事件](soak-events.jsonl) · [像素](soak-pixels.csv) |

本次使用同機不同目錄模擬備份還原。正式 DLL 的多實例效能與檢出能力待 DLL；目標 IPC 持續節拍、DI 脈寬、雙機首行同步及實體斷電復原待實機。
