@echo off
@rem 檔案整體說明：開始好牧人 2.0 實作計畫 1.0 的即時進度自動更新，每 60 秒產生一次 live-A.js、live-B.js、live-C.js。
@rem 會開一個 PowerShell 視窗，每分鐘顯示三條線的摘要，線停住或需要你時跳出 Windows 通知；關掉那個視窗就停止。開一次就好，重開機後再雙擊一次。產生器由 Claude 在開工當天建立；還沒建立時本檔只顯示說明並結束。三條線都不改本檔。
chcp 65001 >nul
if not exist "%USERPROFILE%\.speechmessage\Update-GS2LiveProgress.ps1" (
  echo 即時進度產生器還沒建立（開工當天由 Claude 建立）。目前請直接開「實作進度.html」看計畫與工作包狀態。
  echo.
  pause
  exit /b 1
)
start "GS2 live progress" powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%USERPROFILE%\.speechmessage\Update-GS2LiveProgress.ps1"
