# VisionAuto 逐幅橋接進度

## 2026-12-09　廠外 SDK v0.8.19.0

選「實機取像」時，STUB 模擬介接器只允許「僅取像」。監控會鎖定操作模式並提示「模擬 DLL · 僅取像」。實機啟動和開盤入口也會攔截模擬檢測請求，正式授權及產品判定仍須實檔驗證。離線回放與共用 Compare 模擬可繼續使用 STUB 取得逐幅練習結果。操作圖解見手冊 v1.12 第 51 頁。[實機模式驗收畫面](evidence/sdk-deployment-guard-20261209/SDK-equipment-lock.png) · [回歸結果](evidence/sdk-deployment-guard-20261209/sdk.txt)

廠外開發包提供 `VisionAuto.Sdk.dll`，由 AOI 原有的隔離檢測工作程序載入。各工作程序以 CPU 初始化一次，重用自己的 Inspector，以 `InspectRaw(byte[])` 送 Gray8 或 Bgr24 像素。配方先核對 JSON 格式，再檢查 SDK 的 `RecipeProblems`。畫面及逐盤歷史均標示「VisionAuto 模擬模式（STUB，SDK 0.8.19.0）」。

先完整解壓 GitHub 的專案 ZIP，再將供應方的整個 `VisionAuto_廠外開發包_v0.8.19.0` 資料夾複製到 `AOI.sln` 同一層。專案 ZIP 內含介接程式與驗收工具。若 SDK 已在電腦的其他位置，可將第一行改成該位置的 `SDK_模擬版` 資料夾。在專案根目錄執行，並指定一個尚未存在的輸出目錄。腳本編譯獨立介接器、複製同層 SDK 相依 DLL、比對來源和輸出的檔案雜湊，並使用供應方的範例配方建一組練習資料。加 `-Windows` 會從 WPF 操作開盤、重開歷史並截圖。

```powershell
$sdk = '.\VisionAuto_廠外開發包_v0.8.19.0\SDK_模擬版'
$demo = '.\TestRuns\VisionAutoSdkDemo'
.\Tools\VisionAutoSdk\build-demo.ps1 -SdkDirectory $sdk -Output $demo -Windows
& "$demo\OpenSdkDemo.cmd"
```

在「歷史查閱」搜尋 `WPF-SDK` 可查看四筆逐幅結果。要再跑一盤，查 `SDK-INPUT`、按「以原設定回放」，回監控選「離線回放」和「生產檢測」，填新的外部盤號後按「模擬共用觸發」。DEMO 目錄的 `app\VisionAuto.Sdk.Stub.json` 控制練習回傳序列，`station\station.json` 將練習站設為一個工作程序以固定順序。影像、配方與結果可從同次產生的目錄一起查閱。畫面步驟見手冊 v1.10 第 47～48 頁。

要沿用原有主配方，在「配方載入」選原來的 AOI 主配方，讓其中各相機的「全幅」欄位指向原調機程式匯出的檢測 JSON 及其所在資料夾。AOI 依既有規則保存 JSON 和旁檔，再由 SDK 讀取。供應方的 `stub_recipe.json` 用來重跑示範。已用原專案的雙機主配方與各 CAM 原有的全幅 JSON 驗證，一盤 60 格、每機 40 幅都有 SDK 回傳，兩份原 JSON 與封存位元組一致。每支相機使用單一檢測 JSON 的逐幅流程已通過；各段指定不同 JSON 時，分段派送仍待確認。

實測範例第二幅從第 450 行送出 550 行，兩個紅框對回原 TIFF 的 `(32,505)` 和 `(174,590)`，第三幅保存 `LocateFailed` 與原因，第四幅可繼續送檢。逐片格位顯示「未檢測」。新版 SDK 的公開 `InspectRaw` 提供逐幅判定與缺陷框，完整公開回傳保存在 `Outcome.AoiResultJson`；產品輪廓、本體座標及逐枚結算待正式介面與資料。此部署腳本接受 STUB；正式核心與授權仍照原介接的待驗項目辦理。

### 重跑單機全尺寸影像

在專案根目錄執行下列指令。使用新輸出目錄，指定已放在本機的供應方 SDK。此案例會從 WPF 載入 `samples/單機16384x20000` 的原主配方、全幅 JSON 與 CAM 1 原 TIFF，按一次監控觸發並重開歷史核對 40 幅。

