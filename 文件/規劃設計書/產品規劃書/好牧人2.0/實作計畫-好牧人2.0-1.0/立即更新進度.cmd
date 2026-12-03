@echo off
@rem 檔案整體說明：立即更新一次好牧人 2.0 實作計畫 1.0 三條線的即時進度（C:\ProgramData\SpeechMessage\lanes\gs2\live-A.js、live-B.js、live-C.js），並在視窗顯示三條線的摘要；看完按任意鍵關閉。
@rem 只讀狀態檔、需要你協助、稽核指示、手機驗收、鎖、git 紀錄與 Codex 對話紀錄，不改 repo，也不影響 Codex 的工作。產生器放在 %USERPROFILE%\.speechmessage\Update-GS2LiveProgress.ps1，由 Claude 在開工當天建立；還沒建立時本檔只顯示說明並結束。三條線都不改本檔。
chcp 65001 >nul
if not exist "%USERPROFILE%\.speechmessage\Update-GS2LiveProgress.ps1" (
  echo 即時進度產生器還沒建立（開工當天由 Claude 建立）。目前請直接開「實作進度.html」看計畫與工作包狀態。
  echo.
  pause
  exit /b 1
)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%USERPROFILE%\.speechmessage\Update-GS2LiveProgress.ps1" -Once
echo.
pause
