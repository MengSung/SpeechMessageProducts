/* 檔案整體說明
目的與定位：好牧人 2.0 實作計畫 1.0 的進度資料（線 A（開通、金流與簽核）），只供同資料夾的「實作進度.html」與「實作進度-線A.html」以 script 標籤讀取顯示，不是程式、不含秘密。
主要功能與流程：記錄線 A（開通、金流與簽核）各工作包（開工、G1-0a、G1-1、G1-2、G1-3、G1-5、G2-5、G2-6、G3-4、G3-2、G4-1、G4-2、G5-2）的狀態、開始與完成時間、提交 SHA、待補與報告路徑，以及逐筆進度紀錄；每包寫驗收報告的那個提交同時更新本檔（02 §2 第 5 步）。依 00 §2 第 14 條換手時：被移交的包，原線把該包狀態改為「已移交（線 X）」並保留原有欄位；接手的線在自己的 packages 新增該包並照常更新，進度頁會改讀接手線的資料。
使用邊界與維護：只有線 A 可以改本檔，其他線改自己的資料檔，三條線都不改「實作進度*.html」與兩個 .cmd。狀態值只用 00 §2 第 2 條：未開始／進行中／自動測試通過（實機待補）／完成（自動測試通過）／完成（測試環境實機）／已移交（線 X），完成狀態縮減時加「（縮減）」。時間一律寫成「YYYY-MM-DD HH:mm Asia/Taipei (UTC+08:00)」；log 每筆以該格式加「｜」開頭，新的放最前面，舊紀錄不刪；lastUpdated 用帶 +08:00 的 ISO 8601。不得寫入金鑰、密碼、權杖、連線字串、卡號、手機號碼或其他個資。改完以 UTF-8 無 BOM、CRLF 存檔，並用瀏覽器開啟實作進度.html 與實作進度-線A.html 確認頁首沒有紅色警告。
*/
'use strict';
window.GS2_PROGRESS = window.GS2_PROGRESS || {};
window.GS2_PROGRESS.A = {
  lane: 'A',
  lastUpdated: '2026-12-05T02:38:00+08:00',
  packages: {
    '開工': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G1-0a': { status: '完成（測試環境實機）', started: '2026-12-03 19:09 Asia/Taipei (UTC+08:00)', finished: '2026-12-04 00:34 Asia/Taipei (UTC+08:00)', commit: 'd0b86159174ee8c5f0301321c2252902a9651fda', pending: '', report: 'wp-reports/GS2-G1-0a-回報.md' },
    'G1-1': { status: '進行中', started: '補記 2026-12-04 06:43 Asia/Taipei (UTC+08:00)（原開包時間未記錄）', finished: '', commit: 'f8198abf9bb218f7d7df24d4d2774a2ff5ce9b42', pending: '實機待補：goodshepherd20 停寫解除及 CR-A-006 的 new_consenton 發布讀回後驗送件、雙鍵拒重與零殘留。T00 與 A0 待 U1 和測試站部署。外部雙模型審查因供應商額度不足未完成。', report: 'wp-reports/GS2-G1-1-音訊科技OA與開通申請.md' },
    'G1-2': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G1-3': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G1-5': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G2-5': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G2-6': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G3-4': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G3-2': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G4-1': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G4-2': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G5-2': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' }
  },
  log: [
    '2026-12-05 02:38 Asia/Taipei (UTC+08:00)｜G1-1 離線候選 f8198abf9 全方案 12,196 項通過。已登錄線 C 的唯讀交接與申請雙鍵驗證，送件實機待停寫解除及同意時間欄位發布讀回。',
    '2026-12-04 00:55 Asia/Taipei (UTC+08:00)｜G1-0a 已合併推送、完成測試站 /health/ready 與 LIFF 首頁驗收；合併 HEAD 全方案守門通過。',
    '2026-12-03 18:47 Asia/Taipei (UTC+08:00)｜使用者核定實作計畫 1.0；待貼 02 §13 提示詞，由線 A 開工。',
    '2026-12-03 16:25 Asia/Taipei (UTC+08:00)｜計畫草稿建立，待使用者核定後開工。'
  ]
};
