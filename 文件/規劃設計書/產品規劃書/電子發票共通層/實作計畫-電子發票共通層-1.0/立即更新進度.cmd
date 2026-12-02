@echo off
@rem 檔案整體說明：立即更新一次電子發票共通層 1.0 兩條線的即時進度（C:\ProgramData\SpeechMessage\lanes-ei\live-A.js、live-B.js），並在視窗顯示兩條線的摘要；看完按任意鍵關閉。
@rem 只讀狀態檔、git 紀錄與 Codex 對話紀錄，不改 repo，也不影響 Codex 的工作。產生器放在 %USERPROFILE%\.speechmessage\Update-EILiveProgress.ps1。
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%USERPROFILE%\.speechmessage\Update-EILiveProgress.ps1" -Once
echo.
pause
