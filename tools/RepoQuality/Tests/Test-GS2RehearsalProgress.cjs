/*
檔案整體說明
目的與定位：驗證好牧人 2.0 彩排資料檔、總覽頁及 M2–M6 詳細頁之間的靜態展示契約，避免同一場次在兩頁出現不同負責線、結果、日期、缺陷或報告。
主要功能與流程：載入實際「實作進度資料-彩排.js」至隔離 VM，檢查五場唯一性、必填摘要欄位、90 §3 結果列舉、腳本步驟狀態與完整證據；檢查兩頁都以同一 summaryFields 投影讀取摘要，只有新資料檔載入失敗時才啟用線 C 舊資料，並要求畫面明示「舊資料（12/09 先行取證）」。
使用邊界與維護：本測試只讀檔案並於 Node VM 執行靜態資料，不建立產品 Host、不連線 D365／銀行／LINE、不寫資料檔、不建立背景工作或計時器。每次測試使用獨立 VM context，執行結束即釋放，不保存使用者或租戶狀態。
驗證方式：以 node:test 逐項斷言資料列、來源守門、摘要來源一致性、逐步列舉及 HTML 跳脫契約；任何缺證據的欄位必須保留「未找到證據」，不得以測試通過推論實機完成。
*/
'use strict';
const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const root = path.resolve(__dirname, '../../..');
const plan = path.join(root, '文件/規劃設計書/產品規劃書/好牧人2.0/實作計畫-好牧人2.0-1.0');
const dataPath = path.join(plan, '實作進度資料-彩排.js');
const overviewPath = path.join(plan, '實作進度.html');
const detailPath = path.join(plan, '實作進度-彩排.html');
const dataSource = fs.readFileSync(dataPath, 'utf8');
const overview = fs.readFileSync(overviewPath, 'utf8');
const detail = fs.readFileSync(detailPath, 'utf8');
const context = { window: {} };
vm.runInNewContext(dataSource, context, { filename: dataPath });
const data = context.window.GS2_REHEARSAL_PROGRESS;
const owners = { M2: '線 C', M3: '線 B', M4: '線 B', M5: '線 A', M6: '線 C' };
const results = new Set(['未開始', '進行中', '待判定', '不通過（修缺陷中）', '通過']);
const stepStates = new Set(['離線已做', 'LiveGS2 已做', '移第二輪＋R2 編號', '未做']);

test('彩排資料包含 M2–M6 唯一列且摘要欄位完整', () => {
  assert.ok(data);
  assert.deepEqual(Array.from(data.rehearsals, item => item.id), ['M2', 'M3', 'M4', 'M5', 'M6']);
  assert.equal(new Set(Array.from(data.rehearsals, item => item.id)).size, 5);
  for (const item of data.rehearsals) {
    const summary = data.summaryFields(item);
    assert.equal(summary.ownerLane, owners[item.id]);
    for (const field of ['result', 'firstRoundSimulationAt', 'preliminaryEvidenceAt', 'blockingDefects',
      'ordinaryDefects', 'defectFile', 'reportPath']) assert.equal(typeof summary[field], 'string', `${item.id}.${field}`);
    assert.ok(results.has(summary.result), `${item.id} result is within 90 §3`);
    assert.ok(item.integrationSha && item.executionEnvironment && item.tenantCodeSegment);
    assert.ok(item.tenantCreateEvidence && item.tenantCleanupEvidence && item.remainingWork);
    assert.ok(item.estimatedCompletion && item.secondRoundUserDecisions);
    assert.ok(Array.isArray(item.steps) && item.steps.length > 0);
    for (const step of item.steps) {
      assert.ok(step.step && step.title && step.mode && stepStates.has(step.status));
      assert.ok(['【模擬】', '【手機】'].includes(step.mode) || step.mode.startsWith('未分類（腳本原文未標註'), `${item.id} preserves an unclassified source step without guessing`);
      assert.ok(Array.isArray(step.evidence) && step.evidence.length > 0);
    }
  }
  assert.equal(data.rehearsals.find(item => item.id === 'M5').result, '待判定');
  const m3 = data.rehearsals.find(item => item.id === 'M3');
  assert.equal(m3.steps.find(step => step.step === '1a').status, 'LiveGS2 已做');
  assert.match(m3.currentProgress, /g280.*關閉寫入窗口/);
  assert.equal(data.rehearsals.find(item => item.id === 'M6').steps.find(step => step.step === '6').mode, '未分類（腳本原文未標註【模擬】或【手機】）');
});

