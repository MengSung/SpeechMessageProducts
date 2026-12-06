/*
檔案整體說明
目的與定位：直接執行管理中心的牧養表單控制器，以合成 DOM、LIFF 與 HTTP 驗證瀏覽器操作。
主要功能與流程：確認讀回穩定識別、同名節點、相符版本的新增與搬移、失敗後停止寫入及跨教會清空。
使用邊界與維護：假請求不連網，每案擁有自己的主體、候選及事件；頁面結束後確認計時器、事件與節點歸還。
*/
'use strict';
const assert = require('node:assert/strict');
const test = require('node:test');
const { createPageScope } = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/liff-router.js');
const { mountPastoralTree } = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/admin/pastoral-tree.js');

const first = '00000000-0000-4000-8000-000000000001';
const second = '00000000-0000-4000-8000-000000000002';
const created = '00000000-0000-4000-8000-000000000003';
const tag = '"' + 'a'.repeat(64) + '"';

/** 單案擁有的簡單 DOM 與有限回應佇列，請求參數由測試逐項核對。 */
function createPage(t, replies) {
    const listeners = new Map();
    const timers = new Set();
    const requests = [];
    const element = () => ({
        value: '', hidden: false, disabled: false, children: [],
        addEventListener(name, fn) { listeners.set(this, fn); },
        removeEventListener() { listeners.delete(this); },
        replaceChildren(...children) { this.children = children; },
        append(node) { this.children.push(node); }
    });
    const nodes = Object.fromEntries(['pastoral-form', 'pastoral-node', 'pastoral-name-field', 'pastoral-name',
        'pastoral-parent', 'pastoral-submit', 'pastoral-reload', 'pastoral-status'].map(id => [id, element()]));
    const win = Object.assign(element(), {
        AbortController,
        setTimeout(callback, delay) {
            const timer = setTimeout(callback, delay);
            timers.add(timer);
            return timer;
        },
        clearTimeout(timer) { timers.delete(timer); clearTimeout(timer); },
        document: { getElementById: id => nodes[id], createElement: element },
        liff: { getIDToken: () => 'synthetic-token' },
        async fetch(url, init) {
            assert.equal(url, '/api/gs2/admin/settings/pastoral-tree');
            assert.equal(init.headers.Authorization, 'Bearer synthetic-token');
            assert.equal(init.redirect, 'error');
            requests.push(init);
            const reply = replies.shift();
            if (reply instanceof Error) throw reply;
            assert.ok(reply);
            return { status: reply.status, ok: reply.status === 200, headers: { get: () => tag },
                json: async () => reply.data, body: { cancel: async () => {} } };
        }
    });
    const scope = createPageScope(win);
    t.after(() => {
        scope.dispose();
        assert.equal(listeners.size, 0);
        assert.equal(timers.size, 0);
        assert.equal(nodes['pastoral-node'].children.length, 0);
        assert.equal(nodes['pastoral-name'].value, '');
    });
    return { win, scope, nodes, requests, event: id => listeners.get(nodes[id])({ preventDefault() {} }) };
}

/** 使用同名節點驗證身分與父鏈不會被顯示文字合併。 */
function tree(version, nodes = [{ id: first, parentId: null, name: '小組' },
    { id: second, parentId: first, name: '小組' }]) {
    return { status: 200, data: { version, nodes } };
}

test('新增使用讀回版號，確認後重新讀取完整樹', async t => {
    const page = createPage(t, [tree(1), { status: 200, data: { version: 2, nodeId: created } }, tree(2)]);
    await mountPastoralTree(page.win, page.scope);
    assert.deepEqual(page.nodes['pastoral-node'].children.map(option => option.value), ['', first, second]);
    page.nodes['pastoral-name'].value = '新小組';
    page.nodes['pastoral-parent'].value = first;
    await page.event('pastoral-form');
    assert.deepEqual(page.requests.map(request => request.method), ['GET', 'POST', 'GET']);
    assert.equal(page.requests[1].headers['If-Match'], tag);
    assert.deepEqual(JSON.parse(page.requests[1].body), { expectedVersion: 1, parentId: first, name: '新小組' });
});

test('搬移保留節點識別，選單排除自己及其後代', async t => {
    const page = createPage(t, [tree(1), { status: 200, data: { version: 2, nodeId: second } }, tree(2)]);
    await mountPastoralTree(page.win, page.scope);
    page.nodes['pastoral-node'].value = first;
    await page.event('pastoral-node');
    assert.deepEqual(page.nodes['pastoral-parent'].children.map(option => option.value), ['']);
    page.nodes['pastoral-node'].value = second;
    await page.event('pastoral-node');
    page.nodes['pastoral-parent'].value = '';
    await page.event('pastoral-form');
    assert.equal(page.requests[1].method, 'PUT');
    assert.deepEqual(JSON.parse(page.requests[1].body), { expectedVersion: 1, parentId: null, nodeId: second });
});

for (const failure of [409, 412, new Error('合成傳輸故障')]) {
    test(`寫入遭遇 ${failure} 後停用重送，手動載入只執行 GET`, async t => {
        const page = createPage(t, [tree(1), typeof failure === 'number' ? { status: failure } : failure, tree(2)]);
        await mountPastoralTree(page.win, page.scope);
        page.nodes['pastoral-name'].value = '保留草稿';
        await page.event('pastoral-form');
        assert.equal(page.nodes['pastoral-submit'].disabled, true);
        assert.equal(page.nodes['pastoral-name'].value, failure === 412 ? '' : '保留草稿');
        await page.event('pastoral-form');
        await page.event('pastoral-reload');
        assert.deepEqual(page.requests.map(request => request.method), ['GET', 'POST', 'GET']);
    });
}

test('重複正式識別拒絕整份候選', async t => {
    const page = createPage(t, [tree(1, [{ id: first, parentId: null, name: '甲' }, { id: first, parentId: null, name: '乙' }])]);
    await mountPastoralTree(page.win, page.scope);
    assert.equal(page.nodes['pastoral-form'].hidden, true);
    assert.equal(page.nodes['pastoral-submit'].disabled, true);
});
