/*
 * 檔案整體說明
 * 目的與定位：離線測試 G3-2 LIFF 可用時段只配對目前場地及日期。
 * 主要功能與流程：執行真實頁面控制器，輸入合成資源及可用時段，推進場地／日期切換並回傳延遲回覆。
 * 使用邊界與維護：DOM、認證及網路由個別案例合成，沒有外部資料、token、開啟的 listener 或 timer。
 * 失敗與驗證：測試已發布快照清除及晚到回覆不得復活，所有合成待決操作在結束前完成。
 */
'use strict';

const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { join } = require('node:path');
const { test } = require('node:test');
const vm = require('node:vm');

const script = readFileSync(join(__dirname, '../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/venue/venue.js'), 'utf8');
const resourceA = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa';
const resourceB = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb';
const available = [{ startsAt: '2027-01-02T09:00:00+08:00', available: true }];

/** 建立測試擁有的最小 DOM 元件，只支援真控制器使用的候選發布操作。 */
function element() {
    return {
        hidden: false, value: '', textContent: '', children: [], listeners: new Map(),
        append(child) { this.children.push(child); },
        replaceChildren(fragment) { this.children = fragment ? [...fragment.children] : []; },
        fire(event) { return this.listeners.get(event)?.(); }
    };
}

/** 每案單獨啟動真實控制器。HTTP 回應由測試顯式交還，不建立 HTTP 或共用瀏覽器狀態。 */
async function page() {
    const elements = new Map();
    const get = name => {
        if (!elements.has(name)) elements.set(name, element());
        return elements.get(name);
    };
    let respondToAvailability;
    const scope = {
        closed: false, assertActive() {}, addCleanup() {},
        listen(node, event, listener) { node.listeners.set(event, listener); },
        waitFor(work) { return work; }
    };
    const window = {
        document: {
            getElementById: name => get(name.slice(6)),
            createDocumentFragment: element, createElement: element
        },
        liff: { getIDToken: () => 'synthetic', init: () => Promise.resolve() },
        LiffRouter: {
            createPageScope: () => scope,
            loadConfig: async () => ({ liffId: 'synthetic' }),
            isGuid: item => item === resourceA || item === resourceB,
            requestJson: (_window, _scope, path) => path === '/api/venues/resources'
                ? Promise.resolve({ ok: true, data: [{ id: resourceA, name: '甲' }, { id: resourceB, name: '乙' }] })
                : new Promise(resolve => { respondToAvailability = data => resolve({ ok: true, data }); })
        }
    };
    vm.runInNewContext(script, { window });
    await new Promise(resolve => setImmediate(resolve));
    get('resource').value = resourceA;
    get('day').value = '2027-01-02';
    return { get, respond: data => respondToAvailability(data) };
}

test('changing the venue date clears displayed slots', async () => {
    const fixture = await page();
    const loading = fixture.get('availability').fire('click');
    fixture.respond(available);
    await loading;
    assert.equal(fixture.get('slots').children.length, 1);

    fixture.get('day').value = '2027-01-03';
    fixture.get('day').fire('change');

    assert.equal(fixture.get('slots').children.length, 0);
});

test('a previous selection response stays stale after moving away and back', async () => {
    const fixture = await page();
    const loading = fixture.get('availability').fire('click');
    fixture.get('resource').value = resourceB;
    fixture.get('resource').fire('change');
    fixture.get('resource').value = resourceA;
    fixture.get('resource').fire('change');
    fixture.respond(available);
    await loading;

    assert.equal(fixture.get('slots').children.length, 0);
});