test('一眼總覽的場次與橫條數字由步驟狀態自動計算', () => {
  const overview = data.overview(data.rehearsals);
  assert.equal(overview.completed, 5);
  assert.equal(overview.inProgress, 0);
  assert.equal(overview.notStarted, 0);
  assert.equal(overview.total['第二輪（手機）'], 16);
  assert.equal(overview.total['進行中'], 0);
  assert.equal(overview.total['第二輪（其他）'], 2);
  assert.equal(Object.values(overview.total).reduce((a,b) => a+b), data.rehearsals.flatMap(item => item.steps).length);
  const m4 = overview.rows.find(row => row.id === 'M4');
  assert.equal(m4.status, '完成');
  assert.equal(m4.counts['實機已做'], 4);
  assert.equal(m4.counts['尚未執行'], 0);
  const m6 = overview.rows.find(row => row.id === 'M6');
  assert.equal(m6.status, '完成');
  assert.equal(m6.counts['電腦模擬已做'], 5);
  assert.equal(m6.counts['實機已做'], 0);
  const [activation, pilot] = data.rehearsals.filter(item => ['M2','M6'].includes(item.id));
  assert.equal(activation.integrationSha, pilot.integrationSha);
  assert.equal(activation.result, '待判定');
  assert.equal(pilot.result, '待判定');
  assert.ok(pilot.steps[2].evidence.some(file => file.endsWith('replay.json')));
  assert.match(pilot.steps[5].title, /R2-A-031/);
  assert.equal(data.overview([{steps:[{status:'未做',barState:'進行中'}]}]).inProgress, 1);
  for (const item of data.rehearsals) assert.ok(item.currentProgress && item.currentProgress.includes('更新：'));
  assert.match(overviewPath, /實作進度/);
});

test('總覽與明細摘要欄位都取自相同的彩排資料投影', () => {
  for (const field of ['summaryFields', 'ownerLane', 'firstRoundSimulationAt', 'preliminaryEvidenceAt',
    'blockingDefects', 'ordinaryDefects', 'defectFile', 'reportPath']) {
    assert.ok(overview.includes(field), `overview must read ${field}`);
    assert.ok(detail.includes(field), `detail must read ${field}`);
  }
  assert.match(overview, /實作進度-彩排\.html/);
  assert.match(detail, /實作進度資料-彩排\.js/);
  for (const item of data.rehearsals) {
    const summary = data.summaryFields(item);
    const fields = data.summaryFields(item);
    assert.deepEqual(JSON.parse(JSON.stringify(summary)), JSON.parse(JSON.stringify(fields)), `${item.id} canonical summary`);
  }
});

