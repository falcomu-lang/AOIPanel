# AOI 正式主檔基準 2026-11-28

Git 標籤為 `baseline-2026-11-28`。此版保存目前已驗收的 Windows x64 成品；從原始碼另行建置時，以測試結果核對功能，以下雜湊用來辨識當時交付的檔案。

| 檔案 | 用途 |
|---|---|
| [AoiStation-Release-x64.zip](AoiStation-Release-x64.zip) | 正式 Release 目錄內的 AoiStation.exe 與自有 AoiHardware.dll。解壓至新目錄，可從 AoiStation.exe 啟動離線版。 |
| [AOI-PowerTest-x64.zip](AOI-PowerTest-x64.zip) | 前一輪已驗證的獨立現場斷電測試包，內含驗收工具與操作說明。 |
| [SHA256SUMS.txt](SHA256SUMS.txt) | 兩個壓縮包、原版主程式、介接器及兩個外部依賴的 SHA-256。PowerShell 可用 `Get-FileHash -Algorithm SHA256 <檔案>` 核對。 |
| [accepted-windows.txt](accepted-windows.txt) | 原版 Windows 回歸紀錄，含 T01～T05、雙機 6×10 及中斷盤還原。 |
| [clean-windows.txt](clean-windows.txt) | 從空白目錄複製提交 `cc94180`，獨立執行 `.\verify.ps1`。Release x64、T01～T05、WPF 正常入口、監控／歷史各 60 個雙機片位、像素及中斷盤驗收通過，結束碼 0。 |
| [clean-offline.txt](clean-offline.txt) | 從空白目錄複製本機 Git 提交，將 Sapera 參考指定至不存在的位置，重建 x64。確認主程式輸出目錄沒有外部 DLL，另跑離線邏輯驗收。 |

## 取回基準

在正式專案根目錄執行 `git worktree add --detach ../AOI-baseline-20261128 baseline-2026-11-28`，可將基準取至相鄰的新目錄並保留目前開發內容。在新目錄執行 `.\build.ps1` 與 `.\verify.ps1`。若要使用當時交付的成品，解開該版本的 ZIP，依清單核對雜湊。離線核對歷史時，可使用 `AoiStation.exe --history <獨立驗收歷史目錄>`。

原站 Release 隨附的 `DALSA.SaperaLT.SapClassBasic.dll` 與 `LSI8181_64.dll` 已在本機此目錄的 `vendor-local/` 個別保存。此資料夾以 Git 排除。其他 IPC 需要使用現場授權安裝來源，依雜湊核對相依 DLL，並安裝相符的 SDK／板卡驅動。歷史及其 `.recipe-assets`、站台設定與 CCF 應另作現場資料備份。

目前離線 T01～T05 與三種程序中斷後的逐像素復原已通過。實體斷電、DI 脈寬、雙機首行及正式 DLL 檢出能力仍待相應設備／元件驗證。[驗收報告](../../docs/驗收報告.md)
