/*
檔案整體說明
目的與定位：保護 G4-4 兩數畫面的授權、顯示和頁面生命週期。
主要功能與流程：借真 LIFF 頁面 scope，合成官方 SDK 及兩個同源端點。覆蓋兩數成功、拒絕、
回傳多餘欄位、遲到回應、離頁清理及瀏覽器回復重新核權，避免跨使用者保留舊營運數值。
使用邊界與維護：單案 DOM、token、計時器與監聽均由夾具擁有，頁面 scope 在離頁時釋放。
沒有瀏覽器網路、實機 LIFF 或外部權限，通過只證明腳本行為及決定性清除。
*/
'use strict';

const assert = require('node:assert/strict');
const test = require('node:test');
const router = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/liff-router.js');
const { start } = require('../../SpeechMessageProducts.GoodShepherd2.Web/Dashboard/Assets/read.js')(router);

/** 合成 DOM 及監聽器，保留瀏覽器可對同一事件掛多個及綁 AbortSignal 的語意。 */
function fixture(answer) {
    const nodes = new Map();
    const listeners = new Map();
    const timers = new Set();
    const requests = [];
    let reloads = 0;
    const win = {
        AbortController,
        document: { getElementById(id) {
            if (!nodes.has(id)) nodes.set(id, { hidden: true, textContent: '' });
            return nodes.get(id);
        } },
        location: { reload() { reloads++; } },
        liff: {
            async init(options) { assert.deepEqual(options, { liffId: 'synthetic-speechmessage' }); },
            isLoggedIn: () => true,
            getIDToken: () => 'synthetic-dashboard-token'
        },
        addEventListener(name, fn, options = {}) {
            if (!listeners.has(name)) listeners.set(name, new Map());
            listeners.get(name).set(fn, options);
            options.signal?.addEventListener('abort', () => this.removeEventListener(name, fn), { once: true });
        },
        removeEventListener(name, fn) {
            listeners.get(name)?.delete(fn);
            if (listeners.get(name)?.size === 0) listeners.delete(name);
        },
        setTimeout(fn, milliseconds) {
            const timer = setTimeout(fn, milliseconds);
            timers.add(timer);
            return timer;
        },
        clearTimeout(timer) { timers.delete(timer); clearTimeout(timer); },
        async fetch(path, options) {
            requests.push({ path, options });
            if (path === '/api/liff/config') return response(200, { speechMessageLiffId: 'synthetic-speechmessage' });
            return answer();
        }
    };
    return { win, nodes, requests, timers, listeners, reloads: () => reloads,
        fire(name, event = {}) {
            for (const [fn, options] of [...(listeners.get(name) ?? [])]) {
                if (!listeners.get(name)?.has(fn)) continue;
                if (options.once) win.removeEventListener(name, fn);
                fn(event);
            }
        }
    };
}

/** 回應由腳本共用 scope 消費並可取消，測試不擁有網路串流。 */
function response(status, data) {
    return { ok: status >= 200 && status < 300, status, json: async () => data,
        body: { cancel: async () => {} } };
}

test('只以固定同源 API 取兩數，離頁清空且快取頁恢復要求重新核權', async () => {
    const page = fixture(() => response(200, { availableSlots: 7, remainingMessageQuota: 325 }));
    await start(page.win);
    assert.equal(page.requests[1].path, '/api/gs2/operations/dashboard');
    assert.equal(page.requests[1].options.headers.Authorization, 'Bearer synthetic-dashboard-token');
    assert.equal(page.nodes.get('operations-slots').textContent, '7');
    assert.equal(page.nodes.get('operations-quota').textContent, '325');
    assert.equal(page.nodes.get('operations-numbers').hidden, false);
    assert.equal(page.timers.size, 0);
    page.fire('pagehide', { persisted: true });
    assert.equal(page.nodes.get('operations-slots').textContent, '');
    assert.equal(page.nodes.get('operations-quota').textContent, '');
    assert.equal(page.nodes.get('operations-numbers').hidden, true);
    page.fire('pageshow', { persisted: true });
    assert.equal(page.reloads(), 1);
    assert.equal(page.listeners.size, 0);
});

test('離頁取消，遲到成功不可重新顯示並釋放所有短期計時器', async () => {
    let began, finish;
    const requested = new Promise(resolve => { began = resolve; });
    const page = fixture(() => new Promise(resolve => { finish = resolve; began(); }));
    const pending = start(page.win);
    await requested;
    page.fire('pagehide');
    finish(response(200, { availableSlots: 7, remainingMessageQuota: 325 }));
    await pending;
    assert.equal(page.requests[1].options.signal.aborted, true);
    assert.equal(page.nodes.get('operations-numbers').hidden, true);
    assert.equal(page.timers.size, 0);
});

for (const [status, data] of [
    [403, { availableSlots: 7, remainingMessageQuota: 325 }],
    [503, { availableSlots: 7, remainingMessageQuota: 325 }],
    [200, { availableSlots: 7, remainingMessageQuota: -1 }],
    [200, { availableSlots: 7, remainingMessageQuota: 325, live: true }]
]) {
    test('權限、就緒或兩數形狀不符時清除原值 ' + status + JSON.stringify(data), async () => {
        const page = fixture(() => response(status, data));
        page.win.document.getElementById('operations-slots').textContent = '11';
        page.win.document.getElementById('operations-quota').textContent = '130';
        page.win.document.getElementById('operations-numbers').hidden = false;
        await start(page.win);
        assert.equal(page.nodes.get('operations-slots').textContent, '');
        assert.equal(page.nodes.get('operations-quota').textContent, '');
        assert.equal(page.nodes.get('operations-numbers').hidden, true);
        assert.equal(page.timers.size, 0);
        assert.notEqual(page.nodes.get('operations-status').textContent, '');
    });
}
