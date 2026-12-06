/*
檔案整體說明
目的與定位：測試公告管理頁的使用者互動、教會切換與不明回覆保護。
主要功能與流程：以各案獨立的合成 LIFF、DOM 及傳輸驗證頁面範圍、原公告版本、原票證及正文。
注入同一提交遺失回覆、票證失效、切換教會及重複列，斷言可見狀態與無第二次票證。
使用邊界與維護：每案各自持有合成識別，無外部登入及連線。頁面與計時器由既有 scope 管理，
觸發 pagehide 後檢查表單、清單、計時器與事件均回收。
*/
'use strict';
const assert = require('node:assert/strict');
const test = require('node:test');
const router = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/liff-router.js');
const { startBulletinAdminPage } = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/bulletin/manage/admin.js');

const base = '/api/gs2/admin/bulletin';
const id = '4d32fd73-93f3-4792-8d43-925564d5009c';
const group = '39530dd8-5659-42f3-a272-94410cb683d2';
const other = '88d26072-f4c1-4db4-9c6a-509e74ee13c6';
const row = (target = id, status = 100000000) => ({ id: target, status, title: '同名公告', version: '42' });
const list = (...items) => ({ items, hasMore: false });

function fixture(t, answers) {
    const monitors = new Set();
    const timers = new Set();
    const calls = [];
    function node(tag) {
        const listeners = new Map();
        monitors.add(listeners);
        return {
            tag, children: [], value: '', textContent: '', hidden: false, disabled: false,
            append(...items) { this.children.push(...items); },
            replaceChildren(...items) { this.children = items.flatMap(item => item.tag === 'fragment' ? item.children : [item]); },
            setAttribute() {}, focus() {},
            addEventListener(name, fn) {
                if (!listeners.has(name)) listeners.set(name, new Set());
                listeners.get(name).add(fn);
            },
            removeEventListener(name, fn) {
                const callbacks = listeners.get(name);
                callbacks?.delete(fn);
                if (callbacks?.size === 0) listeners.delete(name);
            },
            async dispatch(name, event = {}) {
                for (const callback of [...(listeners.get(name) ?? [])]) await callback(event);
            }
        };
    }
    const names = ['form', 'title', 'body', 'audience', 'group', 'group-field', 'group-prev', 'group-next',
        'expires', 'save', 'list', 'prev', 'next', 'reload', 'retry', 'status', 'operations'];
    const elements = Object.fromEntries(names.map(name => [name, node(name)]));
    const win = Object.assign(node('window'), {
        AbortController,
        document: { createElement: node, createDocumentFragment: () => node('fragment'),
            getElementById: name => elements[name.replace('manage-', '')] },
        liff: { async init() {}, getIDToken: () => 'synthetic-session' },
        setTimeout(fn, duration) { const timer = setTimeout(fn, duration); timers.add(timer); return timer; },
        clearTimeout(timer) { timers.delete(timer); clearTimeout(timer); },
        async fetch(path, options) {
            calls.push({ path, options });
            if (path === '/api/liff/config') return response(200, { liffId: 'synthetic' });
            if (path === base + '/context') return response(200, { ticket: 'original-context' });
            assert.equal(options.headers['X-Bulletin-Context'], 'original-context');
            const answer = answers.shift();
            assert.ok(answer, path);
            assert.equal(path, answer.path);
            if (answer.status === 'lost') throw new Error('reply lost');
            return response(answer.status ?? 200, answer.data);
        }
    });
    t.after(async () => {
        await win.dispatch('pagehide');
        assert.equal(timers.size, 0);
        assert.ok([...monitors].every(events => events.size === 0));
        assert.equal(elements.list.children.length, 0);
        assert.equal(elements.title.value, '');
    });
    return { win, elements, calls };
}
const response = (status, data) => ({ status, ok: status < 300, async json() { return data; } });
const page = (...items) => ({ path: base + '?page=1', data: list(...items) });
const issue = { path: base + '/operation-ticket', data: { ticket: 'original-operation', reconciliationTicket: 'read-original' } };
const commit = (status, data) => ({ path: base + '/operations', status, data });

