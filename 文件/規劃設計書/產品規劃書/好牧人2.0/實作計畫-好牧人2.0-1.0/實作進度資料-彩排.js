/*
檔案整體說明
目的與定位：好牧人 2.0 實作計畫 1.0 的 M2–M6 彩排證據資料，由線 A 維護，供同資料夾的實作進度.html 與實作進度-彩排.html 唯讀顯示。
主要功能與流程：每場記錄負責線、被驗整合 SHA、實際執行環境、測試教會代碼段及建立／清理證據、第一輪模擬時間、90 §3 結果、缺陷、報告、剩餘工作、完成時間證據與第二輪判定項目；steps 逐列對應各場腳本，記錄原文標註的模擬或手機分類、指定狀態及證據完整路徑。第一輪已完成的資料列驗證與第二輪手機操作分列，其他第二輪前置不計入手機或漏做。原腳本未標示分類時明確記為未分類，不代為推測。資料由已存在的報告、TRX、回執與需要你協助.md 支持，缺少來源時使用「未找到證據」，不以相鄰測項或預備代碼推論完成。
使用邊界與維護：本檔是靜態、唯讀、無秘密的展示資料，不連 D365、測試站、LINE、銀行或網路，不執行測試、不建立計時器、不持有外部資源。測試教會代碼僅呈現來源已公告的範圍，不代表已建立或可用；第一輪模擬不等於 90 判定通過。result 限 90 §3 五種值，步驟狀態限離線已做／LiveGS2 已做／移第二輪＋R2 編號／未做。頁面一律跳脫資料文字；僅新資料檔不存在時才由總覽與明細頁讀取線 C 舊 rehearsals，畫面必須標示「舊資料（12/09 先行取證）」；新檔存在但資料不合法時只顯示警告，不得讀舊值。
驗證方式：由 Test-GS2RehearsalProgress.cjs 讀取實際資料檔、總覽 renderer 與明細 renderer，檢查五場唯一性、必要欄位、列舉值、步驟完整性、缺證據標記及惡意文字跳脫；並以進度頁測試及檔案編碼檢查驗證。本檔不承載外部雙模型審查結論。
*/
'use strict';
window.GS2_REHEARSAL_PROGRESS = {
  version: 1,
  lastUpdated: '2026-12-16T12:39:00+08:00',
  barStates: ['電腦模擬已做', '實機已做', '進行中', '尚未執行', '第二輪（手機）', '第二輪（其他）'],
  allowedResults: ['未開始', '進行中', '待判定', '不通過（修缺陷中）', '通過'],
  allowedStepStatuses: ['離線已做', 'LiveGS2 已做', '移第二輪＋R2 編號', '未做'],
  summaryFields: function (item) {
    return { ownerLane: item.ownerLane, result: item.result, firstRoundSimulationAt: item.firstRoundSimulationAt, preliminaryEvidenceAt: item.preliminaryEvidenceAt, blockingDefects: item.blockingDefects, ordinaryDefects: item.ordinaryDefects, defectFile: item.defectFile, reportPath: item.reportPath };
  },
  overview: function (items) {
    var bar = function (step) {
      if (step.mode === '【手機】') return '第二輪（手機）';
      if (step.status === '移第二輪＋R2 編號') return '第二輪（其他）';
      if (step.barState) return step.barState;
      if (step.status === 'LiveGS2 已做') return '實機已做';
      if (step.status === '離線已做') return '電腦模擬已做';
      if (step.status === '未做') return '尚未執行';
      return '尚未執行';
    };
    var counts = function (item) {
      var result = { '電腦模擬已做': 0, '實機已做': 0, '進行中': 0, '尚未執行': 0, '第二輪（手機）': 0, '第二輪（其他）': 0 };
      (Array.isArray(item.steps) ? item.steps : []).forEach(function (step) { result[bar(step)] += 1; });
      return result;
    };
    var stage = function (item, counts) {
      if (counts['進行中'] > 0) return '進行中';
      if (!counts['電腦模擬已做'] && !counts['實機已做']) return '未開始';
      if (counts['尚未執行'] > 0) return '進行中';
      return '完成';
    };
    var rows = (Array.isArray(items) ? items : []).map(function (item) {
      var countsForItem = counts(item);
      return { id: item.id, status: stage(item, countsForItem), counts: countsForItem, total: (Array.isArray(item.steps) ? item.steps : []).length };
    });
    var total = { '電腦模擬已做': 0, '實機已做': 0, '進行中': 0, '尚未執行': 0, '第二輪（手機）': 0, '第二輪（其他）': 0 };
    rows.forEach(function (row) { Object.keys(total).forEach(function (key) { total[key] += row.counts[key]; }); });
    return { rows: rows, total: total, completed: rows.filter(function (row) { return row.status === '完成'; }).length, inProgress: rows.filter(function (row) { return row.status === '進行中'; }).length, notStarted: rows.filter(function (row) { return row.status === '未開始'; }).length };
  },
  rehearsals: [
    {
      id: 'M2', title: '一間教會從申請到會友進來', ownerLane: '線 C', requiresLive: false,
      currentProgress: "線 C 第一輪模擬完成。第 4、8、11 步離線 16／16，手機與 F12 首次註冊移第二輪。更新：2026-12-16 12:39 Asia/Taipei (UTC+08:00)。",
      integrationSha: "554d8ecd27f1414e2bc03a3a6f3f538201fe9ae5",
      executionEnvironment: "本機離線測試，未建立測試教會。",
      tenantCodeSegment: "g001–g049（腳本範圍，本次未建戶）",
      tenantCreateEvidence: "本次為離線模擬，未建立實際測試教會。",
      tenantCleanupEvidence: "無實際租戶待清理。排空與清理僅驗證離線契約。",
      firstRoundSimulationAt: "2026-12-16 12:32:06–12:32:17 Asia/Taipei (UTC+08:00)",
      preliminaryEvidenceAt: '2026-12-15 21:35 Asia/Taipei (UTC+08:00)（先行取證時間，不是第一輪模擬完成時間）',
      result: "待判定", blockingDefects: '未找到已登錄的阻擋缺陷；F12、甲乙歷史、維運備份及同輪資源讀回列剩餘工作。',
      ordinaryDefects: '未找到證據（沒有可讀的一般缺陷登錄）', defectFile: '未找到證據',
      reportPath: "D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\wp-reports\\GS2-M2-彩排報告.md",
      remainingWork: 'F12 首寫／正式父交易、甲乙代碼歷史與當輪權威清冊、維運備份、同一部署資源基線、逐鍵建立與清理回讀、手機步驟。',
      estimatedCompletion: "第一輪模擬完成，第二輪待判定。",
      secondRoundUserDecisions: "手機 R2-C-019、F12 首次註冊 R2-C-033、備份與基準教會 R2-C-012／R2-C-018。",
      steps: [
        { step: '1', title: '加入 OA、送出申請', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M2-彩排腳本.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線C.md'] },
        { step: '2', title: '審核並核對 3a', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M2-彩排腳本.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線C.md'] },
        { step: '3', title: '免費試用與沙箱綁卡', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M2-彩排腳本.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線A.md'] },
        { step: '4', title: '乙教會平行申請至啟用 · 1／1', mode: '【模擬】', status: '離線已做', evidence: ["C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\first-round\\c-guard-1216-1153\\m6\\summary.json", "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\first-round\\c-guard-1216-1153\\m6\\M2Step4ActivationTests\\tests_net10.0_20261216123210.trx", "D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\wp-reports\\GS2-M2-彩排報告.md"] },
        { step: '5', title: '管理員邀請與重送', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M2-彩排腳本.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線C.md'] },
        { step: '6', title: '更換 Logo 與名稱', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M2-彩排腳本.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線C.md'] },
        { step: '7', title: '匯入會友及手機綁定', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M2-彩排腳本.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線C.md'] },
        { step: '8', title: '無邀請碼候選送審 · 1／1', mode: '【模擬】', status: '離線已做', evidence: ["C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\first-round\\c-guard-1216-1153\\m6\\summary.json", "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\first-round\\c-guard-1216-1153\\m6\\RegistrationRehearsalTests\\tests_net10.0_20261216123217.trx", "D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\wp-reports\\GS2-M2-彩排報告.md"] },
        { step: '9', title: '教會消息與回覆', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M2-彩排腳本.md', 'C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線C.md'] },
        { step: '10', title: '跨教會代碼拒絕', mode: '【模擬】', status: '離線已做', evidence: ['D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-a\\wp-reports\\GS2-M2-彩排報告.md', 'D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m2-m5-facfc4-20261215\\summary.json'] },
        { step: '11', title: '排空與精確清理 · 14／14', mode: '【模擬】', status: '離線已做', evidence: ["C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\first-round\\c-guard-1216-1153\\m6\\summary.json", "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\first-round\\c-guard-1216-1153\\m6\\MenuCleanupSessionTests\\tests_net10.0_20261216123213.trx", "D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\wp-reports\\GS2-M2-彩排報告.md"] }
      ]
    },
    {
      id: 'M3', title: '一間教會的一週', ownerLane: '線 B', requiresLive: true,
      currentProgress: "線 B 第一輪模擬完成。g280 LiveGS2 2／2。10 筆出席、10 筆聯絡人清理後讀回零，已關閉寫入窗口。線 C 已完成 M6 同版離線複驗，第二輪待判定。更新：2026-12-16 12:39 Asia/Taipei (UTC+08:00)。",
      integrationSha: "4a52e215637a32cd623ee3bc090a16a80a7d1a22",
      executionEnvironment: "本機完整 Host 連 goodshepherd20。實測基底 520f20402e8c23a81a2457548c52ab54d8bc940f，報告 0f0befd92。整合 SHA 為測試期間遠端版本。",
      tenantCodeSegment: "g280（已清理，manifest 已移除）",
      tenantCreateEvidence: "D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md（g280 建立與業務列讀回）",
      tenantCleanupEvidence: "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M3\\tenant-cleanup-20261216\\g280-test-tenant-cleanup.json",
      firstRoundSimulationAt: "2026-12-16 10:26:23 Asia/Taipei (UTC+08:00)（LiveGS2 測試，第一輪模擬完成）",
      preliminaryEvidenceAt: '2026-12-15 21:35 Asia/Taipei (UTC+08:00)（先行取證時間，不是第一輪模擬完成時間）',
      result: '待判定', blockingDefects: "測試時鐘、欄位投影、清理重入與事件識別已修正，複驗通過。",
      ordinaryDefects: "缺陷紀錄未另列一般缺陷。", defectFile: "D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\彩排缺陷-M3／M4.md",
      reportPath: "D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3-彩排報告.md",
      remainingWork: "第二輪手機簽到及跨包權限驗證。",
      estimatedCompletion: "第一輪模擬已完成，90 待判定。",
      secondRoundUserDecisions: "手機 R2-B-021、跨包 R2-B-020、週報 R2-C-024／R2-B-023、祝福 R2-B-026、課程與奉獻 R2-A-019／R2-B-034。",
      steps: [
        { step: '1a', title: '主日簽到（模擬與實機）', mode: '【模擬】', status: 'LiveGS2 已做', evidence: ["D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md", "D:\\Codex工作副本\\gs2-lane-b\\artifacts\\gs2\\m3m4-live-520f2040\\m3-step-1-eventid-fix\\tests_net10.0_20261216102623.trx", "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M3\\attendance-live-79251f06e8304ec8ba12cd4c947b9395\\readback.json", "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M3\\tenant-cleanup-20261216\\g280-test-tenant-cleanup.json"] },
        { step: '1b', title: '主日簽到（手機第二輪） · R2-B-021', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ["D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md", "D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3-彩排報告.md"] },
        { step: '2', title: '代填／補登 · R2-B-021', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ["D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md", "D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3-彩排報告.md"] },
        { step: '3', title: '小組週報', mode: '【模擬】', status: '離線已做', evidence: ["D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md", "D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m2-m5-facfc4-20261215\\15-M3AttendanceWeeklyRehearsalTests\\tests_net10.0_20261215235954.trx"] },
        { step: '4', title: '關懷開單', mode: '【模擬】', status: '離線已做', evidence: ["D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md", "D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m2-m5-facfc4-20261215\\06-M3CareGreetingRehearsalTests\\tests_net10.0_20261215235850.trx"] },
        { step: '5', title: '關懷結案', mode: '【模擬】', status: '離線已做', evidence: ["D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md", "D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m2-m5-facfc4-20261215\\06-M3CareGreetingRehearsalTests\\tests_net10.0_20261215235850.trx"] },
        { step: '6', title: '生日祝福', mode: '【模擬】', status: '離線已做', evidence: ["D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md", "D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m2-m5-facfc4-20261215\\06-M3CareGreetingRehearsalTests\\tests_net10.0_20261215235850.trx"] },
        { step: '7a', title: '三席課程與競爭報名（模擬）', mode: '【模擬】', status: '離線已做', evidence: ["D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md", "D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m2-m5-facfc4-20261215\\14-M3CourseRehearsalTests\\tests_net10.0_20261215235947.trx"] },
        { step: '7b', title: '課程上架與沙箱付款 · R2-A-019', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ["D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md", "D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3-彩排報告.md"] },
        { step: '8a', title: '測試付款、現金代登與原回呼重送（模擬）', mode: '【模擬】', status: '離線已做', evidence: ["D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md", "D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\artifacts\\test-results\\m2-m5-facfc4-20261215\\summary.json"] },
        { step: '8b', title: '奉獻沙箱付款與核銷 · R2-A-019', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ["D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md", "D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3-彩排報告.md"] }
      ]
    },
    {
      id: 'M4', title: '一間教會的一個月', ownerLane: '線 B', requiresLive: true,
      currentProgress: "線 B 第一輪模擬完成。g290 LiveGS2 1／1。第 3–6 步讀回 12 筆排班資料，清理後零殘留。第 8 步需手機，第 10 步需 F4／F9 同案驗證，均移第二輪。線 C 已完成 M6 同版離線複驗，第二輪待判定。更新：2026-12-16 12:39 Asia/Taipei (UTC+08:00)。",
      integrationSha: "4a52e215637a32cd623ee3bc090a16a80a7d1a22",
      executionEnvironment: "本機完整 Host 連 goodshepherd20。實測基底 520f20402e8c23a81a2457548c52ab54d8bc940f，報告 0f0befd92。整合 SHA 為測試期間遠端版本。",
      tenantCodeSegment: "g290（已清理，manifest 已移除）",
      tenantCreateEvidence: "D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md（g290 建立與業務列讀回）",
      tenantCleanupEvidence: "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M4\\tenant-cleanup-20261216\\g290-test-tenant-cleanup.json",
      firstRoundSimulationAt: "2026-12-16 11:03:37 Asia/Taipei (UTC+08:00)（LiveGS2 測試，第一輪模擬完成）",
      preliminaryEvidenceAt: '2026-12-15 21:35 Asia/Taipei (UTC+08:00)（先行取證時間，不是第一輪模擬完成時間）',
      result: '待判定', blockingDefects: "測試誤限 g201 已修正，g290 複驗通過。",
      ordinaryDefects: "缺陷紀錄未另列一般缺陷。", defectFile: "D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\彩排缺陷-M3／M4.md",
      reportPath: "D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M4-彩排報告.md",
      remainingWork: "第二輪手機發布、邀請與通知、停班操作及同案逾時驗證。",
      estimatedCompletion: "第一輪模擬已完成，90 待判定。",
      secondRoundUserDecisions: "手機及場地 R2-A-024、原邀請 R2-B-031、同案逾時 R2-C-030。",
      steps: [
        { step: '1a', title: '月行事曆載入（模擬）', mode: '【模擬】', status: '離線已做', evidence: ["D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md", "D:\\Codex工作副本\\gs2-lane-b\\artifacts\\gs2\\m3m4-offline-520f2040\\m4-calendar\\tests_net10.0_20261216110632.trx", "D:\\Codex工作副本\\gs2-lane-b\\artifacts\\gs2\\m3m4-offline-520f2040\\m4-calendar\\tests_net48_20261216110634.trx"] },
        { step: '1b', title: '建立主題、班表與課程 · R2-A-024', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ["D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md", "D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M4-彩排報告.md"] },
        { step: '2', title: '同時段場地競爭', mode: '【模擬】', status: '離線已做', evidence: ["D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md", "D:\\Codex工作副本\\gs2-lane-b\\artifacts\\gs2\\m3m4-offline-520f2040\\m4-venue\\tests_net10.0_20261216110652.trx", "D:\\Codex工作副本\\gs2-lane-b\\artifacts\\gs2\\m3m4-offline-520f2040\\m4-venue\\tests_net48_20261216110655.trx"] },
        { step: '3a', title: '排班草稿、名額及候選讀回', mode: '【模擬】', status: 'LiveGS2 已做', evidence: ["D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md", "D:\\Codex工作副本\\gs2-lane-b\\artifacts\\gs2\\m3m4-live-520f2040\\m4-roster-live-retry\\tests_net10.0_20261216110337.trx", "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M4\\service-roster-live-B34M468a5910b37ba\\readback.json", "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M4\\service-roster-live-B34M468a5910b37ba\\cleanup-readback.json", "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M4\\service-roster-live-B34M468a5910b37ba\\resource-baseline.json"] },
        { step: '3b', title: '發布班表（手機） · R2-A-024／R2-B-031', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ["D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md", "D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M4-彩排報告.md"] },
        { step: '4a', title: '婉拒後讀回下一順位', mode: '【模擬】', status: 'LiveGS2 已做', evidence: ["D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md", "D:\\Codex工作副本\\gs2-lane-b\\artifacts\\gs2\\m3m4-live-520f2040\\m4-roster-live-retry\\tests_net10.0_20261216110337.trx", "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M4\\service-roster-live-B34M468a5910b37ba\\readback.json", "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M4\\service-roster-live-B34M468a5910b37ba\\cleanup-readback.json", "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M4\\service-roster-live-B34M468a5910b37ba\\resource-baseline.json"] },
        { step: '4b', title: '婉拒與遞補（手機） · R2-A-024／R2-B-031', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ["D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md", "D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M4-彩排報告.md"] },
        { step: '5', title: '逾時遞補（催覆與缺口離線驗證）', mode: '【模擬】', status: 'LiveGS2 已做', evidence: ["D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md", "D:\\Codex工作副本\\gs2-lane-b\\artifacts\\gs2\\m3m4-live-520f2040\\m4-roster-live-retry\\tests_net10.0_20261216110337.trx", "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M4\\service-roster-live-B34M468a5910b37ba\\readback.json", "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M4\\service-roster-live-B34M468a5910b37ba\\cleanup-readback.json", "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M4\\service-roster-live-B34M468a5910b37ba\\resource-baseline.json", "D:\\Codex工作副本\\gs2-lane-b\\artifacts\\gs2\\m3m4-offline-520f2040\\m4-service-roster-rehearsal\\tests_net10.0_20261216110721.trx"] },
        { step: '6', title: '同一候選並行接受僅一勝（互斥與受眾離線驗證）', mode: '【模擬】', status: 'LiveGS2 已做', evidence: ["D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md", "D:\\Codex工作副本\\gs2-lane-b\\artifacts\\gs2\\m3m4-live-520f2040\\m4-roster-live-retry\\tests_net10.0_20261216110337.trx", "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M4\\service-roster-live-B34M468a5910b37ba\\readback.json", "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M4\\service-roster-live-B34M468a5910b37ba\\cleanup-readback.json", "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\M4\\service-roster-live-B34M468a5910b37ba\\resource-baseline.json", "D:\\Codex工作副本\\gs2-lane-b\\artifacts\\gs2\\m3m4-offline-520f2040\\m4-service-roster-rehearsal\\tests_net10.0_20261216110721.trx"] },
        { step: '7', title: '跨週末特休與代理核准', mode: '【模擬】', status: '離線已做', evidence: ["D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md", "D:\\Codex工作副本\\gs2-lane-b\\artifacts\\gs2\\m3m4-offline-520f2040\\m4-leave-projection\\tests_net10.0_20261216110443.trx", "D:\\Codex工作副本\\gs2-lane-b\\artifacts\\gs2\\m3m4-offline-520f2040\\m4-leave-projection\\tests_net48_20261216110445.trx"] },
        { step: '8', title: '颱風停班登錄 · R2-A-024', mode: '【手機】', status: '移第二輪＋R2 編號', evidence: ["D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md", "D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M4-彩排報告.md"] },
        { step: '9', title: '主日前 D-3／D-1 提醒', mode: '【模擬】', status: '離線已做', evidence: ["D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md", "D:\\Codex工作副本\\gs2-lane-b\\artifacts\\gs2\\m3m4-offline-520f2040\\m4-service-roster-rehearsal\\tests_net10.0_20261216110721.trx"] },
        { step: '10', title: '同一原案簽核逾時 24／48／72 小時 · R2-C-030', mode: '【模擬】', status: '移第二輪＋R2 編號', evidence: ["D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M3／M4-彩排報告.md", "D:\\Codex工作副本\\gs2-lane-b\\wp-reports\\GS2-M4-彩排報告.md"] }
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
      id: 'M6', title: 'Pilot 準備完成', ownerLane: '線 C', requiresLive: false,
      currentProgress: "線 C 第一輪模擬完成。同版 M2–M5 離線 196／196，十階段重播零差異。第二輪再驗壓力、監控及轉正式準備。更新：2026-12-16 12:39 Asia/Taipei (UTC+08:00)。",
      integrationSha: "554d8ecd27f1414e2bc03a3a6f3f538201fe9ae5",
      executionEnvironment: "本機離線測試，未建立測試教會。第 3 步使用已發布匯出檔離線重播。",
      tenantCodeSegment: "g050–g069（腳本範圍，本次未建戶）",
      tenantCreateEvidence: "本次為離線模擬，未建立實際測試教會。",
      tenantCleanupEvidence: "無實際租戶待清理。排空與清理僅驗證離線契約。",
      firstRoundSimulationAt: "2026-12-16 12:32:06–12:35:06 Asia/Taipei (UTC+08:00)",
      preliminaryEvidenceAt: "2026-12-16 00:02 Asia/Taipei (UTC+08:00)（舊版先行取證，以下步驟路徑僅供追溯）",
      result: "待判定", blockingDefects: '未找到已登錄的 M6 模擬阻擋缺陷；L2／L3、同輪資料清理及資源基線仍未完成。',
      ordinaryDefects: '未找到證據（未發現獨立的一般缺陷列）', defectFile: '未找到證據',
      reportPath: "D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\wp-reports\\GS2-M6-彩排報告.md",
      remainingWork: "第二輪執行 L2／L3、監控實測、同輪建戶與清理及轉正式核准檢查。",
      estimatedCompletion: "第一輪模擬完成，第二輪待判定。",
      secondRoundUserDecisions: "L2／L3 R2-C-028、監控實機 R2-B-037、轉正式核准 R2-A-031。",
      steps: [
        { step: '1', title: 'M2–M5 同版複驗 · 196／196', mode: '【模擬】', status: '離線已做', evidence: ["C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\first-round\\c-guard-1216-1153\\m6\\summary.json", "D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\wp-reports\\GS2-M6-彩排報告.md"] },
        { step: '2', title: '離線壓力（L2／L3 移 R2-C-028） · 5／5', mode: '【模擬】', status: '離線已做', evidence: ["C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\first-round\\c-guard-1216-1153\\m6\\summary.json", "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\first-round\\c-guard-1216-1153\\m6\\g5-1-course\\tests_net10.0_20261216123313.trx", "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\first-round\\c-guard-1216-1153\\m6\\g5-1-twenty-churches\\tests_net10.0_20261216123317.trx", "D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\wp-reports\\GS2-M6-彩排報告.md"] },
        { step: '3', title: '已發布匯出檔離線重播 10／10，零差異', mode: '【模擬】', status: '離線已做', evidence: ["C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\first-round\\c-guard-1216-1153\\replay.json", "D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\wp-reports\\GS2-M6-彩排報告.md"] },
        { step: '4', title: '受控停用及精確清理契約 · 101／101', mode: '【模擬】', status: '離線已做', evidence: ["C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\first-round\\c-guard-1216-1153\\m6\\summary.json", "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\first-round\\c-guard-1216-1153\\m6\\TestTenantServiceTests\\tests_net10.0_20261216123322.trx", "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\first-round\\c-guard-1216-1153\\m6\\TestTenantLineCleanupTests\\tests_net10.0_20261216123325.trx", "D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\wp-reports\\GS2-M6-彩排報告.md"] },
        { step: '5', title: '就緒來源與保留工作（監控實機移 R2-B-037） · 15／15', mode: '【模擬】', status: '離線已做', evidence: ["C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\first-round\\c-guard-1216-1153\\m6\\summary.json", "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\first-round\\c-guard-1216-1153\\m6\\ReadySourcePolicyTests\\tests_net10.0_20261216123329.trx", "C:\\ProgramData\\SpeechMessage\\evidence\\gs2\\first-round\\c-guard-1216-1153\\m6\\PilotOperationalContractTests\\tests_net10.0_20261216123332.trx", "D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\wp-reports\\GS2-M6-彩排報告.md"] },
        { step: '6', title: '轉正式核准檢查 · R2-A-031', mode: '未分類（腳本原文未標註【模擬】或【手機】）', status: '移第二輪＋R2 編號', evidence: ["C:\\ProgramData\\SpeechMessage\\lanes\\gs2\\第二輪待補-線A.md", "D:\\音訊科技產品\\系統平台\\SpeechMessageProducts\\.worktrees\\gs2-lane-c\\wp-reports\\GS2-M6-彩排報告.md"] }
      ]
    }
  ]
};
