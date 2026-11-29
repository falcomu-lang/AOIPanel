# 檢測 DLL 耐久與三機並行測試

在專案根目錄執行以下指令。需要 Windows x64、Visual Studio MSBuild 及 .NET Framework 4.7.2 targeting pack，可離線建置。

```powershell
.\Tools\DllEndurance\verify.ps1
.\Tools\DllEndurance\compare.ps1
```

`verify.ps1` 產生獨立的 `EnduranceFixture.dll`、工作程序及監看工具，建立兩張 64 × 500 Gray8 原始分幅，在新的 `TestRuns/endurance-時間` 目錄保留計畫、輸入和案例報告。測試配方內的數字是 DLL **實例自己的呼叫計數**。單實例案例只允許建立一個 Inspector。調整 `repeated-recipe.json` 的序號即可改變受控錯誤，用 `repeated-plan.json` 的 `Calls` 調整呼叫總數。正式產品配方由調機工具維護。

### 比較每機 1、2、3 個 Inspector

`compare.ps1` 在 `TestRuns/parallel-時間` 建立同一組已知 OK、NG 原始分幅，再依序啟動三個獨立批次。各批次模擬三機，在一個 x64 工作程序內建立 3、6、9 個 Inspector，將全站 100000 次平均分給各實例。每個實例在專屬執行緒建立和呼叫，獨占輸入陣列。每組送入兩圖各 50000 次，逐次檢查輸入像素總和及預期的 Pass、Grade。配方與兩張圖另有 SHA-256 可核對。

- `comparison.csv` 記錄每組完成次數、牆鐘秒數、每秒呼叫、程序私有記憶體取樣峰值（MiB）、DLL 內部觀察到的同時呼叫峰值及異常率。計時從所有實例準備好開始，包含複製影像、呼叫和寫入逐筆紀錄。父程序每約 100 ms 對同一子程序取樣一次。
- `clean-3/6/9` 使用無注錯配方。另有 `control-3/6/9`，每個實例跑 16 次，第 7 次依相機注入 Error、例外或已知判定反轉。控制組第一幅使用同步屏障，檢查所有實例真的同時進入 DLL。控制組獨立計算速度與異常率。
- 每組根目錄的 `summary.json` 和 `anomalies.jsonl` 彙整全站。異常的 `camera`、`slot`、`instanceId`、`call`、`workloadId` 分別為相機、該相機的實例編號、執行期實例識別、實例內呼叫次序及這筆輸入在全組的固定編號。`observedUtc` 為觀察時間。每個 `cam*-inspector*` 資料夾保留原始流水，`fixture-counters.json` 由測試 DLL 獨立計數供核對。
- 正式範本完成下方介接後，可在計畫填入 `"InspectorsPerCamera": 1`、`2` 或 `3`，使用原配方與已知分幅執行相同的三機測試。省略此欄即使用原本的單實例模式。

單次重跑可使用以下指令，將 `$data` 換成驗收顯示的完整輸出目錄。輸出目錄須為新路徑，避免混入舊紀錄。

```powershell
$tool = '.\Tools\DllEndurance\FixtureWorker\bin\x64\Release\DllEndurance.exe'
$data = Read-Host '原測試資料夾'
& $tool (Join-Path $data 'repeated-plan.json') (Join-Path $data ('repeat-' + [guid]::NewGuid().ToString('N')))
```

### 查異常時間與次數

| 輸出 | 用途 |
|---|---|
| `plan.json`、`instance.json` | 固定本輪參數與預期值，記錄核心版本、程序 ID、單一實例識別及配方主檔和各輸入的 SHA-256。 |
| `calls.jsonl` | 每次呼叫前寫入並刷新 start，完成或拋例外後寫入 end。兩筆以一開始算的 call 序號配對，image 為 plan.Images 從 0 開始的索引。ms 用 Stopwatch 計算。 |
| `anomalies.jsonl` | 每個異常呼叫一列，包含序號、輸入、預期值、實際 Grade／Pass／Error、例外、開始時間、逾時門檻時間、觀察與回傳時間。 |
| `summary.json` | 計畫次數、實際呼叫、完成或拋例外的次數、異常總數與百分比、第一次與最後一次異常、最長連續異常、各原因次數、程序退出碼。 |
| `resources.csv` | 建立實例後、每千次及最後一次的程序私有記憶體與控制代碼數，供觀察長跑趨勢。 |

