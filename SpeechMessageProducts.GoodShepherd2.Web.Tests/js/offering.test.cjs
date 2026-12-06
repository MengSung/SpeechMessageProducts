/*
 * 檔案整體說明
 * 目的與定位：防止 G2-6 奉獻頁在原款未知時提示再付款或建立新原單。
 * 主要流程：Node 執行實際頁面腳本和共用 LIFF scope；注入已登入、原單未知與付款頁缺失的合成回應。
 * 使用邊界與維護：每案例擁有獨立 DOM、fetch、timer、listener 及合成識別，無外部 I/O、真實付款或會友。
 * 失敗與驗證：刷新看到未知只查原單，不公開奉獻表單及送出按鈕；缺導向與雙擊都不能再建單。
 * 清理：pagehide 後確認無殘留 listener 和 timer，輸入與付款狀態清空。
 */
'use strict';
const assert = require('node:assert/strict');
const test = require('node:test');
const path = require('node:path');
const fs = require('node:fs');
const vm = require('node:vm');
const router = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/liff-router.js');
const script = () => fs.readFileSync(path.join(__dirname,
    '../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/offering/offering.js'), 'utf8');
const draftId = 'aaaaaaaa-0000-4000-8000-000000000021';

/** 載入只屬當次合成會員的原單，擁有並清理整個模擬頁面。 */
async function pageFor(status) {
    const listeners = new Map();
    const timers = new Set();
    const calls = [];
    const ids = ['offering-status', 'offering-login', 'offering-form', 'offering-category', 'offering-amount',
        'offering-note', 'offering-checkout', 'offering-check', 'offering-new', 'offering-prepare'];
    const create = () => ({
        hidden: true, value: '', textContent: '', handlers: new Map(),
        addEventListener(name, handler) { this.handlers.set(name, handler); },
        removeEventListener(name) { this.handlers.delete(name); }
    });
    const dom = Object.fromEntries(ids.map(id => [id, create()]));
    const win = {
        LiffRouter: router, AbortController, URL, location: { assign() { assert.fail('Unexpected checkout redirect'); } },
        document: { getElementById: id => dom[id] },
        liff: { init: async () => {}, getIDToken: () => 'synthetic-token' },
        addEventListener(name, cb) { listeners.set(name, cb); },
        removeEventListener(name) { listeners.delete(name); },
        setTimeout(cb, delay) { const t = setTimeout(cb, delay); timers.add(t); return t; },
        clearTimeout(t) { timers.delete(t); clearTimeout(t); },
        async fetch(url, options) {
            calls.push([url, options.method]);
            const reply = data => ({ ok: true, status: 200, json: async () => data });
            if (url === '/api/liff/config') return reply({ liffId: 'church-liff' });
            if (url === '/api/offerings/card/current' || url === '/api/offerings/card/' + draftId)
                return reply({ draftId, status, canStart: status === 'Prepared' });
            if (url === '/api/offerings/card/' + draftId + '/checkout')
                return reply({ draftId, status: 'Unknown', canStart: false, paymentPage: null });
            assert.fail('Unexpected ' + url);
        }
    };
    vm.runInNewContext(script(), { window: win });
    await new Promise(resolve => setImmediate(resolve));
    return { dom, listeners, timers, calls };
}

/** 重開未知原單時不需要輸入個人資訊，也不提供再奉獻選項。 */
test('重開時只查同一未知原單並隱藏付款及新奉獻', async () => {
    const page = await pageFor('Unknown');
    try {
        assert.equal(page.dom['offering-check'].hidden, false);
        assert.equal(page.dom['offering-checkout'].hidden, true);
        assert.equal(page.dom['offering-form'].hidden, true);
        assert.equal(page.dom['offering-new'].hidden, true);
        await page.dom['offering-check'].handlers.get('click')();
        assert.deepEqual(page.calls.at(-1), ['/api/offerings/card/' + draftId, 'GET']);
    } finally { page.listeners.get('pagehide')(); }
    assert.equal(page.dom['offering-check'].handlers.size, 0);
    assert.equal(page.timers.size, 0);
});

/** 缺銀行頁為未知，併行和稍後點擊都只有一次送出權。 */
test('付款頁缺失或雙擊不會再次送出', async () => {
    const page = await pageFor('Prepared');
    try {
        const button = page.dom['offering-checkout'];
        assert.equal(button.hidden, false);
        const submit = button.handlers.get('click');
        await Promise.all([submit(), submit()]);
        await submit();
        assert.equal(page.calls.filter(([url]) => url.endsWith('/checkout')).length, 1);
        assert.equal(button.hidden, true);
        assert.equal(page.dom['offering-check'].hidden, false);
    } finally { page.listeners.get('pagehide')(); }
});
