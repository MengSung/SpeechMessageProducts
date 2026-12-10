/*
檔案整體說明
目的與定位：用合成 DOM、LIFF 及回應測試會友註冊頁的 C-048 送件契約與短效 ProxyRegistration 邀請導引。
主要功能與流程：模擬草稿回應遺失、教會代碼拒絕、預先核發的原邀請票證與頁面關閉。檢查只用一次票證、同意圖重送、
不跨教會傳個資、不回顯錯誤，及頁面關閉確定清除輸入、監聽和計時器。
使用邊界與維護：所有請求由測試擁有的替身回答，沒有連外或真實個資。每案在結束時觸發
pagehide，離線結果不代表實機身分驗證或送審。
*/
'use strict';
const assert = require('node:assert/strict');
const test = require('node:test');
const router = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/liff-router.js');
const { startRegisterPage } = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/register/register.js');

function createPage(t, draftReplies, ticketStatus = 200, locationHash = '') {
    const listeners = new Map();
    const timers = new Set();
    const controls = Object.fromEntries(['register-form', 'register-status', 'register-login',
        'register-code', 'register-code-field', 'register-name', 'register-phone', 'register-submit']
        .map(id => [id, { value: '', hidden: false, required: true }]));
    function bind(target) {
        return Object.assign(target, {
            addEventListener(_name, callback) { listeners.set(target, callback); },
            removeEventListener() { listeners.delete(target); }
        });
    }
    for (const node of Object.values(controls)) bind(node);
    const requests = [];
    const location = { hash: locationHash, pathname: '/liff/register', search: '' };
    const historyCalls = [];
    const history = { replaceState(_state, _title, url) { historyCalls.push(url); location.hash = ''; } };
    const win = bind({
        AbortController,
        setTimeout(fn, ms) { const id = setTimeout(fn, ms); timers.add(id); return id; },
        clearTimeout(id) { clearTimeout(id); timers.delete(id); },
        document: { getElementById: id => controls[id] },
        location,
        history,
        liff: { async init() {}, getIDToken: () => 'synthetic-identity' },
        async fetch(path, init) {
            if (path === '/api/liff/config')
                return new Response(JSON.stringify({ liffId: 'offline' }));
            requests.push({ path, init, data: JSON.parse(init.body),
                codeHidden: controls['register-code-field'].hidden, codeRequired: controls['register-code'].required });
            if (path.endsWith('/ticket'))
                return new Response(JSON.stringify({ ticket: 'synthetic-ticket' }), { status: ticketStatus });
            const status = draftReplies.shift();
            if (typeof status === 'function') return status(init.signal);
            if (status instanceof Error) throw status;
            return new Response(null, { status });
        }
    });
    t.after(() => {
        listeners.get(win)?.();
        assert.equal(listeners.size, 0);
        assert.equal(timers.size, 0);
        for (const id of ['register-code', 'register-name', 'register-phone']) assert.equal(controls[id].value, '');
    });
    return { controls, requests, historyCalls, win,
        submit: () => listeners.get(controls['register-form'])({ preventDefault() {} }) };
}

test('由原 ProxyRegistration 邀請連結開啟時只提交密文票證且立即清除 URL fragment', async t => {
    const page = createPage(t, [202], 200, '#invite=synthetic-invite-ticket');
    await startRegisterPage(page.win, router);
    page.controls['register-name'].value = '合成姓名';
    page.controls['register-phone'].value = '0912345678';

    await page.submit();

    assert.deepEqual(page.historyCalls, ['/liff/register']);
    assert.deepEqual(page.requests.map(item => item.path), ['/api/gs2/register/draft']);
    assert.deepEqual(page.requests[0].data, { name: '合成姓名', phone: '0912345678' });
    assert.equal(page.requests[0].init.headers['X-Registration-Ticket'], 'synthetic-invite-ticket');
    assert.equal(page.requests[0].codeHidden, true);
    assert.equal(page.requests[0].codeRequired, false);
    assert.match(page.controls['register-status'].textContent, /已送出/);
});

test('回覆遺失只以原票證及原表單重試，成功後清除資料', async t => {
    const page = createPage(t, [new Error('合成連線中斷'), 202]);
    await startRegisterPage(page.win, router);
    page.controls['register-code'].value = 'g201';
    page.controls['register-name'].value = '合成姓名';
    page.controls['register-phone'].value = '0912345678';

    await page.submit();
    assert.match(page.controls['register-status'].textContent, /尚未確認/);
    assert.equal(page.controls['register-name'].readOnly, true);
    page.controls['register-name'].value = '被替換的值';
    await page.submit();

    assert.deepEqual(page.requests.map(item => item.path), [
        '/api/gs2/register/ticket', '/api/gs2/register/draft', '/api/gs2/register/draft'
    ]);
    assert.deepEqual(page.requests[0].data, { churchCode: 'g201' });
    assert.deepEqual(page.requests[1].data, { name: '合成姓名', phone: '0912345678' });
    assert.deepEqual(page.requests[2].data, page.requests[1].data);
    for (const item of page.requests) {
        assert.equal(item.init.credentials, 'omit');
        assert.equal(item.init.redirect, 'error');
    }
    for (const item of page.requests.slice(1))
        assert.equal(item.init.headers['X-Registration-Ticket'], 'synthetic-ticket');
    assert.match(page.controls['register-status'].textContent, /已送出/);
    assert.equal(page.controls['register-name'].value, '');
    assert.equal(page.controls['register-form'].hidden, true);
});

test('未通過教會代碼核對只送代碼且允許修正', async t => {
    const page = createPage(t, [], 403);
    await startRegisterPage(page.win, router);
    page.controls['register-code'].value = 'g202';
    page.controls['register-name'].value = '合成姓名';
    page.controls['register-phone'].value = '0912345678';

    await page.submit();

    assert.equal(page.requests.length, 1);
    assert.deepEqual(page.requests[0].data, { churchCode: 'g202' });
    assert.equal(page.controls['register-code'].readOnly, false);
    assert.match(page.controls['register-status'].textContent, /無法使用這個教會代碼/);
});

test('離頁中止在途送件並清除輸入、監聽及計時器', async t => {
    let markStarted;
    const started = new Promise(resolve => { markStarted = resolve; });
    const page = createPage(t, [signal => new Promise((resolve, reject) => {
        signal.addEventListener('abort', () => reject(new Error('合成離頁取消')), { once: true });
        markStarted();
    })]);
    const scope = await startRegisterPage(page.win, router);
    page.controls['register-code'].value = 'g201';
    page.controls['register-name'].value = '合成姓名';
    page.controls['register-phone'].value = '0912345678';
    const request = page.submit();
    await started;

    scope.dispose();
    await request;

    assert.equal(page.requests.length, 2);
    assert.equal(page.requests[1].init.signal.aborted, true);
    assert.equal(page.controls['register-status'].textContent, '');
    assert.equal(page.controls['register-form'].hidden, true);
});
