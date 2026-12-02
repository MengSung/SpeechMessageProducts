@echo off
@rem 檔案整體說明：開始電子發票共通層 1.0 的即時進度自動更新，每 60 秒產生一次 live-A.js、live-B.js。
@rem 會開一個 PowerShell 視窗，每分鐘顯示兩條線的摘要，線停住或需要你時跳出 Windows 通知；關掉那個視窗就停止。開一次就好，重開機後再雙擊一次。
start "EI live progress" powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%USERPROFILE%\.speechmessage\Update-EILiveProgress.ps1"
