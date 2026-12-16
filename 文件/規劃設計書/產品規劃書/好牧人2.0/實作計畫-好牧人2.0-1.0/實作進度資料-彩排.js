/*
檔案整體說明
目的與定位：好牧人 2.0 實作計畫 1.0 的 M2–M6 彩排證據資料，由線 A 維護，供同資料夾的實作進度.html 與實作進度-彩排.html 唯讀顯示。
主要功能與流程：每場記錄負責線、被驗整合 SHA、實際執行環境、測試教會代碼段及建立／清理證據、第一輪模擬時間、90 §3 結果、缺陷、報告、剩餘工作、完成時間證據與第二輪判定項目；steps 逐列對應各場腳本，記錄原文標註的模擬或手機分類、指定狀態及證據完整路徑。原腳本未標示分類時明確記為未分類，不代為推測。資料由已存在的報告、TRX、回執與需要你協助.md 支持，缺少來源時使用「未找到證據」，不以相鄰測項或預備代碼推論完成。
使用邊界與維護：本檔是靜態、唯讀、無秘密的展示資料，不連 D365、測試站、LINE、銀行或網路，不執行測試、不建立計時器、不持有外部資源。測試教會代碼僅呈現來源已公告的範圍，不代表已建立或可用；第一輪模擬不等於 90 判定通過。result 限 90 §3 五種值，步驟狀態限離線已做／LiveGS2 已做／移第二輪＋R2 編號／未做。頁面一律跳脫資料文字；僅新資料檔不存在時才由總覽與明細頁讀取線 C 舊 rehearsals，畫面必須標示「舊資料（12/09 先行取證）」；新檔存在但資料不合法時只顯示警告，不得讀舊值。
驗證方式：由 Test-GS2RehearsalProgress.cjs 讀取實際資料檔、總覽 renderer 與明細 renderer，檢查五場唯一性、必要欄位、列舉值、步驟完整性、缺證據標記及惡意文字跳脫；並以進度頁測試及檔案編碼檢查驗證。本檔不承載外部雙模型審查結論。
*/
'use strict';
window.GS2_REHEARSAL_PROGRESS = {
  version: 1,
  lastUpdated: '2026-12-16T10:44:00+08:00',
  barStates: ['電腦模擬已做', '實機已做', '進行中', '尚未執行', '第二輪（手機）'],
  allowedResults: ['未開始', '進行中', '待判定', '不通過（修缺陷中）', '通過'],
  allowedStepStatuses: ['離線已做', 'LiveGS2 已做', '移第二輪＋R2 編號', '未做'],
  summaryFields: function (item) {
    return { ownerLane: item.ownerLane, result: item.result, firstRoundSimulationAt: item.firstRoundSimulationAt, preliminaryEvidenceAt: item.preliminaryEvidenceAt, blockingDefects: item.blockingDefects, ordinaryDefects: item.ordinaryDefects, defectFile: item.defectFile, reportPath: item.reportPath };
  },
  overview: function (items) {
    var bar = function (step) {
      if (step.mode === '【手機】') return '第二輪（手機）';
      if (step.barState) return step.barState;
      if (step.status === 'LiveGS2 已做') return '實機已做';
      if (step.status === '離線已做') return '電腦模擬已做';
      if (step.status === '未做') return '尚未執行';
      return '尚未執行';
    };
    var counts = function (item) {
      var result = { '電腦模擬已做': 0, '實機已做': 0, '進行中': 0, '尚未執行': 0, '第二輪（手機）': 0 };
      (Array.isArray(item.steps) ? item.steps : []).forEach(function (step) { result[bar(step)] += 1; });
      return result;
    };
    var stage = function (item, counts) {
      if (counts['進行中'] > 0) return '進行中';
      if (item.requiresLive && counts['實機已做'] === 0) return '未開始';
      if (counts['尚未執行'] > 0) return '進行中';
      return '完成';
    };
    var rows = (Array.isArray(items) ? items : []).map(function (item) {
      var countsForItem = counts(item);
      return { id: item.id, status: stage(item, countsForItem), counts: countsForItem, total: (Array.isArray(item.steps) ? item.steps : []).length };
    });
    var total = { '電腦模擬已做': 0, '實機已做': 0, '進行中': 0, '尚未執行': 0, '第二輪（手機）': 0 };
    rows.forEach(function (row) { Object.keys(total).forEach(function (key) { total[key] += row.counts[key]; }); });
    return { rows: rows, total: total, completed: rows.filter(function (row) { return row.status === '完成'; }).length, inProgress: rows.filter(function (row) { return row.status === '進行中'; }).length, notStarted: rows.filter(function (row) { return row.status === '未開始'; }).length };
  },
  rehearsals: [
    {
      id: 'M2', title: '一間教會從申請到會友進來', ownerLane: '線 C', requiresLive: false,
      currentProgress: '步驟 4、8、11 已完成離線 16／16；手機步驟列第二輪。沒有新的實機項目正在執行。下一步由線 C 補齊同版讀回與手機項目。負責：線 C。更新：2026-12-16 10:22 Asia/Taipei (UTC+08:00)。',
      integrationSha: '4ccacc67a93df3c55a1bc7179c835c5a6c976f95',
      executionEnvironment: '本機離線 Release 測試（共用安全入口；M2 步驟 4／8／11 同 SHA 16／16）',
      tenantCodeSegment: '腳本歷史範圍 g001–g049；本輪實際代碼段未找到證據',
      tenantCreateEvidence: '未找到證據（本輪未找到 F12 建戶／測試教會建立讀回）',
      tenantCleanupEvidence: '未找到證據（本輪沒有測試教會建立清冊與清理讀回）',
      firstRoundSimulationAt: '未找到證據（有 2026-12-16 同 SHA 離線複驗，來源未記錄單一第一輪模擬完成時間）',
      preliminaryEvidenceAt: '2026-12-15 21:35 Asia/Taipei (UTC+08:00)（先行取證時間，不是第一輪模擬完成時間）',
      result: '待判定', blockingDefects: '未找到已登錄的阻擋缺陷；F12、甲乙歷史、維運備份及同輪資源讀回列剩餘工作。',
      ordinaryDefects: '未找到證據（沒有可讀的一般缺陷登錄）', defectFile: '未找到證據',
      reportPath: 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M2-彩排報告.md',
      remainingWork: 'F12 首寫／正式父交易、甲乙代碼歷史與當輪權威清冊、維運備份、同一部署資源基線、逐鍵建立與清理回讀、手機步驟。',
      estimatedCompletion: '未找到證據（來源沒有預估完成時間）',
      secondRoundUserDecisions: 'R2-C-019 手機與使用者判定；R2-C-012／014／015／018／026 的維運與歷史證據。',
      steps: [
        { step: '1', title: '加入 OA、送出申請', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M2-彩排腳本.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線C.md'] },
        { step: '2', title: '審核並核對 3a', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M2-彩排腳本.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線C.md'] },
        { step: '3', title: '免費試用與沙箱綁卡', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M2-彩排腳本.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線A.md'] },
        { step: '4', title: '乙教會平行申請至啟用', mode: '【模擬】', status: '離線已做', barState: '電腦模擬已做', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M2-彩排報告.md', 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m2-m5-facfc4-20261215\\summary.json'] },
        { step: '5', title: '管理員邀請與重送', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M2-彩排腳本.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線C.md'] },
        { step: '6', title: '更換 Logo 與名稱', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M2-彩排腳本.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線C.md'] },
        { step: '7', title: '匯入會友及手機綁定', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M2-彩排腳本.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線C.md'] },
        { step: '8', title: '無邀請碼候選送審', mode: '【模擬】', status: '離線已做', barState: '電腦模擬已做', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M2-彩排報告.md', 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m2-m5-facfc4-20261215\\summary.json'] },
        { step: '9', title: '教會消息與回覆', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M2-彩排腳本.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線C.md'] },
        { step: '10', title: '跨教會代碼拒絕', mode: '【模擬】', status: '離線已做', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M2-彩排報告.md', 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m2-m5-facfc4-20261215\\summary.json'] },
        { step: '11', title: '排空與精確清理', mode: '【模擬】', status: '離線已做', barState: '電腦模擬已做', evidence: ['未找到證據（沒有本輪測試教會清理清冊及零殘留讀回）', 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M2-彩排報告.md'] }
      ]
    },
    {
      id: 'M3', title: '一間教會的一週', ownerLane: '線 B', requiresLive: true,
      currentProgress: 'M3 步驟 1 已由線 B 在 g280 完成 LiveGS2，讀回 10 筆並重送驗證通過；舊診斷缺陷已修正。10:31 已清理 g280 並關閉寫入窗口。下一步由線 B 依序開始 M4，線 C 待 M3／M4 同版回執後處理 M6。更新：2026-12-16 10:31 Asia/Taipei (UTC+08:00)。負責：線 B。',
      integrationSha: 'facfc4dde29e0f351f09a905fd48398182c8e828',
      executionEnvironment: '本機全 Host 連 goodshepherd20；非測試站部署',
      tenantCodeSegment: 'g280–g289（線 B 公告的代碼段；本輪建立完成狀態未找到證據）',
      tenantCreateEvidence: 'D:\\Codex工作副本\\gs2-lane-b\\artifacts\\test-tenants\\g280.json（建立 manifest）；D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3-彩排報告.md（10 筆 Contact／出席 LiveGS2 讀回）',
      tenantCleanupEvidence: 'C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M3\\tenant-cleanup-20261216\\g280-test-tenant-cleanup.json（cleanup exit 0、manifest 移除、窗口及鎖釋放）',
      firstRoundSimulationAt: '2026-12-16 10:26 Asia/Taipei (UTC+08:00)（M3 步驟 1 LiveGS2 完成；非整場完成）',
      preliminaryEvidenceAt: '2026-12-15 21:35 Asia/Taipei (UTC+08:00)（先行取證時間，不是第一輪模擬完成時間）',
      result: '待判定', blockingDefects: 'M3 步驟 1 的正式週查詢／測試鍵診斷缺陷已修正並通過；整場 90 判定仍待處理。',
      ordinaryDefects: '未找到證據（沒有可讀的一般缺陷登錄）', defectFile: 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\彩排缺陷-M3／M4.md',
      reportPath: 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-b\\wp-reports\\GS2-M3-彩排報告.md',
      remainingWork: 'M3 手機步驟列第二輪；由線 B 開始 M4 g290–g299 並完成 LiveGS2；M6 等 M3／M4 同版回執。',
      estimatedCompletion: '未找到證據（來源沒有預估完成時間）',
      secondRoundUserDecisions: 'R2-C-019 手機與使用者判定；R2-B-021 手機簽到；R2-A-019 課程／奉獻手機及跨包驗收。',
      steps: [
        { step: '1a', title: '主日簽到（模擬與實機）', mode: '【模擬】', status: 'LiveGS2 已做', barState: '實機已做', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-b\\wp-reports\\GS2-M3-彩排報告.md', 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m2-m5-facfc4-20261215\\summary.json', 'C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M3\\attendance-live-79251f06e8304ec8ba12cd4c947b9395\\readback.json', 'D:\\Codex工作副本\\gs2-lane-b\\artifacts\\gs2\\m3m4-live-520f2040\\m3-step-1-eventid-fix\\tests_net10.0_20261216102623.trx'] },
        { step: '1b', title: '主日簽到（手機第二輪）', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-b\\wp-reports\\GS2-M3-彩排腳本.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線B.md'] },
        { step: '2', title: '代填／補登', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-b\\wp-reports\\GS2-M3-彩排腳本.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線B.md'] },
        { step: '3', title: '小組週報', mode: '【模擬】', status: '離線已做', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-b\\wp-reports\\GS2-M3-彩排報告.md', 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m2-m5-facfc4-20261215\\summary.json'] },
        { step: '4', title: '關懷開單', mode: '【模擬】', status: '離線已做', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-b\\wp-reports\\GS2-M3-彩排報告.md', 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m2-m5-facfc4-20261215\\summary.json'] },
        { step: '5', title: '關懷結案', mode: '【模擬】', status: '離線已做', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-b\\wp-reports\\GS2-M3-彩排報告.md', 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m2-m5-facfc4-20261215\\summary.json'] },
        { step: '6', title: '生日祝福', mode: '【模擬】', status: '離線已做', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-b\\wp-reports\\GS2-M3-彩排報告.md', 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m2-m5-facfc4-20261215\\summary.json'] },
        { step: '7a', title: '三席課程與競爭報名（模擬）', mode: '【模擬】', status: '離線已做', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-b\\wp-reports\\GS2-M3-彩排報告.md', 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m2-m5-facfc4-20261215\\summary.json'] },
        { step: '7b', title: '課程上架與沙箱付款', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-b\\wp-reports\\GS2-M3-彩排腳本.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線A.md'] },
        { step: '8a', title: '測試付款、現金代登與原回呼重送（模擬）', mode: '【模擬】', status: '離線已做', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-b\\wp-reports\\GS2-M3-彩排報告.md', 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m2-m5-facfc4-20261215\\summary.json'] },
        { step: '8b', title: '奉獻沙箱付款與核銷', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-b\\wp-reports\\GS2-M3-彩排腳本.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線A.md'] }
      ]
    },
    {
      id: 'M4', title: '一間教會的一個月', ownerLane: '線 B', requiresLive: true,
      currentProgress: '實機尚未開始；線 B 已完成 M3 步驟 1 並關閉 g280 窗口，下一步是開啟 M4 g290 窗口並先做 Published 離線比對，再開始 M4 實機。更新：2026-12-16 10:31 Asia/Taipei (UTC+08:00)。負責：線 B。',
      integrationSha: 'facfc4dde29e0f351f09a905fd48398182c8e828',
      executionEnvironment: '本機離線 Release 測試（共用安全入口）；尚未找到 M4 寫入窗口與 LiveGS2 實機回執',
      tenantCodeSegment: 'g290–g299（線 B 公告的代碼段；本輪建立狀態未找到證據）',
      tenantCreateEvidence: '未找到證據（需要你協助.md 尚未找到 M4 建戶開始／完成回執）',
      tenantCleanupEvidence: '未找到證據（本輪精確清理讀回未找到）',
      firstRoundSimulationAt: '未找到證據（facfc4 同 SHA 離線結果有回執；M4 模擬完成時間未單獨記錄）',
      preliminaryEvidenceAt: '2026-12-15 21:35 Asia/Taipei (UTC+08:00)（先行取證時間，不是第一輪模擬完成時間）',
      result: '待判定', blockingDefects: 'M34-001 測試前置未在缺陷檔解除；M34-002 同一原請假案 F4／F9 24／48／72 小時權威時間軸未完成。',
      ordinaryDefects: '未找到證據（沒有可讀的一般缺陷登錄）', defectFile: 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\彩排缺陷-M3／M4.md',
      reportPath: 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-b\\wp-reports\\GS2-M4-彩排報告.md',
      remainingWork: '線 B 的 g290–g299 測試教會／自有表 LiveGS2 回執；M4 第 10 步同一原案 F4／F9 權威時間軸與其餘手機、清理證據。',
      estimatedCompletion: '未找到證據（來源沒有預估完成時間）',
      secondRoundUserDecisions: 'R2-C-019 手機與使用者判定；R2-C-030 同一原請假案 F4／F9 權威時間軸；R2-A-024／R2-B-029、031 跨包實機。',
      steps: [
        { step: '1a', title: '月行事曆載入（模擬）', mode: '【模擬】', status: '離線已做', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-b\\wp-reports\\GS2-M4-彩排報告.md', 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m2-m5-facfc4-20261215\\summary.json'] },
        { step: '1b', title: '建立主題、班表與課程', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-b\\wp-reports\\GS2-M4-彩排腳本.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線B.md'] },
        { step: '2', title: '同時段場地競爭', mode: '【模擬】', status: '離線已做', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-b\\wp-reports\\GS2-M4-彩排報告.md', 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m2-m5-facfc4-20261215\\summary.json'] },
        { step: '3', title: '發布班表', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-b\\wp-reports\\GS2-M4-彩排腳本.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線B.md'] },
        { step: '4', title: '婉拒與遞補', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-b\\wp-reports\\GS2-M4-彩排腳本.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線B.md'] },
        { step: '5', title: '催覆與缺口', mode: '【模擬】', status: '離線已做', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-b\\wp-reports\\GS2-M4-彩排報告.md', 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m2-m5-facfc4-20261215\\summary.json'] },
        { step: '6', title: '組內互斥與跨組提醒', mode: '【模擬】', status: '離線已做', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-b\\wp-reports\\GS2-M4-彩排報告.md', 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m2-m5-facfc4-20261215\\summary.json'] },
        { step: '7', title: '跨週末特休與代理核准', mode: '【模擬】', status: '離線已做', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-b\\wp-reports\\GS2-M4-彩排報告.md', 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m2-m5-facfc4-20261215\\summary.json'] },
        { step: '8', title: '颱風停班登錄', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-b\\wp-reports\\GS2-M4-彩排腳本.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線B.md'] },
        { step: '9', title: '主日前 D-3／D-1 提醒', mode: '【模擬】', status: '離線已做', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-b\\wp-reports\\GS2-M4-彩排報告.md', 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m2-m5-facfc4-20261215\\summary.json'] },
        { step: '10', title: '同一原案簽核逾時 24／48／72 小時', mode: '【模擬】', status: '移第二輪＋R2 編號', evidence: ['C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\彩排缺陷-M3／M4.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線C.md'] }
      ]
    },
    {
      id: 'M5', title: '一個帳期', ownerLane: '線 A', requiresLive: false,
      currentProgress: '第一輪模擬與自有帳期 LiveGS2 已完成，測試資料已精確清理；90 最終判定與手機步驟仍列第二輪。下一步等待 90 判定。更新：2026-12-16 10:22 Asia/Taipei (UTC+08:00)。負責：線 A。',
      integrationSha: 'facfc4dde29e0f351f09a905fd48398182c8e828',
      executionEnvironment: '本機完整 Program.BuildApplication Host 連 goodshepherd20；非測試站部署，未呼叫銀行或 LINE',
      tenantCodeSegment: 'g190–g199（本輪使用 g190；測試教會建立／清理均有回執）',
      tenantCreateEvidence: 'C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M5\\live-a393c4697e184952b8f838d461c7c408\\receipt.json',
      tenantCleanupEvidence: 'C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M5\\live-a393c4697e184952b8f838d461c7c408\\tenant-cleanup.json',
      firstRoundSimulationAt: '2026-12-16 05:06–05:20 Asia/Taipei (UTC+08:00)（LiveGS2 測項完成及報告回填）',
      preliminaryEvidenceAt: '2026-12-15 20:45 Asia/Taipei (UTC+08:00)（早期離線取證，與本次模擬分開）',
      result: '待判定', blockingDefects: '已登錄的 GS2-M5-001、GS2-M5-002 均有重測通過記錄；第一輪整體仍待 90 判定與第二輪手機項目。',
      ordinaryDefects: '未找到證據（未發現獨立的一般缺陷列）', defectFile: 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\彩排缺陷-M5.md',
      reportPath: 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M5-彩排報告.md',
      remainingWork: '90 使用者最終判定；手機付款／恢復；同輪未取得的全站 Hangfire、Channel 宮格／alias、名額資源讀回。既有 M5 帳期自有列 LiveGS2 已完成並精確清理。',
      estimatedCompletion: '未找到證據（來源沒有預估完成時間）',
      secondRoundUserDecisions: 'R2-A-029 手機、使用者最終判定與全站資源缺項；90 保持待判定。',
      steps: [
        { step: '1', title: 'D1 帳單', mode: '【模擬】', status: '離線已做', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M5-彩排報告.md', 'C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M5\\live-a393c4697e184952b8f838d461c7c408\\receipt.json'] },
        { step: '2', title: 'D5 成功／拒絕／未知分類', mode: '【模擬】', status: '離線已做', evidence: ['C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M5\\first-round-simulation-652c92a61\\evidence-index.md', 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M5-彩排報告.md'] },
        { step: '3', title: 'D8／D11／D12', mode: '【模擬】', status: '離線已做', evidence: ['C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M5\\first-round-simulation-652c92a61\\evidence-index.md', 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M5-彩排報告.md'] },
        { step: '4', title: '次期暫停', mode: '【模擬】', status: '離線已做', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M5-彩排報告.md'] },
        { step: '5', title: '手機補繳恢復', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M5-彩排腳本.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線A.md'] },
        { step: '6', title: '異常回呼拒絕', mode: '【模擬】', status: '離線已做', evidence: ['C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M5\\first-round-simulation-652c92a61\\evidence-index.md', 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M5-彩排報告.md'] },
        { step: '7', title: '停試用與隔離清理', mode: '【模擬】', status: '離線已做', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M5-彩排報告.md'] },
        { step: '8', title: '3.00%／大於 3% 對帳', mode: '【模擬】', status: '離線已做', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M5-彩排報告.md', 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m2-m5-facfc4-20261215\\summary.json'] }
      ]
    },
    {
      id: 'M6', title: 'Pilot 準備完成', ownerLane: '線 C', requiresLive: true,
      currentProgress: 'M3 步驟 1 已完成並清理 g280；M4 尚未開始實機。M6 尚未執行，仍需 M4 同版回執及線 C 的 M2–M5 同 SHA 複驗。下一步先由線 B 完成 M4，再由線 C 重跑 M2–M5 與 M6。更新：2026-12-16 10:31 Asia/Taipei (UTC+08:00)。負責：線 C。',
      integrationSha: 'facfc4dde29e0f351f09a905fd48398182c8e828',
      executionEnvironment: '本機離線 Release 測試（共用安全入口；未證明測試站部署同 SHA）',
      tenantCodeSegment: '壓力腳本指定 g050–g069；本次 5 項模擬並未建立此二十間測試教會',
      tenantCreateEvidence: '未找到證據（本次 M6 僅離線壓力，未建 g050–g069）',
      tenantCleanupEvidence: '未找到證據（本次沒有測試教會建立，因此沒有同輪清理回執）',
      firstRoundSimulationAt: '2026-12-16 00:02 Asia/Taipei (UTC+08:00)（M2–M5 同 SHA 離線複驗後執行 M6）',
      preliminaryEvidenceAt: '2026-12-08 09:58 Asia/Taipei (UTC+08:00)（較早先行模擬，不取代本次同 SHA 複驗）',
      result: '待判定', blockingDefects: '未找到已登錄的 M6 模擬阻擋缺陷；L2／L3、同輪資料清理及資源基線仍未完成。',
      ordinaryDefects: '未找到證據（未發現獨立的一般缺陷列）', defectFile: '未找到證據',
      reportPath: 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\wp-reports\\GS2-M6-彩排報告.md',
      remainingWork: 'L2 真測試 D365／假 LINE、L3 真 T01、二十教會同輪逐鍵清理及權威資源首末讀回；同版測試站部署回執。',
      estimatedCompletion: '未找到證據（來源沒有預估完成時間）',
      secondRoundUserDecisions: 'R2-C-019 使用者手機與最後判定；R2-C-028 的 L2／L3、T01 與資源讀回。',
      steps: [
        { step: '1', title: 'M2–M5 同 SHA 重跑', mode: '【模擬】', status: '離線已做', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m2-m5-facfc4-20261215\\summary.json', 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\wp-reports\\GS2-C-第一輪最新整合SHA模擬複驗-20261215.md'] },
        { step: '2', title: '離線壓力與 L2／L3', mode: '【模擬】', status: '離線已做', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m6-facfc4-20261216\\summary.json', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線C.md'] },
        { step: '3', title: 'G5-0 Published 結構重播', mode: '【模擬】', status: 'LiveGS2 已做', evidence: ['C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M2\\lane-c-recovery-set-20261208\\phase13-resume-20261208-033521\\phase13-resume-receipt.json', 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\wp-reports\\GS2-M6-彩排報告.md'] },
        { step: '4', title: '受控停用及精確清理', mode: '【模擬】', status: '離線已做', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\wp-reports\\GS2-M6-彩排報告.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線C.md'] },
        { step: '5', title: '就緒來源與保留工作', mode: '【模擬】', status: '離線已做', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\wp-reports\\GS2-M6-彩排報告.md'] },
        { step: '6', title: '轉正式核准檢查', mode: '未分類（腳本原文未標註【模擬】或【手機】）', status: '移第二輪＋R2 編號', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\wp-reports\\GS2-M6-彩排腳本.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線A.md'] }
      ]
    }
  ]
};