異常率以有 start 的實際次數為分母，零次時顯示 null。已知 NG 的輸入正確回傳 NG 算正常。若同一呼叫超時且回傳 Error，異常總數加一，兩個原因各加一。達到 TimeoutMs 後仍可等候同一實例返回，保留完整耗時。超過 AbortAfterMs 無任何呼叫紀錄進展時，由父程序終止本次工作程序，留下最後在途的序號。監看間隔為 100 ms，第一筆呼叫前至少容許 120 秒供密碼檢查及初始化。各欄時間以 UTC 記錄；未返回的呼叫以父程序觀察到退出的時間結案。

```powershell
$r = Join-Path $data 'repeated'
Get-Content (Join-Path $r 'summary.json') -Raw -Encoding UTF8 | ConvertFrom-Json
Get-Content (Join-Path $r 'anomalies.jsonl') -Encoding UTF8 | ForEach-Object {
    $a = $_ | ConvertFrom-Json
    [pscustomobject]@{Call=$a.call; LocalTime=([datetimeoffset]$a.observedUtc).ToLocalTime(); Reason=$a.reasons -join '+'; Ms=$a.elapsedMs}
}
```

監看工具結束碼 0 表示跑完且無異常，2 表示跑完但有異常，3 表示設定、啟動、報告或執行中斷。外層 `verify.ps1` 逐項核對**預先指定**的序號、原因、分母、比率與連續次數，全部符合才回傳 0。

### 正式 DLL 到位時

1. 以已授權的 IntegrationTemplate 副本作為正式工作程序。在舊式 csproj 中、匯入 Microsoft.CSharp.targets 之前，加入指向本工具 `EnduranceWorker.targets` 的 Import。它只帶入共用計時工具和 [Inspector 轉接碼](InspectorAdapter.cs)。沿用範本既有的 x64、HintPath 及複製全部廠商 DLL 的設定。
2. 保留範本在任何影像功能之前執行的 `LargeImage.RaiseOpenCvIoLimit()` 及原有 `CheckPassword()` 成功分支。於初始化及驗證都成功後、原本示範檢測之前加入下列分支。範例適用回傳 void 的 Main；回傳 int 的 Main 可直接回傳 Run 的結果。監看工具以環境變數指定該次報告資料夾，密碼仍由正式範本取得。
3. 準備一份計畫 JSON，`Provider` 填 `VisionAuto`，`Recipe` 指向原配方，保留所有同資料夾資源。依下例輸入實際送檢的 Gray8 或 BGR8 原始位元組，可含重疊行，單檔大小須為 Stride × Height。每張圖都要填入已知 Grade、Pass。路徑相對於計畫檔，Device 可選 Cpu、OpenCL 或 DirectML。先以 CPU 和已知輸入建立基準。
4. 用同一個 `DllEndurance.exe`，第三個參數指定編譯好的正式工作程序。在正式範本上驗過密碼、像素及版本後才執行長跑。正式工作程序必須回報 VisionAuto，提供 FixtureWorker 會留下零次呼叫的啟動失敗紀錄。

```csharp
if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(AoiEndurance.Worker.RunFolderVariable)))
{
    Environment.ExitCode = EnduranceIntegration.InspectorAdapter.Run("VisionAuto");
    return;
}
```

```json
{
  "Provider": "VisionAuto", "Device": "Cpu", "Calls": 100000,
  "TimeoutMs": 30000, "AbortAfterMs": 120000,
  "Recipe": "recipe/part.json",
  "Images": [
    {"File":"inputs/ok.raw","Width":16384,"Height":500,"Stride":16384,"Channels":1,"ExpectedPass":true,"ExpectedGrade":"OK"},
    {"File":"inputs/ng.raw","Width":16384,"Height":500,"Stride":16384,"Channels":1,"ExpectedPass":false,"ExpectedGrade":"NG"}
  ]
}
```

```powershell
& $tool 'D:\Endurance\plan.json' 'D:\Endurance\run-001' 'D:\VisionAutoWorker\IntegrationTemplate.exe'
```

每個執行緒重用自己的 Inspector，配方固定，逐次從原始影像恢復送入的位元組。單筆耗時涵蓋 InspectRaw 和結果轉接。九實例的永久等待對照會讓 CAM 2 第二個實例的第 16 次呼叫停住，核對監看工具能識別這筆在途呼叫，以及另外八個已完成的實例。正式精度、效能與資源趨勢需使用實際 DLL、影像及配方量測。
