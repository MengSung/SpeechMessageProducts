/* 檔案整體說明
目的與定位：電子發票共通層實作計畫 1.0 的進度資料（線 B），只供同資料夾的「實作進度.html」以 script 標籤讀取顯示，不是程式、不含秘密。
主要功能與流程：記錄線 B 各工作包（E8、E7、E5、E9、E10）的狀態、開始與完成時間、提交 SHA、待補與報告路徑，以及逐筆進度紀錄；每包寫驗收報告的那個提交同時更新本檔（02 §2 第 5 步）。
使用邊界與維護：只有線 B 可以改本檔，線 A 改自己的「實作進度資料-線A.js」，兩條線都不改「實作進度.html」。狀態值與 90 相同：未開始／進行中／自動測試通過（實機待補）／完成（自動測試通過）／完成（測試平台驗證），縮減時加「（縮減）」。log 每筆以「YYYY-MM-DD HH:mm Asia/Taipei (UTC+08:00)｜」開頭，新的放最前面，舊紀錄不刪。不得寫入 APIKey、密碼、憑證、完整載具條碼或個資。改完以 UTF-8 無 BOM、CRLF 存檔，並用瀏覽器開啟實作進度.html 確認沒有紅色警告。
*/
'use strict';
window.EI_PROGRESS = window.EI_PROGRESS || {};
window.EI_PROGRESS.B = {
  lane: 'B',
  lastUpdated: "2026-12-02T15:09:26+08:00",
  packages: {
    E8: { status: "自動測試通過（實機待補）", started: "2026-12-02T12:15:26+08:00", finished: "2026-12-02T13:11:41+08:00", commit: "cc9188a19ea550f78df0198f143bc96b6729bcc1", pending: "實機待補：測試環境、四支 API 的測試身分與合成值、hashSerial 金鑰及長度確認", report: "wp-reports/EI-E8-平台營業人應用API用戶端.md" },
    E7: { status: "自動測試通過（實機待補）", started: "2026-12-02T13:11:41+08:00", finished: "2026-12-02T13:42:30+08:00", commit: "ed79ebba593cb191e92ee810b09cc706a6203935", pending: "實機待補：財政部官方命名空間與 XSD", report: "wp-reports/EI-E7-MIG 4.1 訊息產生與解析.md" },
    E5: { status: "完成（自動測試通過）", started: "2026-12-02T13:42:30+08:00", finished: "2026-12-02T14:48:50+08:00", commit: "2311eb3c1e0a15047b74c7c21905f634cbbd58ca", pending: "實機待補：租戶代傳待財政部書面答覆", report: "wp-reports/EI-E5-賣方設定與隔離.md" },
    E9: { status: "完成（自動測試通過）（縮減）", started: "2026-12-02T14:48:50+08:00", finished: "2026-12-02T15:09:26+08:00", commit: "c082ca0f19269e30f5d77c679576ad5c4feb427d", pending: "實機待補：官方傳輸與封裝簽章規格、測試網址、固定 IP、憑證及 ProcessResult 正式代碼表", report: "wp-reports/EI-E9-直連介面與合成傳輸.md" },
    E10: { status: "進行中", started: "2026-12-02T15:09:26+08:00", finished: '', commit: '', pending: '', report: '' }
  },
  log: [
    "2026-12-02 15:09 Asia/Taipei (UTC+08:00)｜E9 直連介面與合成傳輸。全方案 11764 項通過。實機待補：官方傳輸與封裝簽章規格、測試網址、固定 IP、憑證及 ProcessResult 正式代碼表",
    "2026-12-02 14:48 Asia/Taipei (UTC+08:00)｜E5 賣方設定與隔離。全方案 11746 項通過。實機待補：租戶代傳待財政部書面答覆",
    "2026-12-02 13:42 Asia/Taipei (UTC+08:00)｜E7 MIG 4.1 訊息產生與解析。全方案 11722 項通過。實機待補：財政部官方命名空間與 XSD",
    "2026-12-02 13:11 Asia/Taipei (UTC+08:00)｜E8 平台營業人應用 API 用戶端：定向 49 項、全方案 11662 項通過；四支查詢的測試平台驗收待補。",
    '2026-12-02 11:00 Asia/Taipei (UTC+08:00)｜計畫草稿補入實機測試：E8 四支 API 各一項、E9 八項實機清單（E9 改為 4 天），新增 E10 自行檢測準備與實機總驗（第 14–16 天）。',
    '2026-12-02 00:00 Asia/Taipei (UTC+08:00)｜計畫草稿建立，待使用者核定後開工。'
  ]
};
