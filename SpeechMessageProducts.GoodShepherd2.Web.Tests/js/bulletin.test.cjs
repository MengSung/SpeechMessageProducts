/*
檔案整體說明
目的與定位：驗證 G1-9 LIFF 佈告頁對固定摘要與全文端點的互動契約。
主要功能與流程：以合成 DOM、LIFF、時鐘計時器與 fetch，驗證完整摘要發布、同名不同主鍵、重複主鍵整批拒絕、
錯全文主鍵、登入失效、並行點擊及離頁中止。測試只檢查使用者可見內容及當次安全的傳輸。
使用邊界與維護：合成請求與資料只由各案例持有，沒有外部連線或正式識別。結束觸發 pagehide，逐案核對
計時器、監聽及可見公告歸零。離線測試結果不代表站台或 LINE 手機驗收。
*/
'use strict';

const assert = require('node:assert/strict');
const test = require('node:test');
const router = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/liff-router.js');
const { startBulletinPage } = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/bulletin/bulletin.js');

const index = '/api/gs2/bulletin';
const first = '4d32fd73-93f3-4792-8d43-925564d5009c';
const second = '39530dd8-5659-42f3-a272-94410cb683d2';
const publishedAt = '2026-12-05T13:00:00+00:00';
const summary = (id, title = '同名公告') => ({ id, title, publishedAt });

function pageFixture(t, replies, initialToken = 'synthetic-actor') {
    const listeners = new Map();
    const timers = new Set();
    function node(tagName) {
        const events = new Map();
        listeners.set(events, null);
        return {
            tagName, children: [], textContent: '', hidden: false, disabled: false, dataset: {},
            append(...items) { this.children.push(...items); },
            replaceChildren(...items) {
                this.children = items.flatMap(item => item.tagName === '#fragment' ? item.children : [item]);
            },
            setAttribute() {},
            focus() {},
            addEventListener(name, callback) { events.set(name, callback); },
            removeEventListener(name, callback) { if (events.get(name) === callback) events.delete(name); },
            async dispatch(name, event = {}) { return events.get(name)?.(event); }
        };
    }

    const names = ['list', 'detail', 'title', 'body', 'back', 'status', 'login', 'retry'];
    const elements = Object.fromEntries(names.map(name => [name, node(name)]));
    let token = initialToken;
    const calls = [];
    const win = Object.assign(node('window'), {
        AbortController,
        document: {
            createElement: node, createDocumentFragment: () => node('#fragment'),
            getElementById: name => elements[name.replace('bulletin-', '')]
        },
        liff: { async init() {}, getIDToken: () => token, async login() {} },
        location: { search: '?tenantId=g999&role=admin&redirect=https://example.test/' },
        setTimeout(action, ms) { const id = setTimeout(action, ms); timers.add(id); return id; },
        clearTimeout(id) { timers.delete(id); clearTimeout(id); },
        async fetch(path, options) {
            if (path === '/api/liff/config') return Response.json({ liffId: 'offline' });
            calls.push({ path, options });
            const answer = replies.shift();
            if (typeof answer === 'function') return answer(options.signal);
            if (Number.isInteger(answer)) return new Response(null, { status: answer });
            assert.notEqual(answer, undefined, '不得發出未預期的請求');
            return Response.json(answer);
        }
    });
    t.after(async () => {
        await win.dispatch('pagehide');
        assert.equal(timers.size, 0);
        assert.equal([...listeners.keys()].reduce((count, events) => count + events.size, 0), 0);
        assert.equal(elements.list.children.length, 0);
        assert.equal(elements.body.textContent, '');
    });
    return {
        win, elements, calls,
        changeToken(value) { token = value; },
        pick(i = 0) {
            return elements.list.dispatch('click', { target: elements.list.children[i].children[0] });
        }
    };
}