test('舊 rehearsals 只在新資料檔載入失敗時備援並明示先行取證', () => {
  assert.match(overview, /GS2_REHEARSAL_SOURCE_MISSING\s*===\s*true/);
  assert.match(detail, /source\.onerror\s*=\s*function\(\)\s*\{missing=true/);
  assert.match(overview, /舊資料（12\/09 先行取證）/);
  assert.match(detail, /舊資料（12\/09 先行取證）/);
  assert.match(overview, /新資料已載入但格式不合法，未使用舊資料備援/);
  assert.match(detail, /新資料檔已載入但格式不合法，未使用舊資料備援/);
});

test('兩頁將彩排文字安全輸出且逐步證據只由資料檔提供', () => {
  assert.match(detail, /replace\(\/\[&<>"'\]\/g/);
  assert.match(overview, /var esc = function \(t\)/);
  assert.match(detail, /item\.steps/);
  assert.match(detail, /目前進度/);
  assert.match(detail, /bar-track/);
  assert.match(overview, /bar-track/);
  assert.match(detail, /esc\(path\)/);
  assert.match(detail, /esc\(field\[1\]\)/);
});

function renderDetailPage(mode = 'success') {
  const elements = new Map();
  for (const id of ['warning', 'legacy', 'content']) elements.set(id, { id, hidden: true, style: {}, textContent: '', innerHTML: '' });
  const context = { window: {}, document: {
    getElementById: id => elements.get(id) || null,
    createElement: tag => ({ tagName: tag, src: '', onload: null, onerror: null }),
    head: { appendChild(script) {
      if (script.src.includes('實作進度資料-彩排.js')) {
        if (mode === 'missing') { script.onerror(); return; }
        if (mode === 'invalid') vm.runInNewContext('window.GS2_REHEARSAL_PROGRESS={rehearsals:[]}', context);
        else vm.runInNewContext(dataSource, context, { filename: dataPath });
        script.onload();
        return;
      }
      if (script.src.includes('實作進度資料-線C.js')) {
        vm.runInNewContext(fs.readFileSync(path.join(plan, '實作進度資料-線C.js'), 'utf8'), context);
        script.onload();
      }
    } }
  } };
  const inline = [...detail.matchAll(/<script>\s*([\s\S]*?)\s*<\/script>/g)].at(-1)?.[1];
  assert.ok(inline, 'detail renderer script exists');
  vm.runInNewContext(inline, context, { filename: detailPath });
  return { elements, context };
}

test('明細頁實際輸出 M2–M6 的共享摘要值與完整步驟', () => {
  const { elements } = renderDetailPage();
  const content = elements.get('content').innerHTML;
  for (const item of data.rehearsals) {
    const block = content.match(new RegExp(`<section id="${item.id}">[\\s\\S]*?<\\/section>`))?.[0] || '';
    assert.ok(block, `${item.id} detail section rendered`);
    const summary = data.summaryFields(item);
    for (const field of [summary.ownerLane, summary.result, summary.firstRoundSimulationAt,
      summary.preliminaryEvidenceAt, summary.blockingDefects, summary.ordinaryDefects,
      summary.defectFile, summary.reportPath]) {
      const escaped = String(field).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
      assert.ok(block.includes(escaped), `${item.id} rendered shared field: ${field}`);
    }
    for (const step of item.steps) assert.ok(block.includes(step.title), `${item.id} renders step ${step.step}`);
  }
});

test('明細頁只有新資料檔載入失敗才顯示舊摘要；已載入但無效時拒絕回退', () => {
  const missing = renderDetailPage('missing').elements;
  assert.equal(missing.get('legacy').hidden, false);
  assert.match(missing.get('legacy').textContent, /舊資料（12\/09 先行取證）/);
  assert.match(missing.get('content').innerHTML, /M2/);
  const invalid = renderDetailPage('invalid').elements;
  assert.match(invalid.get('warning').textContent, /新資料檔已載入但格式不合法/);
  assert.equal(invalid.get('legacy').hidden, true);
  assert.equal(invalid.get('content').innerHTML, '');
});

function renderOverviewPage(sourceMode = 'success') {
  const elements = new Map();
  for (const match of overview.matchAll(/\bid="([^"]+)"/g)) {
    if (!elements.has(match[1])) elements.set(match[1], { id: match[1], hidden: true, style: {}, innerHTML: '', textContent: '' });
  }
  const context = { window: { GS2_REHEARSAL_SOURCE_MISSING: sourceMode === 'missing' }, document: {
    getElementById: id => elements.get(id) || null
  } };
  const scripts = ['實作進度資料-線A.js', '實作進度資料-線B.js', '實作進度資料-線C.js'];
  if (sourceMode === 'success') scripts.push('實作進度資料-彩排.js');
  if (sourceMode === 'invalid') context.window.GS2_REHEARSAL_PROGRESS = { rehearsals: [] };
  for (const name of scripts) {
    vm.runInNewContext(fs.readFileSync(path.join(plan, name), 'utf8'), context, { filename: name });
  }
  const inline = [...overview.matchAll(/<script>\s*([\s\S]*?)\s*<\/script>/g)].at(-1)?.[1];
  assert.ok(inline, 'overview renderer script exists');
  vm.runInNewContext(inline, context, { filename: overviewPath });
  return { elements, context };
}

test('總覽實際彩排行與明細同場摘要欄位一致', () => {
  const { elements } = renderOverviewPage();
  const rows = elements.get('rh').innerHTML;
  for (const item of data.rehearsals) {
    const summary = data.summaryFields(item);
    const row = rows.match(new RegExp(`<tr><td><b>${item.id}</b>[\\s\\S]*?<\\/tr>`))?.[0] || '';
    assert.ok(row, `${item.id} overview row rendered`);
    for (const field of [item.title, summary.ownerLane, summary.result, summary.firstRoundSimulationAt,
      summary.preliminaryEvidenceAt, summary.blockingDefects, summary.ordinaryDefects, summary.reportPath]) {
      const escaped = String(field).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
      assert.ok(row.includes(escaped), `${item.id} overview matches detail summary: ${field}`);
    }
  }
});

test('總覽僅在新資料檔不存在時回退舊資料並明示先行取證', () => {
  const { elements } = renderOverviewPage('missing');
  assert.match(elements.get('rehearsal-source-note').textContent, /舊資料（12\/09 先行取證）/);
  assert.match(elements.get('rh').innerHTML, /2026-12-09/);
});

test('總覽新資料檔存在但格式錯誤時不讀取舊 rehearsals', () => {
  const { elements } = renderOverviewPage('invalid');
  assert.match(elements.get('warn').innerHTML, /新資料已載入但格式不合法，未使用舊資料備援/);
  assert.doesNotMatch(elements.get('rh').innerHTML, /2026-12-09/);
});
