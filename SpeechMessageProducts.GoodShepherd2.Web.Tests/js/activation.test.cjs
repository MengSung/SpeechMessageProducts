/*
檔案整體說明
目的與定位：驗證 G1-3 啟用頁的本人報價、單次付款提交與銀行付款頁導向。
主要功能與流程：以 Node 執行頁面入口，截取報價與付款路徑、SDK 組態和 Bearer 標頭，核對方案顯示、點擊及有限結果。
使用邊界與維護：合成案件及 SDK 宣告僅存在各測試的頁面物件內，無真實 LINE、D365、網路或付款操作。
故障與驗證：注入未登入、歧義案件、HTTP 拒絕、快速點擊及等待中離頁，確認未知保持確認中、只送一次、遲到的付款頁不觸發跳轉。合成終態驗證拒絕與取消各自的固定訊息及後續零付款請求。
資源與清理：各測試擁有自己的 window、DOM、fetch 與監聽清冊。離頁清空報價、停用按鈕、取消請求並回到零監聽、零 timer，無跨案共享狀態。
*/
'use strict';

const assert = require('node:assert/strict');
const test = require('node:test');
const { start } = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/apply/activate.js');

const applicationId = '51bf8529-9952-4ddb-bf3e-90c2f6bc4421';

/** 建立單一頁面、記錄傳輸與清理，不替換產品共用的 LIFF 資源 owner。 */
function createPage({ search = `?applicationId=${applicationId}`, loggedIn = true, quoteResponse, paymentResponse } = {}) {
    const calls = [];
    const listeners = new Map();
    const timers = new Set();
    const actions = new Map();
    const navigation = [];
    const elements = new Map(['activation-status', 'trial-offer', 'trial-price', 'direct-offer', 'direct-price',
        'trial-submit', 'direct-submit', 'payment-status-check'].map(id => [id, {
        hidden: true, textContent: '', disabled: true,
        addEventListener(name, callback) { actions.set(id + name, callback); },
        removeEventListener(name) { actions.delete(id + name); }
    }]));
    const win = {
        AbortController, URL, URLSearchParams, location: { search, assign: value => navigation.push(value) },
        document: { getElementById: id => elements.get(id) },
        addEventListener(name, callback) { listeners.set(name, callback); },
        removeEventListener(name) { listeners.delete(name); },
        setTimeout(callback, delay) {
            const timer = setTimeout(callback, delay);
            timers.add(timer);
            return timer;
        },
        clearTimeout(timer) { timers.delete(timer); clearTimeout(timer); },
        liff: {
            async init(options) { win.initOptions = options; },
            isLoggedIn: () => loggedIn,
            getIDToken: () => 'synthetic-activation-token'
        },
        async fetch(url, options) {
            calls.push({ url, options });
            if (url === '/api/liff/config') {
                return { ok: true, status: 200, json: async () => ({ liffId: 'church-liff', speechMessageLiffId: 'oa-liff' }) };
            }
            return options.method === 'POST' ? paymentResponse(options) : quoteResponse(options);
        }
    };
    return { win, calls, listeners, timers, elements, actions, navigation };
}

/** 回應只含產品已核定的方案欄位。 */
function quote(trial, direct) {
    return { ok: true, status: 200, json: async () => ({ currency: 'TWD', trial, direct }) };
}

test('付款處理中鎖住兩個方案，急點與重送均不會再次提交', async () => {
    const page = createPage({
        quoteResponse: () => quote({ days: 30, requiresCardBinding: true, amount: 1 }, { amount: 499 }),
        paymentResponse: () => ({ ok: true, status: 202, json: async () => ({ status: 'processing' }) })
    });
    await start(page.win);
    const trial = page.actions.get('trial-submitclick');
    const direct = page.actions.get('direct-submitclick');
    const pending = trial();
    await direct();
    await pending;
    await trial();
    const request = page.calls.filter(item => item.options.method === 'POST');
    assert.equal(request.length, 1);
    assert.equal(request[0].url, `/api/onboarding/activate/${applicationId}/payment/trial`);
    assert.equal(request[0].options.headers.Authorization, 'Bearer synthetic-activation-token');
    assert.equal(request[0].options.body, undefined);
    assert.equal(page.elements.get('activation-status').textContent, '付款確認中，請勿重複付款。');
    assert.ok(page.elements.get('trial-submit').disabled);
    assert.ok(page.elements.get('direct-submit').disabled);
    assert.equal(page.navigation.length, 0);
    page.listeners.get('pagehide')();
    assert.equal(page.actions.size, 0);
    assert.equal(page.timers.size, 0);
});