```powershell
$sdk = '.\VisionAuto_廠外開發包_v0.8.19.0\SDK_模擬版'
.\Tools\VisionAutoSdk\build-demo.ps1 -SdkDirectory $sdk -Output '.\TestRuns\SdkFullImage' -FullImage
```

完成後開啟輸出目錄內的 `OpenSdkDemo.cmd`，歷史搜尋 `WPF-SDK-FULL`。每幅原圖 500 行，首幅送 500 行，其餘各送 550 行。第 2 幅的跨接縫白線及第 40 幅的原圖邊緣是 STUB 預設的座標校驗標記。[逐幅清單](evidence/visionauto-sdk-fullsize-20261209/frames.csv) · [歷史畫面](evidence/visionauto-sdk-fullsize-20261209/SDK-full-history.png)

## 2026-11-29　同事提供的公開介面

**狀態：逐幅橋接程式與離線契約驗證通過，正式呼叫待 DLL。** 同事目前只交付介面說明。一般 Release 可直接啟動 WPF、取像、回放與查歷史，免輸入密碼。偵測到執行版核心但尚無正式範本驗證時，WPF 維持僅取像，檢測子程序也會拒絕執行。測試替身只部署在各次驗收的專屬目錄。

### 如何建置與驗證

於專案根目錄執行，工具鏈為 Windows x64、.NET Framework 4.7.2、C# 7.3、舊式 MSBuild。沒有外部檔案時即可完成前三個指令。

```powershell
.\build.ps1
.\Tools\VisionAutoContract\verify.ps1 -Windows
.\verify.ps1
```

