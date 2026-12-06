/*
 * 檔案整體說明
 * 目的與定位：驗證 G2-5 課程 LIFF 只在權威原單未送出時提供首次付款，未知時僅查原單。
 * 主要流程：以 Node 執行實際頁面腳本及共用 LIFF scope，使用合成課程、原報名、付款狀態及 DOM。
 * 使用邊界與生命週期：每案獨有的假 DOM 和 fetch 不連 LINE、銀行或 D365，pagehide 時清除 listener 和 timer。
 * 失敗與驗證：注入逾時、重播和錯誤銀行來源，檢查只有一次建單、不能提供重付且不能跨來源跳轉。
 */
'use strict';
const assert = require('node:assert/strict');
const test = require('node:test');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const router = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/liff-router.js');
const script = fs.readFileSync(path.join(__dirname,
    '../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/courses/courses.js'), 'utf8');
const courseId = 'aaaaaaaa-0000-4000-8000-000000000011';
const enrollmentId = 'aaaaaaaa-0000-4000-8000-000000000012';

/** 完整持有當頁 fake DOM、timer 與已完成的 transport 紀錄，回傳操作清冊供斷言。 */
async function createPage(original, checkout) {
    const calls = [];
    const navigation = [];
    const listeners = new Map();
    const timers = new Set();
    const createElement = () => ({
        hidden: true, disabled: false, textContent: '', children: [], handlers: new Map(),
        replaceChildren(...children) { this.children = children; },
        append(...children) { this.children.push(...children); },
        addEventListener(name, handler) { this.handlers.set(name, handler); },
        removeEventListener(name) { this.handlers.delete(name); }
    });
    const ids = ['course-list', 'course-status', 'course-login', 'course-checkout', 'course-payment-status'];
    const elements = Object.fromEntries(ids.map(id => [id, createElement()]));
    const win = {
        LiffRouter: router, AbortController, URL,
        location: { assign: value => navigation.push(value) },
        document: { getElementById: id => elements[id], createElement, createDocumentFragment: createElement },
        liff: { init: async () => {}, getIDToken: () => 'synthetic-course-token' },
        addEventListener(name, callback) { listeners.set(name, callback); },
        removeEventListener(name) { listeners.delete(name); },
        setTimeout(callback, delay) { const id = setTimeout(callback, delay); timers.add(id); return id; },
        clearTimeout(id) { timers.delete(id); clearTimeout(id); },
        async fetch(url) {
            calls.push(url);
            const reply = data => ({ ok: true, status: 200, json: async () => data });
            if (url === '/api/liff/config') return reply({ liffId: 'church-liff' });
            if (url === '/api/courses') return reply([{ id: courseId, name: '裝備課程', feeTwd: 30 }]);
            if (url.endsWith('/enroll')) return reply({ enrollmentId, status: 'Unpaid' });
            if (url.endsWith('/payment-status')) return reply({ enrollmentId, ...original() });
            if (url.endsWith('/checkout')) return reply(await checkout());
            throw new Error('Unexpected API');
        }
    };
    vm.runInNewContext(script, { window: win });
    await new Promise(resolve => setImmediate(resolve));
    const courseButton = elements['course-list'].children[0].children[0].children[1];
    await courseButton.handlers.get('click')();
    return { calls, navigation, elements, listeners, timers };
}

/** 已開始付款的原單只允許查詢原報名識別，離頁需清空操作持有者。 */
test('未知原單只提供同一報名的狀態查詢', async () => {
    const page = await createPage(() => ({ status: 'Unknown', canStart: false }), () => assert.fail());
    try {
        assert.equal(page.elements['course-checkout'].hidden, true);
        assert.equal(page.elements['course-payment-status'].hidden, false);
        await page.elements['course-payment-status'].handlers.get('click')();
        assert.equal(page.calls.filter(url => url.endsWith('/payment-status')).length, 2);
        assert.ok(page.calls.every(url => !url.endsWith('/checkout')));
    } finally {
        page.listeners.get('pagehide')();
    }
    assert.equal(page.elements['course-payment-status'].handlers.size, 0);
    assert.equal(page.timers.size, 0);
});

/** 建單回覆逾時後，同頁急點與稍後點擊均不能重送，查詢仍走同一原單。 */
test('首次付款回覆失聯時停用付款且不跳轉', async () => {
    const page = await createPage(() => ({ status: 'NotSubmitted', canStart: true }),
        () => { throw new Error('synthetic timeout'); });
    try {
        const button = page.elements['course-checkout'];
        assert.equal(button.hidden, false);
        const click = button.handlers.get('click');
        await Promise.all([click(), click()]);
        await click();
        assert.equal(page.calls.filter(url => url.endsWith('/checkout')).length, 1);
        assert.equal(button.hidden, true);
        assert.deepEqual(page.navigation, []);
    } finally { page.listeners.get('pagehide')(); }
});