test('重新開啟尚在確認的案件不顯示付款選項，也不送付款請求', async () => {
    const page = createPage({
        quoteResponse: () => ({ ok: true, status: 200, json: async () => ({
            currency: 'TWD', trial: { days: 30, requiresCardBinding: true, amount: 1 },
            direct: { amount: 499 }, paymentStatus: 'processing'
        }) })
    });
    await start(page.win);
    assert.equal(page.elements.get('activation-status').textContent, '付款確認中，請勿重複付款。');
    assert.equal(page.elements.get('trial-offer').hidden, true);
    assert.equal(page.elements.get('direct-offer').hidden, true);
    assert.deepEqual([...page.actions.keys()], ['payment-status-checkclick']);
    assert.equal(page.listeners.size, 1);
    assert.equal(page.timers.size, 0);
    assert.equal(page.calls.length, 2);
    assert.ok(page.calls.every(call => call.options.method !== 'POST'));
    page.listeners.get('pagehide')();
    assert.equal(page.actions.size, 0);
    assert.equal(page.listeners.size, 0);
});

test('確認中的案件可查詢原單，急點不重複查詢且成功後不恢復付款按鈕', async () => {
    let finish;
    const page = createPage({
        quoteResponse: () => ({ ok: true, status: 200, json: async () => ({
            currency: 'TWD', trial: null, direct: null, paymentStatus: 'processing'
        }) }),
        paymentResponse: () => new Promise(resolve => { finish = resolve; })
    });
    await start(page.win);
    const action = page.actions.get('payment-status-checkclick');
    const checking = action();
    await action();
    finish({ ok: true, status: 200, json: async () => ({ status: 'confirmed' }) });
    await checking;
    await action();
    const requests = page.calls.filter(call => call.options.method === 'POST');
    assert.equal(requests.length, 1);
    assert.equal(requests[0].url, `/api/onboarding/activate/${applicationId}/payment-status`);
    assert.equal(requests[0].options.body, undefined);
    assert.equal(page.navigation.length, 0);
    assert.equal(page.elements.get('activation-status').textContent, '付款已確認，系統將接續開通。');
    assert.ok(page.elements.get('payment-status-check').hidden);
    assert.ok(page.elements.get('trial-submit').disabled);
    assert.ok(page.elements.get('direct-submit').disabled);
    page.listeners.get('pagehide')();
    assert.equal(page.actions.size, 0);
    assert.equal(page.timers.size, 0);
});

const terminalMessages = [
    ['declined', '銀行已拒絕本次付款。'],
    ['cancelled', '銀行已確認取消本次付款。']
];

for (const [status, message] of terminalMessages) {
    test(`查原單後顯示 ${status} 終態並關閉付款與查詢`, async () => {
        const page = createPage({
            quoteResponse: () => ({ ok: true, status: 200, json: async () => ({
                currency: 'TWD', trial: null, direct: null, paymentStatus: 'processing'
            }) }),
            paymentResponse: () => ({ ok: true, status: 200, json: async () => ({ status }) })
        });
        await start(page.win);
        const check = page.actions.get('payment-status-checkclick');
        await check();
        await check();

        const requests = page.calls.filter(call => call.options.method === 'POST');
        assert.equal(requests.length, 1);
        assert.equal(requests[0].url, `/api/onboarding/activate/${applicationId}/payment-status`);
        assert.equal(page.elements.get('activation-status').textContent, message);
        assert.ok(page.elements.get('payment-status-check').hidden);
        assert.ok(page.elements.get('trial-submit').disabled);
        assert.ok(page.elements.get('direct-submit').disabled);
        assert.deepEqual(page.navigation, []);
        page.listeners.get('pagehide')?.();
        assert.equal(page.actions.size, 0);
        assert.equal(page.listeners.size, 0);
        assert.equal(page.timers.size, 0);
    });
}

test('付款頁只能由完成中的同源提交回覆導向 HTTPS', async () => {
    for (const url of ['https://sandbox.sinopac.test/card', 'http://sandbox.sinopac.test/card']) {
        const page = createPage({
            quoteResponse: () => quote(null, { amount: 499 }),
            paymentResponse: () => ({ ok: true, status: 200, json: async () => ({ status: 'checkout', checkoutUrl: url }) })
        });
        await start(page.win);
        await page.actions.get('direct-submitclick')();
        assert.deepEqual(page.navigation, url.startsWith('https:') ? [url] : []);
        page.listeners.get('pagehide')();
    }
});

test('已付款等待名額時顯示等待狀態且不提供再次付款', async () => {
    const page = createPage({
        quoteResponse: () => ({ ok: true, status: 200, json: async () => ({
            currency: 'TWD', trial: null, direct: null, paymentStatus: 'waitingForSlot'
        }) })
    });
    await start(page.win);
    assert.equal(page.elements.get('activation-status').textContent, '付款已確認，正在等待教會名額。');
    assert.ok(page.elements.get('trial-offer').hidden);
    assert.ok(page.elements.get('direct-offer').hidden);
    assert.ok(page.calls.every(call => call.options.method !== 'POST'));
    assert.equal(page.actions.size, 0);
    assert.equal(page.listeners.size, 0);
    assert.equal(page.timers.size, 0);
});

