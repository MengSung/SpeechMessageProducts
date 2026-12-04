/* 檔案整體說明
目的與定位：好牧人 2.0 實作計畫 1.0 的進度資料（線 C（D365 資料環境）），只供同資料夾的「實作進度.html」與「實作進度-線C.html」以 script 標籤讀取顯示，不是程式、不含秘密。
主要功能與流程：記錄線 C（D365 資料環境）各工作包（G1-0b、G1-8、G2-0、G2-2、G3-0、G4-0、G4-3、G4-4、G5-0、G5-1、終點）的狀態、開始與完成時間、提交 SHA、待補與報告路徑，以及逐筆進度紀錄；每包寫驗收報告的那個提交同時更新本檔（02 §2 第 5 步）。另記錄 M2–M6 彩排結果（rehearsals：result 只用 90 §3 的五種值，date 為彩排日期，defects 寫「阻擋 n／一般 n」，report 為彩排報告路徑），由線 C 在 90 彩排表更新時同步改（03 §8 第 6 點）。依 00 §2 第 14 條換手時：被移交的包，原線把該包狀態改為「已移交（線 X）」並保留原有欄位；接手的線在自己的 packages 新增該包並照常更新，進度頁會改讀接手線的資料。
使用邊界與維護：只有線 C 可以改本檔，其他線改自己的資料檔，三條線都不改「實作進度*.html」與兩個 .cmd。狀態值只用 00 §2 第 2 條：未開始／進行中／自動測試通過（實機待補）／完成（自動測試通過）／完成（測試環境實機）／已移交（線 X），完成狀態縮減時加「（縮減）」。時間一律寫成「YYYY-MM-DD HH:mm Asia/Taipei (UTC+08:00)」；log 每筆以該格式加「｜」開頭，新的放最前面，舊紀錄不刪；lastUpdated 用帶 +08:00 的 ISO 8601。不得寫入金鑰、密碼、權杖、連線字串、卡號、手機號碼或其他個資。改完以 UTF-8 無 BOM、CRLF 存檔，並用瀏覽器開啟實作進度.html 與實作進度-線C.html 確認頁首沒有紅色警告。
*/
'use strict';
window.GS2_PROGRESS = window.GS2_PROGRESS || {};
window.GS2_PROGRESS.C = {
  lane: 'C',
  lastUpdated: '2026-12-04T23:29:58+08:00',
  packages: {
    'G1-0b': { status: '進行中', started: '2026-12-04 01:46 Asia/Taipei (UTC+08:00)', finished: '', commit: '', pending: '2026-12-04 20:06 Asia/Taipei (UTC+08:00) goodshepherd20 SDK verify=0 並已交接線 A、B。D365 寫入續停，含第二批。SQL 2905／25 早於 construction 套用，作業歸屬待查。construction／association 同步延至各產品開工前。外部安全審查待補。', report: 'wp-reports/GS2-G1-0b-D365地基.md' },
    'G1-8': { status: '進行中', started: '2026-12-04 16:51 Asia/Taipei (UTC+08:00)', finished: '', commit: '', pending: '2026-12-04 21:15 Asia/Taipei (UTC+08:00) 1,000 列單交易與拒絕後零發布已離線驗證。D365 實際容量、LiveGS2 與手機待驗。', report: 'wp-reports/GS2-G1-8-會友匯入.md' },
    'G2-0': { status: '進行中', started: '補記 2026-12-04 20:06 Asia/Taipei (UTC+08:00)（原開始時間未記錄）', finished: '', commit: '', pending: '2026-12-04 20:40 Asia/Taipei (UTC+08:00) 完整 phase 10 入口與 15 個 LiveGS2 驗收案例已備妥。當次匯出、補值、套用及實機讀回待放行。', report: 'wp-reports/GS2-G2-0-D365結構批次.md' },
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
    '2026-12-04 23:29 Asia/Taipei (UTC+08:00)｜goodshepherd20 的 G1 結構、檢視表及主表單已發布唯讀複驗 3 項通過。逐表寫入拒絕及清理仍待解除停寫。',
    '2026-12-04 23:23 Asia/Taipei (UTC+08:00)｜C-005 已用實際驗收投影重驗唯一歸屬。list 由 G1 驗收其既有表身分與新增欄位，部署離線 3,576 項通過。',
    '2026-12-04 23:16 Asia/Taipei (UTC+08:00)｜核對線 B 82 項測試，已取得宮格、牧養與教會設定的 Host 缺教會拒絕證據。變更檔編碼零失敗，M2 腳本通過合成傳輸檢查。',
    '2026-12-04 23:10 Asia/Taipei (UTC+08:00)｜Release 全方案離線重跑 32 組、12,096 項通過。C-013 實機、外部安全審查與工作包合併仍待完成。',
    '2026-12-04 23:03 Asia/Taipei (UTC+08:00)｜C-013 Host 七表與 A、B 分工已核對。F8 253 項、Hosting 457 項及 M2 基線比較器 6 項通過。D365 仍有嚴重性 25，日誌磁碟剩餘 96.77%。',
    '2026-12-04 22:40 Asia/Taipei (UTC+08:00)｜Windows 事件仍有嚴重性 25，日誌磁碟剩餘 96.77%。CRM 事件 XML 缺可連結 SQL 工作階段與維護工作的識別。',
    '2026-12-04 22:31 Asia/Taipei (UTC+08:00)｜CRM 事件確認 p_FreeProcCache 在 master 執行逾時。當時快照的 SQL 工作階段歸屬待查，D365 維持停寫。',
    '2026-12-04 22:27 Asia/Taipei (UTC+08:00)｜G1-8 已驗證成功、正式回滾及提交後回應遺失，共三項合成案例。實機待停寫解除。',
    '2026-12-04 22:18 Asia/Taipei (UTC+08:00)｜G1-8 的 20 筆實機匯入、同檔重送與清理入口已可由正常篩選發現，待停寫解除後執行。',
    '2026-12-04 22:08 Asia/Taipei (UTC+08:00)｜C-013 已備 7 個實體、21 個 SDK 拒絕案例。D365APP01 仍有嚴重性 25，磁碟剩餘 96.78%。',
    '2026-12-04 22:02 Asia/Taipei (UTC+08:00)｜G1-0b 的 LiveGS2 驗收入口與 23 個已發現案例只接受 goodshepherd20。部署離線 3,572 項通過。',
    '2026-12-04 21:55 Asia/Taipei (UTC+08:00)｜CR-A-006 的兩個選填時間欄通過只新增計畫驗證。M2 已納入申請、審核、付款意圖與草稿的清理回執。',
    '2026-12-04 21:49 Asia/Taipei (UTC+08:00)｜M2 牧養節點、設定、稽核與靜態小組已接 F12 清理與正式主鍵讀回，部署離線 3,568 項通過。',
    '2026-12-04 21:37 Asia/Taipei (UTC+08:00)｜G1-8／M2 的 F5 發送紀錄可與匯入批次同交易精確清理，部署離線 3,562 項通過。',
    '2026-12-04 21:24 Asia/Taipei (UTC+08:00)｜M2 已離線驗證建立清冊與兩次清理讀回的主鍵一致。兩份讀回同時漏查一筆會被拒絕。',
    '2026-12-04 21:15 Asia/Taipei (UTC+08:00)｜G1-8 的 1,000 列單交易與整批失敗通過雙目標合成驗證。',
    '2026-12-04 21:12 Asia/Taipei (UTC+08:00)｜D365APP01 五分鐘內仍有 208 筆嚴重性 25。SQL 日誌磁碟剩餘 96.80%，停寫續行。',
    '2026-12-04 21:07 Asia/Taipei (UTC+08:00)｜G1-0b 測試閘道已唯讀核對 LIFF 與 webhook 路由。D365APP01 仍有嚴重性 25，維持停寫。',
    '2026-12-04 21:02 Asia/Taipei (UTC+08:00)｜F12 彩排清理可按教會與操作者驗證並移除 G1-8 匯入批次，部署離線 3,556 項通過。實機待驗。',
    '2026-12-04 20:50 Asia/Taipei (UTC+08:00)｜M2 實際 CSV 範本通過 20 筆合成匯入與同檔重送，資源基線回執比較工具已驗。測試站備料與清理仍待放行。',
    '2026-12-04 20:40 Asia/Taipei (UTC+08:00)｜G2-0 新增九組獨立索引拒重、只新增匯出與候選清理案例。合成驗收 8 項、部署離線 3,553 項通過。',
    '2026-12-04 20:31 Asia/Taipei (UTC+08:00)｜G2-0 完整 phase 10 入口已驗，可拒絕缺少先行欄、舊鍵值衝突及既有檢視異動。部署離線 3,545 項通過。',
    '2026-12-04 20:20 Asia/Taipei (UTC+08:00)｜第二批 CR-A-004 離線計畫只新增產品欄與既有 Lookup 的替代鍵，三項快照測試通過。CR-A-005 取消狀態與金額精度已登協助單。',
    '2026-12-04 20:11 Asia/Taipei (UTC+08:00)｜goodshepherd20 六態實機標籤唯讀驗收通過，C-032 盤點可沿用 Lookup 鍵規劃。',
    '2026-12-04 20:06 Asia/Taipei (UTC+08:00)｜SQL 快照的最早嚴重性 25 早於 construction 本次套用。D365APP01 SQL 日誌所在磁碟剩餘 96.83%。',
    '2026-12-04 19:57 Asia/Taipei (UTC+08:00)｜線 A、B 已收到 goodshepherd20 唯讀交接通知。D365 寫入繼續停。',
    '2026-12-04 19:45 Asia/Taipei (UTC+08:00)｜C-032 唯讀案件鍵盤點工具已通過離線驗證，實機仍待環境停寫解除。',
    '2026-12-04 19:32 Asia/Taipei (UTC+08:00)｜C-031 改唯讀日誌及 SDK 驗收。goodshepherd20 verify=0，主機仍有嚴重性 25，正式交接暫緩。C-033／034 離線候選已驗。',
    '2026-12-04 19:08 Asia/Taipei (UTC+08:00)｜G2-0 已驗證五份公用檢視候選的離線 XML。第六份收費檢視待教會來源決定。',
    '2026-12-04 19:01 Asia/Taipei (UTC+08:00)｜G2-0 已保存四個新實體、29 個既有表擴充欄與 9 組鍵的離線候選，部署專案 3,514 項通過。',
    '2026-12-04 18:50 Asia/Taipei (UTC+08:00)｜G2-0 補鍵前六欄計畫已以既有快照離線重算，部署專案 3,511 項通過。',
    '2026-12-04 18:36 Asia/Taipei (UTC+08:00)｜F12 彩排牧養權限與清理腳本已保全。C-013 匯入寫入層缺教會拒絕已通過雙目標測試，實機待補。',
    '2026-12-04 18:25 Asia/Taipei (UTC+08:00)｜G2-0 補鍵命令的組織限制、發布欄位、唯讀與套用已通過離線驗證。phase 10 結構與 D365 實機讀回待續。',
    '2026-12-04 18:18 Asia/Taipei (UTC+08:00)｜G2-0 離線補鍵核心通過 8 項合成測試。C-031 四庫 CHECKDB 仍待核准 SQL 維護身分。',
    '2026-12-04 18:01 Asia/Taipei (UTC+08:00)｜G1-8 完成通知與 F12 彩排教會管理授權通過本機驗證。',
    '2026-12-04 17:43 Asia/Taipei (UTC+08:00)｜M2 彩排載入 CLI 通過合成驗證，服務端重驗教會代碼與測試旗標。',
    '2026-12-04 17:34 Asia/Taipei (UTC+08:00)｜G1-8 單交易匯入及 LIFF 預覽與確認通過離線驗證。C-031 四庫一致性仍待核准 SQL 維護身分。',
    '2026-12-04 16:51 Asia/Taipei (UTC+08:00)｜G1-8 會友 CSV 範本、格式驗證及 20 筆 M2 合成會友資料就緒。交易與環境讀回待驗。',
    '2026-12-04 16:35 Asia/Taipei (UTC+08:00)｜C-019 守門獨立組件通過三組織合成部署、回復與臨時簽章驗證。C-031 等待核准 SQL 維護身分取得四庫一致性結果。',
    '2026-12-03 18:47 Asia/Taipei (UTC+08:00)｜使用者核定實作計畫 1.0；待貼 02 §13 提示詞，由線 A 開工。',
    '2026-12-03 16:25 Asia/Taipei (UTC+08:00)｜計畫草稿建立，待使用者核定後開工。'
  ]
};