test('同名不同主鍵各自顯示，全文採固定同源路徑並以純文字發佈', async t => {
    const text = '<strong>公告正文</strong>';
    const page = pageFixture(t, [[summary(first), summary(second)], { id: second, title: '<公告>', body: text }, []]);
    await startBulletinPage(page.win, router);
    assert.deepEqual(page.elements.list.children.map(row => row.children[0].textContent), ['同名公告', '同名公告']);

    await page.pick(1);
    assert.equal(page.elements.title.textContent, '<公告>');
    assert.equal(page.elements.body.textContent, text);
    assert.equal(page.elements.list.children.length, 0);
    await page.elements.back.dispatch('click');
    assert.equal(page.elements.body.textContent, '');
    assert.match(page.elements.status.textContent, /目前沒有公告/);
    assert.deepEqual(page.calls.map(call => call.path), [index, index + '/' + second, index]);
    for (const { options } of page.calls) {
        assert.equal(options.headers.Authorization, 'Bearer synthetic-actor');
        assert.equal(options.credentials, 'omit');
        assert.equal(options.redirect, 'error');
        assert.equal(options.cache, 'no-store');
    }
});

test('重複正式主鍵會拒絕整批摘要，包括不同大小寫的同一 GUID', async t => {
    const page = pageFixture(t, [[summary(first), summary(first.toUpperCase())]]);
    await startBulletinPage(page.win, router);
    assert.equal(page.elements.list.children.length, 0);
    assert.match(page.elements.status.textContent, /無法載入/);
});

test('查無公告與錯配的全文均清除讀取內容，只提供安全的回列表操作', async t => {
    for (const reply of [404, { id: second, title: '不該顯示', body: '不該顯示' }]) {
        const page = pageFixture(t, [[summary(first)], reply]);
        await startBulletinPage(page.win, router);
        await page.pick();
        assert.equal(page.elements.body.textContent, '');
        assert.equal(page.elements.back.hidden, false);
        assert.equal(page.elements.detail.hidden, true);
    }
});

test('缺少 LIFF 身分時只提示登入，HTTP 拒絕時清除剛離開的摘要', async t => {
    const anonymous = pageFixture(t, [], '');
    await startBulletinPage(anonymous.win, router);
    assert.equal(anonymous.calls.length, 0);
    assert.equal(anonymous.elements.login.hidden, false);

    const denied = pageFixture(t, [[summary(first)], 403]);
    await startBulletinPage(denied.win, router);
    await denied.pick();
    assert.equal(denied.elements.list.children.length, 0);
    assert.equal(denied.elements.body.textContent, '');
    assert.match(denied.elements.status.textContent, /目前的教會/);
});

test('離頁中止正文讀取，較晚抵達的回覆不得寫入已清空的頁面', async t => {
    let finish;
    const waiting = new Promise(resolve => { finish = resolve; });
    const page = pageFixture(t, [[summary(first), summary(second)], () => waiting]);
    const scope = await startBulletinPage(page.win, router);
    const staleButton = page.elements.list.children[0].children[0];
    const pending = page.pick();
    await page.elements.list.dispatch('click', { target: staleButton });
    assert.equal(page.calls.length, 2);

    await page.win.dispatch('pagehide');
    assert.equal(page.calls[1].options.signal.aborted, true);
    finish(Response.json({ id: first, title: '遲到的公告', body: '不得發布' }));
    await pending;
    assert.equal(scope.closed, true);
    assert.equal(page.elements.body.textContent, '');
    assert.equal(page.elements.status.textContent, '');
});

test('查詢途中換了登入身分，不發布前一身分的資料', async t => {
    let finish;
    let entered;
    const started = new Promise(resolve => { entered = resolve; });
    const body = new Promise(resolve => { finish = resolve; });
    const page = pageFixture(t, [() => { entered(); return body; }]);
    const work = startBulletinPage(page.win, router);
    await started;
    page.changeToken('other-actor');
    finish(Response.json([summary(first, '原身分的公告')]));
    await work;
    assert.equal(page.elements.list.children.length, 0);
    assert.match(page.elements.status.textContent, /登入/);
});