test('公告管理由原列版本發布，同名正式列各自出現，回覆遺失只重送原票證', async t => {
    const { win, elements, calls } = fixture(t, [page(row(), row(other)), issue, commit('lost'),
        commit(200, row(id, 100000001)), page(row(id, 100000001), row(other))]);
    await startBulletinAdminPage(win, router);
    assert.equal(elements.list.children.length, 2);
    await elements.list.dispatch('click', { target: elements.list.children[0].children.at(-1) });
    const before = calls.find(call => call.path.endsWith('/operations'));
    assert.equal(before.options.body, JSON.stringify({ action: 'publish', id, version: '42' }));
    assert.equal(elements.retry.hidden, false);
    await elements.retry.dispatch('click');
    const writes = calls.filter(call => call.path.endsWith('/operations'));
    assert.equal(writes.length, 2);
    assert.equal(writes[1].options.body, writes[0].options.body);
    assert.equal(writes[1].options.headers['X-Bulletin-Operation-Ticket'], 'original-operation');
    assert.equal(calls.filter(call => call.path.endsWith('/operation-ticket')).length, 1);
    assert.match(elements.status.textContent, /已發布/);
});

test('指定小組草稿使用正式選項並保留公告換行', async t => {
    const { win, elements, calls } = fixture(t, [page(), { path: base + '/groups?page=1', data: list({ id: group, name: '小組' }) },
        issue, commit(200, row()), page(row())]);
    await startBulletinAdminPage(win, router);
    elements.audience.value = '100000003';
    await elements.audience.dispatch('change');
    elements.group.value = group;
    elements.title.value = '  草稿  ';
    elements.body.value = '本文\n保留換行';
    await elements.form.dispatch('submit', { preventDefault() {} });
    const write = calls.find(call => call.path.endsWith('/operations'));
    assert.deepEqual(JSON.parse(write.options.body), { action: 'draft', title: '草稿',
        body: '本文\n保留換行', audience: 100000003, groupId: group, expiresAt: null });
});

test('原票證失效後只查同一原作業，未確認時保持寫入停用', async t => {
    const read = (status, data) => ({ path: base + '/operation-status', status, data });
    const { win, elements, calls } = fixture(t, [page(row()), issue, commit(412),
        read(202), read(200, row(id, 100000001)), page(row(id, 100000001))]);
    await startBulletinAdminPage(win, router);
    await elements.list.dispatch('click', { target: elements.list.children[0].children.at(-1) });
    assert.equal(elements.retry.hidden, false);
    assert.equal(elements.retry.textContent, '查核原作業');
    assert.equal(elements.save.disabled, true);
    await elements.retry.dispatch('click');
    assert.equal(elements.save.disabled, true);
    assert.match(elements.status.textContent, /尚無足以確認/);
    await elements.retry.dispatch('click');
    const writes = calls.filter(call => call.path.endsWith('/operations'));
    const reads = calls.filter(call => call.path.endsWith('/operation-status'));
    assert.equal(calls.filter(call => call.path.endsWith('/operation-ticket')).length, 1);
    assert.equal(writes.length, 1);
    assert.equal(reads.length, 2);
    assert.equal(reads[0].options.body, writes[0].options.body);
    assert.equal(reads[0].options.headers['X-Bulletin-Reconciliation-Ticket'], 'read-original');
    assert.equal(reads[0].options.headers['X-Bulletin-Operation-Ticket'], undefined);
    assert.equal(elements.save.disabled, false);
    assert.match(elements.status.textContent, /已發布/);
});

test('同一登入換教會時清除先前畫面，不送公告內容', async t => {
    const { win, elements, calls } = fixture(t, [page(row()), { path: base + '/operation-ticket', status: 428 }]);
    await startBulletinAdminPage(win, router);
    await elements.list.dispatch('click', { target: elements.list.children[0].children.at(-1) });
    assert.equal(elements.list.children.length, 0);
    assert.equal(elements.form.hidden, true);
    assert.equal(calls.filter(call => call.path.endsWith('/operations')).length, 0);
});

test('重複主鍵拒絕整頁，先前公告不殘留', async t => {
    const { win, elements } = fixture(t, [page(row()), page(row(), row())]);
    await startBulletinAdminPage(win, router);
    await elements.reload.dispatch('click');
    assert.equal(elements.list.children.length, 0);
    assert.match(elements.status.textContent, /無法/);
});
