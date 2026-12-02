/* 檔案整體說明
目的與定位：電子發票共通層實作計畫 1.0 的進度資料（線 B），只供同資料夾的「實作進度.html」以 script 標籤讀取顯示，不是程式、不含秘密。
主要功能與流程：記錄線 B 各工作包（E8、E7、E5、E9、E10）的狀態、開始與完成時間、提交 SHA、待補與報告路徑，以及逐筆進度紀錄；每包寫驗收報告的那個提交同時更新本檔（02 §2 第 5 步）。
使用邊界與維護：只有線 B 可以改本檔，線 A 改自己的「實作進度資料-線A.js」，兩條線都不改「實作進度.html」。狀態值與 90 相同：未開始／進行中／自動測試通過（實機待補）／完成（自動測試通過）／完成（測試平台驗證），縮減時加「（縮減）」。log 每筆以「YYYY-MM-DD HH:mm Asia/Taipei (UTC+08:00)｜」開頭，新的放最前面，舊紀錄不刪。不得寫入 APIKey、密碼、憑證、完整載具條碼或個資。改完以 UTF-8 無 BOM、CRLF 存檔，並用瀏覽器開啟實作進度.html 確認沒有紅色警告。
*/
'use strict';
window.EI_PROGRESS = window.EI_PROGRESS || {};
window.EI_PROGRESS.B = {
  lane: 'B',
  lastUpdated: '2026-12-02T11:00:00+08:00',
  packages: {
    E8: { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    E7: { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    E5: { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    E9: { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    E10: { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' }
  },
  log: [
    '2026-12-02 11:00 Asia/Taipei (UTC+08:00)｜計畫草稿補入實機測試：E8 四支 API 各一項、E9 八項實機清單（E9 改為 4 天），新增 E10 自行檢測準備與實機總驗（第 14–16 天）。',
    '2026-12-02 00:00 Asia/Taipei (UTC+08:00)｜計畫草稿建立，待使用者核定後開工。'
  ]
};