收到檔案後，從 Visual Studio Developer PowerShell 執行以下指令編譯橋接器與主程式。路徑替換為同事交付的位置；範本路徑需包含原版 `VisionAutoInspector.cs`。獨立輸出目錄為 `AoiStation\bin\x64\VisionAuto\`。建置成功後仍須接入並實測原版啟動驗證才可開放正式檢測。

```powershell
MSBuild.exe AOI.sln /t:Build /p:Configuration=Release /p:Platform=x64 /p:AoiOutputName=VisionAuto "/p:VisionAutoLibs=D:\VisionAutoLibs" "/p:VisionAutoTemplate=D:\IntegrationTemplate"
```

編譯只參考 `ref\VisionAuto.Core.dll`，設定 `Private=false`。建置後的 Copy 目標將 DLL 資料夾根目錄全部 `*.dll` 放在 exe 同一層，包含執行版核心及原生相依檔。使用 `/p:VisionAutoLibs` 單獨建置可準備部署相依檔；加上 `/p:VisionAutoTemplate` 才會以外部原始碼編譯介接器。測試刻意將模擬的根目錄核心做成無法被 C# 編譯器讀取的檔案，核對建置結果及每個複製檔的 SHA-256。

### 資料從哪裡進出

- 配方應選一份可獨立執行的完整 JSON 及其旁檔。預檢讀取配方快照的實際資源路徑，建構 Inspector 或呼叫 `LoadRecipe` 後都檢查 `RecipeProblems`。任一問題會帶回 CAM 編號與原因，阻擋開盤。各機指定多份不同頭、中、尾參數時，這個橋接器會提示尚缺分段派送約定。
- 預檢與檢測使用不同子程序。每個檢測工作程序先執行一次 `RaiseOpenCvIoLimit()`，使用一個可重用的 CPU Inspector。每幅傳入獨占的 Gray8／BGR24 位元組、寬、高、stride、channels 及實際 `SendStart`。測試替身驗證了 500、550、1000、1050、2000 行。現場使用者仍只設定 500 或 1000 行。
- 使用公開的 `InspectAoi`。逐幅結果沿用現行 Pass／Grade 規則，Error 或明確的 ErrorCode 記 NG 並保存原因。缺陷框以左上取下整、右下取上整來涵蓋原像素，畫回 TIFF 時只加一次 SendStart。輪廓保留浮點頂點、歸屬索引及孔洞資訊。完整 `ToJson()` 保存在該相機該幅的 `Outcome.AoiResultJson`，包含核心實際提供的段別、定位基準、本體座標及備註。未知本體座標保留 null。
- 此橋接器目前交付逐幅判定，片位顯示「未檢測」。完整逐枚放行、不同頭尾配方同幅選用、補判與逐區完成驗證，須取得正式 `Plate`、`Regions`、`Status` 的語意及實際回傳範例，再對接現有逐片流程。正式啟動時的影像初始化、範本 `CheckPassword()`、密碼錯誤退出及各子程序授權方式同樣列為待 DLL。

### 本次實作檔案

| 範圍 | 檔案 |
|---|---|
| 建置與逐幅橋接 | [主程式專案](../AoiStation/AoiStation.csproj)、[介接器專案](../Integration/VisionAuto/VisionAutoAdapter.csproj)、[編譯參考與複製目標](../Integration/VisionAuto/VisionAutoLibs.targets)、[Inspector 呼叫與結果轉換](../Integration/VisionAuto/VisionAutoAdapter.cs) |
| WPF 共用執行路徑 | [子程序與能力辨識](../AoiStation/Core/ProductWorker.cs)、[隔離排程介接](../AoiStation/Core/IsolatedProductDetector.cs)、[逐幅歷史資料](../AoiStation/Core/FrameInspection.cs) |
| 可重現測試 | [驗收入口](../Acceptance/Program.cs)、[契約與 WPF 測試](../Acceptance/VisionAutoContract.cs)、[測試 Inspector](../Tools/VisionAutoContract/TestInspector.cs)、[初始化替身](../Tools/VisionAutoContract/TestLargeImage.cs)、[建置部署與啟動驗證指令](../Tools/VisionAutoContract/verify.ps1) |
| 維護文件 | 本文件、[核心介接需求](檢測DLL供應商介接需求.md)、[開發進度](../PROGRESS.md)、[驗收報告](驗收報告.md) |

## 先前逐幅殼子的建置與驗收

專案根目錄執行下列命令。第一行建立 .NET Framework 4.7.2 x64 程式，第二行會另外執行測試與 WPF 視窗操作。

```powershell
.\build.ps1
.\verify.ps1
```

若在 Visual Studio 的 Developer PowerShell 使用 MSBuild，可用下列命令。第二行會檢查 DLL 目錄、以 HintPath 指向受控組件，並將該目錄同一層的所有 DLL 複製到主程式旁。這一步準備部署檔案，正式呼叫尚待範本。

```powershell
MSBuild.exe AOI.sln /p:Configuration=Release /p:Platform=x64
MSBuild.exe AOI.sln /p:Configuration=Release /p:Platform=x64 /p:VisionAutoLibs="D:\VisionAutoLibs"
```

本輪驗收目錄為 `TestRuns/20261126-131932347`。要親自查看受控回傳的範例，可執行下列命令，切到「歷史查閱」並選擇 CAM 1 或 CAM 2。

```powershell
.\AoiStation\bin\x64\Release\AoiStation.exe --history .\TestRuns\20261126-131932347\FrameResults
```

每台相機有五筆結果。第二幅 Grade 為 WARN、Pass 為 true，判 OK；第三幅 Grade 為 REVIEW、Pass 為 false，判 NG。第三幅的缺陷在送檢圖 y=3，歷史原圖 y=1953。第五幅即使 Pass 為 true，因 Error 有訊息而判 NG。受控回傳只存在驗收專案。實際元件的速度、判定與密碼流程尚待實測。

## 先前逐幅殼子的修改檔案

| 檔案 | 內容 |
|---|---|
| AOI.sln、AoiStation/AoiStation.csproj、Acceptance/Acceptance.csproj | Release x64、Prefer32Bit=false、可選外部 DLL 參考與複製 |
| AoiStation/Core/FrameInspection.cs、AoiStation/Core/Models.cs | 逐幅回傳與紀錄、NG 規則、送檢局部座標及盤／相機歸屬 |
| AoiStation/Core/Station.cs、AoiStation/Core/Archive.cs | 工作歸屬、錯誤紀錄、逐幅結果歸檔、異常盤原圖保存 |
| AoiStation/Views/MainWindow.xaml、AoiStation/Views/MainWindow.xaml.cs | 監控、送檢預覽、紅框、歷史逐幅清單與啟動狀態 |
| AoiStation/Views/MonitorSnapshot.cs、AoiStation/Views/TrayView.xaml.cs | 執行中結果同步、幅級 OK／NG 統計 |
| Acceptance/FrameResults.cs、Acceptance/Program.cs、Acceptance/WindowsFlow.cs | 受控回傳、逐幅歷史、WPF 紅框與回歸測試 |
| docs/VisionAuto逐幅橋接.md、PROGRESS.md | 建置測試步驟、交付範圍及下一項工作 |