test('付款提交後離頁，遲到的銀行付款頁不觸發跳轉', async () => {
    let finishPayment;
    let signal;
    const page = createPage({
        quoteResponse: () => quote(null, { amount: 499 }),
        paymentResponse: options => {
            signal = options.signal;
            return new Promise(resolve => { finishPayment = resolve; });
        }
    });
    await start(page.win);
    const submitting = page.actions.get('direct-submitclick')();
    page.listeners.get('pagehide')();
    finishPayment({ ok: true, status: 200, json: async () => ({
        status: 'checkout', checkoutUrl: 'https://sandbox.sinopac.test/card'
    }) });
    await submitting;
    assert.equal(signal.aborted, true);
    assert.deepEqual(page.navigation, []);
    assert.equal(page.actions.size, 0);
    assert.equal(page.listeners.size, 0);
    assert.equal(page.timers.size, 0);
});

test('正確 LIFF 身分取得伺服器報價，不採用網址的金額與 LIFF ID', async () => {
    const page = createPage({
        search: `?applicationId=${applicationId}&amount=0.01&liffId=wrong`,
        quoteResponse: () => quote({ days: 30, requiresCardBinding: true, amount: 1 }, { amount: 499 })
    });
    await start(page.win);
    assert.deepEqual(page.win.initOptions, { liffId: 'oa-liff' });
    assert.equal(page.calls.length, 2);
    assert.equal(page.calls[1].url, `/api/onboarding/activate/${applicationId}/quote`);
    const { headers, cache, credentials, redirect } = page.calls[1].options;
    assert.deepEqual(headers, { Authorization: 'Bearer synthetic-activation-token' });
    assert.deepEqual({ cache, credentials, redirect }, { cache: 'no-store', credentials: 'omit', redirect: 'error' });
    assert.equal(page.elements.get('trial-offer').hidden, false);
    assert.equal(page.elements.get('direct-offer').hidden, false);
    assert.match(page.elements.get('trial-price').textContent, /30 天.*NT\$1\b/);
    assert.match(page.elements.get('direct-price').textContent, /NT\$499/);
    assert.equal(page.timers.size, 0);
    assert.equal(page.listeners.size, 1);
    page.listeners.get('pagehide')();
    assert.equal(page.elements.get('trial-offer').hidden, true);
    assert.equal(page.elements.get('direct-offer').hidden, true);
    assert.equal(page.elements.get('trial-price').textContent, '');
    assert.equal(page.elements.get('direct-price').textContent, '');
    assert.equal(page.listeners.size, 0);
    assert.equal(page.timers.size, 0);
});

test('免綁卡試用只呈現期間，沒有定價的直接付款保持隱藏', async () => {
    const page = createPage({ quoteResponse: () => quote({ days: 14, requiresCardBinding: false, amount: null }, null) });
    await start(page.win);
    assert.equal(page.elements.get('trial-offer').hidden, false);
    assert.equal(page.elements.get('trial-price').textContent, '14 天，免綁卡');
    assert.equal(page.elements.get('direct-offer').hidden, true);
    page.listeners.get('pagehide')();
});

test('未登入或案件識別歧義時不向報價 API 交付憑據', async () => {
    for (const settings of [{ loggedIn: false }, { search: `?applicationId=${applicationId}&applicationId=${applicationId}` }]) {
        const page = createPage(settings);
        await start(page.win);
        assert.ok(page.calls.every(call => call.url === '/api/liff/config'));
        assert.equal(page.elements.get('trial-offer').hidden, true);
        assert.equal(page.elements.get('direct-offer').hidden, true);
        assert.equal(page.listeners.size, 0);
        assert.equal(page.timers.size, 0);
    }
});

test('案件拒絕時丟棄本文且不發布任何方案', async () => {
    let discarded = false;
    const page = createPage({ quoteResponse: () => ({ ok: false, status: 404,
        body: { async cancel() { discarded = true; } },
        json: async () => assert.fail('不得讀取失敗回應') }) });
    await start(page.win);
    assert.equal(discarded, true);
    assert.equal(page.elements.get('trial-offer').hidden, true);
    assert.equal(page.elements.get('direct-offer').hidden, true);
    assert.equal(page.elements.get('activation-status').textContent, '無法開啟這筆申請的啟用方案。');
});

test('離頁中止報價請求並釋放監聽與計時器', async () => {
    let signal;
    let notifyStarted;
    const started = new Promise(resolve => { notifyStarted = resolve; });
    const page = createPage({ quoteResponse: options => {
        signal = options.signal;
        notifyStarted();
        return new Promise(resolve => signal.addEventListener('abort', () => resolve(quote(null, { amount: 1 })), { once: true }));
    } });
    const running = start(page.win);
    await started;
    page.listeners.get('pagehide')();
    await running;
    assert.equal(signal.aborted, true);
    assert.equal(page.elements.get('direct-offer').hidden, true);
    assert.equal(page.listeners.size, 0);
    assert.equal(page.timers.size, 0);
});
