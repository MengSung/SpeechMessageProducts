/* 檔案整體說明
目的與定位：電子發票共通層實作計畫 1.0 的進度資料（線 A），只供同資料夾的「實作進度.html」以 script 標籤讀取顯示，不是程式、不含秘密。
主要功能與流程：記錄線 A 各工作包（開工、E1、E2、E3、E4、E6、終點）的狀態、開始與完成時間、提交 SHA、待補與報告路徑，以及逐筆進度紀錄；每包寫驗收報告的那個提交同時更新本檔（02 §2 第 5 步）。
使用邊界與維護：只有線 A 可以改本檔，線 B 改自己的「實作進度資料-線B.js」，兩條線都不改「實作進度.html」。狀態值與 90 相同：未開始／進行中／自動測試通過（實機待補）／完成（自動測試通過）／完成（測試平台驗證），縮減時加「（縮減）」。log 每筆以「YYYY-MM-DD HH:mm Asia/Taipei (UTC+08:00)｜」開頭，新的放最前面，舊紀錄不刪。不得寫入 APIKey、密碼、憑證、完整載具條碼或個資。改完以 UTF-8 無 BOM、CRLF 存檔，並用瀏覽器開啟實作進度.html 確認沒有紅色警告。
*/
'use strict';
window.EI_PROGRESS = window.EI_PROGRESS || {};
window.EI_PROGRESS.A = {
  lane: 'A',
  lastUpdated: '2026-12-02T19:54:55+08:00',
  packages: {
    '開工': { status: '完成（自動測試通過）', started: '2026-12-02 11:52 Asia/Taipei (UTC+08:00)', finished: '2026-12-02 12:16 Asia/Taipei (UTC+08:00)', commit: '386084a290c3d1e0b17d3d90064d72a45cfa628f', pending: '', report: 'wp-reports/EI-開工-方案骨架.md' },
    E1: { status: '完成（自動測試通過）', started: '2026-12-02 12:16 Asia/Taipei (UTC+08:00)', finished: '2026-12-02 12:58 Asia/Taipei (UTC+08:00)', commit: 'b1cac17bc64ea67871fa643aa06f8ab9703ec7c5', pending: '', report: 'wp-reports/EI-E1-契約與資料表.md' },
    E2: { status: '完成（自動測試通過）', started: '2026-12-02 12:58 Asia/Taipei (UTC+08:00)', finished: '2026-12-02 13:59 Asia/Taipei (UTC+08:00)', commit: '9d6a187cfb2d062b55965f0bf911c6962aada013', pending: '', report: 'wp-reports/EI-E2-開立意圖與假通道.md' },
    E3: { status: '完成（自動測試通過）', started: '2026-12-02 13:29 Asia/Taipei (UTC+08:00)', finished: '2026-12-02 14:32 Asia/Taipei (UTC+08:00)', commit: '34d7a4b838a4d4f2a9c62c892eb92a10d507b029', pending: '', report: 'wp-reports/EI-E3-送件佇列與未知查詢.md' },
    E4: { status: '完成（自動測試通過）', started: '2026-12-02 14:32 Asia/Taipei (UTC+08:00)', finished: '2026-12-02 17:06 Asia/Taipei (UTC+08:00)', commit: 'd9090f0a1de74a0e8c6fd049c0278f9a6c64268a', pending: '', report: 'wp-reports/EI-E4-退款折讓與字軌.md' },
    E6: { status: '完成（自動測試通過）', started: '2026-12-02 17:19 Asia/Taipei (UTC+08:00)', finished: '2026-12-02 19:51 Asia/Taipei (UTC+08:00)', commit: 'cc7bd3f6fd579f84cc64ba2f688611d2198fa41a', pending: '平台彙總及實檔待 E0', report: 'wp-reports/EI-E6-查詢與後台API.md' },
    '終點': { status: '完成（自動測試通過）', started: '2026-12-02 19:51 Asia/Taipei (UTC+08:00)', finished: '2026-12-02 19:54 Asia/Taipei (UTC+08:00)', commit: '57aef7280d12ef9c5d467111d587e49f48d64d73', pending: 'E0 與 LiveEI 實機待補', report: 'wp-reports/EI-終點回報.md' }
  },
  log: [
    '2026-12-02 19:54 Asia/Taipei (UTC+08:00)｜計畫到達離線終點；實機待補詳見終點回報，未連正式平台。',
    '2026-12-02 19:51 Asia/Taipei (UTC+08:00)｜E6 離線閘門通過，含 LocalDB 共 11,820 項；平台證據尚待 E0，接續終點審查。',
    '2026-12-02 17:06 Asia/Taipei (UTC+08:00)｜E4 作廢、折讓、註銷重開與字軌完成離線驗收；全方案 11,783 項通過。',
    '2026-12-02 17:19 Asia/Taipei (UTC+08:00)｜E4 已合併推送至整合分支；前置 E4、E5、E7、E8 已具備，線 A 開始 E6。',
    '2026-12-02 14:32 Asia/Taipei (UTC+08:00)｜E3 送件佇列、未知查詢與存證時限通過離線驗收，線 A 進入 E4。',
    '2026-12-02 13:59 Asia/Taipei (UTC+08:00)｜E2 賣方範圍修正通過，核對發票、原操作與回執的完整範圍。',
    '2026-12-02 13:29 Asia/Taipei (UTC+08:00)｜E2 開立意圖與假通道驗收通過，線 A 進入 E3。',
    '2026-12-02 12:58 Asia/Taipei (UTC+08:00)｜E1 契約與資料表通過全方案 11613 項離線驗收，含 LocalDB；線 A 進入 E2。',
    '2026-12-02 12:16 Asia/Taipei (UTC+08:00)｜方案骨架已推送；全方案離線測試 11,603 項通過，兩線工作樹已建立，線 A 進入 E1。',
    '2026-12-02 11:34 Asia/Taipei (UTC+08:00)｜使用者核定計畫 1.0，授權兩條線開工；線 A 先做開工步驟（02 §1）。',
    '2026-12-02 00:00 Asia/Taipei (UTC+08:00)｜計畫草稿建立，待使用者核定後開工。'
  ]
};
