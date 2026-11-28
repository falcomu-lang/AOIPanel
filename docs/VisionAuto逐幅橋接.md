# VisionAuto 逐幅橋接進度

目前可在沒有元件、沒有密碼的 Windows x64 電腦上啟動 AOI、取像回放、讀取逐幅歷史並顯示缺陷框。有元件的正式啟動仍待取得 IntegrationTemplate，屆時接入範本的 CheckPassword、RaiseOpenCvIoLimit 及 Inspector。此版本即使偵測到 VisionAuto.Core.dll，也只提供離線入口。

## 建置與驗收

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

## 本次修改的完整檔案清單

| 檔案 | 內容 |
|---|---|
| AOI.sln、AoiStation/AoiStation.csproj、Acceptance/Acceptance.csproj | Release x64、Prefer32Bit=false、可選外部 DLL 參考與複製 |
| AoiStation/Core/FrameInspection.cs、AoiStation/Core/Models.cs | 逐幅回傳與紀錄、NG 規則、送檢局部座標及盤／相機歸屬 |
| AoiStation/Core/Station.cs、AoiStation/Core/Archive.cs | 工作歸屬、錯誤紀錄、逐幅結果歸檔、異常盤原圖保存 |
| AoiStation/Views/MainWindow.xaml、AoiStation/Views/MainWindow.xaml.cs | 監控、送檢預覽、紅框、歷史逐幅清單與啟動狀態 |
| AoiStation/Views/MonitorSnapshot.cs、AoiStation/Views/TrayView.xaml.cs | 執行中結果同步、幅級 OK／NG 統計 |
| Acceptance/FrameResults.cs、Acceptance/Program.cs、Acceptance/WindowsFlow.cs | 受控回傳、逐幅歷史、WPF 紅框與回歸測試 |
| docs/VisionAuto逐幅橋接.md、PROGRESS.md | 建置測試步驟、交付範圍及下一項工作 |
