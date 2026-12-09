# AOI 試跑版交接

本次交付供公司在 Windows x64 做離線回放及實機僅取像試跑。GitHub 發行標籤為 `v1.14`，原始碼 ZIP、執行檔及 Git bundle 的版本可從外層 `COMMIT.txt` 核對。操作手冊 Word 與 PDF 同為 v1.14，寫入逾時與復歸圖解在第 53 頁。

## 帶入公司的檔案

| 要做的事 | 使用的檔案 |
|---|---|
| 直接開啟試跑 | 發行頁的 `AOI-FieldTrial-20261209-v1.14.zip`，解壓後執行 `App\OpenTrial.cmd` |
| 離線修改與建置 | 發行頁的 Source code (zip)，或試跑包內的 `AOIPanel-source.zip` |
| 保留 Git 歷史與回退 | 試跑包內的 `AOIPanel-source.bundle`、`COMMIT.txt` 及 `SHA256SUMS.txt` |
| 複製驗收樣板與答案 | `Samples\六條長件與現場驗收包.zip`，內含雙機／三機主配方、七張原圖、答案及現場紀錄表 |
| 查本版驗收 | 試跑包內的「驗收」與「交接」資料夾，包含原始測試輸出及試跑摘要 |

執行檔使用 Windows 10／11 x64 與 .NET Framework 4.7.2 或相容的 4.8。建置另外需要已安裝 Visual Studio 或 Build Tools 的 .NET 桌面建置工具及 .NET Framework 4.7.2 targeting pack。公司電腦若尚未安裝，請一起帶入公司核准的離線安裝媒體。專案採傳統 csproj，使用本機 MSBuild，離線取像建置使用系統框架參考。

## 建置、啟動與驗收

從 GitHub 下載的原始碼 ZIP 建議解壓到短路徑，例如 `D:\AOISrc`。在含 `AOI.sln` 的目錄開啟 PowerShell。

```powershell
.\build.ps1
.\AoiStation\bin\x64\Release\AoiStation.exe --station-data .\TestRuns\CompanyTrial\StationData --history .\TestRuns\CompanyTrial\History
```

只要啟動發行成品，可將試跑包解壓到 `D:\AOITrial`，開啟 `App\OpenTrial.cmd`。啟動批次將站台設定和歷史放在該包的 `App\StationData` 與 `App\History`。在無正式檢測元件的公司練習機可免密碼啟動，離線回放與僅取像結果顯示「未檢測」。請把試跑歷史與線上原有歷史各自保管。

```powershell
.\verify.ps1
.\Acceptance\bin\x64\Release\Acceptance.exe .\TestRuns\CompanyWriteStall --write-stall
.\Acceptance\bin\x64\Release\Acceptance.exe .\TestRuns\CompanyLongStrips --long-strip-field
```

每次驗收使用新目錄。15 秒逾時專項會依次扣住 CAM 2 行紀錄與整機 TIFF，並驗證監控、停止、新盤拒收、解除卡住及依盤號查回。六條長件專項驗證 6 列 × 1 行、雙機 3＋3 列、三機 2＋2＋2 列。可用「樣板」ZIP 手動載入配方與對應 TIFF，再從歷史以原設定回放。

## 實機、廠商元件與外部驗收

試跑包的 `CaptureBridge\AoiHardware.dll` 是專案自行建置的相機介接器。實機使用前，依指定 IPC 的現場設定準備授權的 Sapera、米輪、DI 驅動、CCF 與線掃描參數。此版先用「實機取像／僅取像」驗收 DI、Compare、雙機首行、40 幅停拍、三機節拍與受控斷電。現場驗收步驟及記錄表隨六條長件樣板包附上。

廠商 SDK、執行 DLL、實機參數與正式 Recipe 資源由相應負責人從公司授權位置取用。接正式 VisionAuto 時需取得正式 x64 SDK、參考組件、原版 IntegrationTemplate 授權流程、完整 Recipe 及有答案的實物樣本，再做逐枚判定及放行驗收。詳細建置、相依檔位置及授權步驟見操作手冊第 45～46 頁。

## 接手與復原順序

1. 先讀 [PROGRESS.md](../PROGRESS.md) 與 [AGENTS.md](../AGENTS.md)，核對工作目錄版本、現有修改、最近驗收及第一項未完成工作。
2. 開盤、收行與封存優先看 `AoiStation/Core/Station.cs`、`ArchiveWrites.cs`、`InterruptedArchive.cs`。寫入逾時的畫面入口在 `AoiStation/Views/MainWindow.Readiness.cs`，停止交接在 `MainWindow.Devices.cs`。`Acceptance/DiskWriteStall.cs` 可重現故障；`Acceptance/LongStripField.cs` 可核對樣板與回放。
3. 逾時時記下畫面盤號、相機與階段。停止後等待在途寫入。磁碟恢復後原作業接續，依盤號在歷史核對有效行。若程序已中斷，依手冊第 34 頁用中斷盤對帳核對已落盤資料。
4. 需要還原 Git 歷史時，將 bundle 複製到公司電腦，在新的目錄執行 `git clone --branch main .\AOIPanel-source.bundle D:\AOIRestore`，並查 `git rev-parse HEAD`。以獨立目錄保存升級前的站台設定及歷史。先前 GitHub 發布原始碼可用 `45b1dfd` 還原，前一個本機試跑包以其原始備份 `7de9e2d` 辨識。
5. 下一個關卡是現場僅取像與實體斷電。正式 DLL 到件後，另用已知 NG 與正常樣本做放行驗收。操作畫面或步驟變更時，同次更新 Word、PDF、截圖、目錄與版號。
