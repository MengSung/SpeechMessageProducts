/* 檔案整體說明
目的與定位：好牧人 2.0 實作計畫 1.0 的進度資料（線 B（會友與教會日常）），只供同資料夾的「實作進度.html」與「實作進度-線B.html」以 script 標籤讀取顯示，不是程式、不含秘密。
主要功能與流程：記錄線 B（會友與教會日常）各工作包（G1-4、G1-6、G1-7、G1-9、G2-1、G2-3、G2-4、G3-1、G3-3、G4-5、G5-3、G5-4）的狀態、開始與完成時間、提交 SHA、待補與報告路徑，以及逐筆進度紀錄；每包寫驗收報告的那個提交同時更新本檔（02 §2 第 5 步）。依 00 §2 第 14 條換手時：被移交的包，原線把該包狀態改為「已移交（線 X）」並保留原有欄位；接手的線在自己的 packages 新增該包並照常更新，進度頁會改讀接手線的資料。
使用邊界與維護：只有線 B 可以改本檔，其他線改自己的資料檔，三條線都不改「實作進度*.html」與兩個 .cmd。狀態值只用 00 §2 第 2 條：未開始／進行中／自動測試通過（實機待補）／完成（自動測試通過）／完成（測試環境實機）／已移交（線 X），完成狀態縮減時加「（縮減）」。時間一律寫成「YYYY-MM-DD HH:mm Asia/Taipei (UTC+08:00)」；log 每筆以該格式加「｜」開頭，新的放最前面，舊紀錄不刪；lastUpdated 用帶 +08:00 的 ISO 8601。不得寫入金鑰、密碼、權杖、連線字串、卡號、手機號碼或其他個資。改完以 UTF-8 無 BOM、CRLF 存檔，並用瀏覽器開啟實作進度.html 與實作進度-線B.html 確認頁首沒有紅色警告。
*/
'use strict';
window.GS2_PROGRESS = window.GS2_PROGRESS || {};
window.GS2_PROGRESS.B = {
  lane: 'B',
  lastUpdated: '2026-12-06T10:42:12+08:00',
  packages: {
    'G1-4': { status: '進行中', started: '2026-12-04 01:39 Asia/Taipei (UTC+08:00)', finished: '', commit: 'e74b3d968', pending: 'Release 32 組 13,424/13,424，六項具名通過。實機待補：公開設定指紋差異已由線 C 證實，CX-007 待核定部署版本、原站台身分寫入權限與同輪三鎖；單張探測未執行。整組另待 g201 帶領關聯、已提交主題色與原換版作業。外部安全審查仍待補。', report: 'wp-reports/GS2-G1-4-租戶宮格產製與QR.md' },
    'G1-6': { status: '進行中', started: '2026-12-05 03:07 Asia/Taipei (UTC+08:00)', finished: '', commit: '59f2e486c', pending: '離線 Release 32 組 13,683／13,683，七項具名通過，LocalDB 零殘留。實機待補：T01、站內平台 SQL 表與權限、CX-017／024 接手者交易讀回、CX-025 找回核定。外部雙模型審查因供應商額度不足未完成。', report: 'wp-reports/GS2-G1-6-教會設定與權限管理.md' },
    'G1-7': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G1-9': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G2-1': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G2-3': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G2-4': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G3-1': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G3-3': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G4-5': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G5-3': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G5-4': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' }
  },
  log: [
    '2026-12-06 10:42 Asia/Taipei (UTC+08:00)｜G1-6 候選 59f2e486c，離線 Release 32 組 13,683／13,683，七項具名通過，LocalDB 零殘留。實機待補：T01、站內平台 SQL 表與權限、CX-017／024 接手者交易讀回、CX-025 找回核定。外部雙模型審查因供應商額度不足未完成。',
    '2026-12-06 09:42 Asia/Taipei (UTC+08:00)｜G1-4 宮格單包 e74b3d968 通過全方案離線驗證 13,424/13,424，CX-007 實機及外部安全審查待補。',
    '2026-12-05 11:47 Asia/Taipei (UTC+08:00)｜G1-4 已合併並部署 d26d21cfd，Release 32 組 12,830 項通過，測試站就緒 200。T01 唯讀已驗，容量初始化、建立、換版及清理待補。外部雙模型審查因供應商額度不足未完成。',
    '2026-12-05 11:26 Asia/Taipei (UTC+08:00)｜G1-4 獨立候選前一版全方案 12,829 項通過。g201 配發、T01 唯讀及測試站 SQL 集區身分已核對。部署與實機寫入待補。',
    '2026-12-03 18:47 Asia/Taipei (UTC+08:00)｜使用者核定實作計畫 1.0；待貼 02 §13 提示詞，由線 A 開工。',
    '2026-12-03 16:25 Asia/Taipei (UTC+08:00)｜計畫草稿建立，待使用者核定後開工。'
  ]
};
