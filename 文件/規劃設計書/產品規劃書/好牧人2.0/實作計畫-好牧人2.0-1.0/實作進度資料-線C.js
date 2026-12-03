/* 檔案整體說明
目的與定位：好牧人 2.0 實作計畫 1.0 的進度資料（線 C（D365 資料環境）），只供同資料夾的「實作進度.html」與「實作進度-線C.html」以 script 標籤讀取顯示，不是程式、不含秘密。
主要功能與流程：記錄線 C（D365 資料環境）各工作包（G1-0b、G1-8、G2-0、G2-2、G3-0、G4-0、G4-3、G4-4、G5-0、G5-1、終點）的狀態、開始與完成時間、提交 SHA、待補與報告路徑，以及逐筆進度紀錄；每包寫驗收報告的那個提交同時更新本檔（02 §2 第 5 步）。另記錄 M2–M6 彩排結果（rehearsals：result 只用 90 §3 的五種值，date 為彩排日期，defects 寫「阻擋 n／一般 n」，report 為彩排報告路徑），由線 C 在 90 彩排表更新時同步改（03 §8 第 6 點）。依 00 §2 第 14 條換手時：被移交的包，原線把該包狀態改為「已移交（線 X）」並保留原有欄位；接手的線在自己的 packages 新增該包並照常更新，進度頁會改讀接手線的資料。
使用邊界與維護：只有線 C 可以改本檔，其他線改自己的資料檔，三條線都不改「實作進度*.html」與兩個 .cmd。狀態值只用 00 §2 第 2 條：未開始／進行中／自動測試通過（實機待補）／完成（自動測試通過）／完成（測試環境實機）／已移交（線 X），完成狀態縮減時加「（縮減）」。時間一律寫成「YYYY-MM-DD HH:mm Asia/Taipei (UTC+08:00)」；log 每筆以該格式加「｜」開頭，新的放最前面，舊紀錄不刪；lastUpdated 用帶 +08:00 的 ISO 8601。不得寫入金鑰、密碼、權杖、連線字串、卡號、手機號碼或其他個資。改完以 UTF-8 無 BOM、CRLF 存檔，並用瀏覽器開啟實作進度.html 與實作進度-線C.html 確認頁首沒有紅色警告。
*/
'use strict';
window.GS2_PROGRESS = window.GS2_PROGRESS || {};
window.GS2_PROGRESS.C = {
  lane: 'C',
  lastUpdated: '2026-12-03T18:47:00+08:00',
  packages: {
    'G1-0b': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G1-8': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G2-0': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G2-2': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G3-0': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G4-0': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G4-3': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G4-4': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G5-0': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    'G5-1': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' },
    '終點': { status: '未開始', started: '', finished: '', commit: '', pending: '', report: '' }
  },
  rehearsals: {
    M2: { result: '未開始', date: '', defects: '', report: '' },
    M3: { result: '未開始', date: '', defects: '', report: '' },
    M4: { result: '未開始', date: '', defects: '', report: '' },
    M5: { result: '未開始', date: '', defects: '', report: '' },
    M6: { result: '未開始', date: '', defects: '', report: '' }
  },
  log: [
    '2026-12-03 18:47 Asia/Taipei (UTC+08:00)｜使用者核定實作計畫 1.0；待貼 02 §13 提示詞，由線 A 開工。',
    '2026-12-03 16:25 Asia/Taipei (UTC+08:00)｜計畫草稿建立，待使用者核定後開工。'
  ]
};
