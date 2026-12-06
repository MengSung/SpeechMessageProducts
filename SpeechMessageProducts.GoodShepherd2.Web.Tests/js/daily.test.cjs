/*
檔案整體說明
目的與定位：以真實 LIFF 共用頁面 owner 和 G2-1 控制器驗證代禱及小組代登。
主要功能與流程：模擬權威名單、頁面授權領票、同一登入切換教會、授權拒絕、失去回覆、舊回應晚到及取消，
斷言同名不同主鍵可選、重複或缺主鍵拒絕、同意圖維持原票及全文、不可寫入未授權的成員，
並檢查所有當次傳輸採固定同源端點與安全請求模式。
使用邊界與維護：每案唯一擁有合成 DOM、SDK 資料、網路替身和計時器，不接觸真實使用者、瀏覽器儲存或平台。
測試在結束時觸發 pagehide，用零事件監聽、零計時器、零欄位資料驗證釋放；僅代表離線互動。
*/
'use strict';
const assert = require('node:assert/strict');
const test = require('node:test');
const fs = require('node:fs');
const path = require('node:path');
const router = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/liff-router.js');
const { startDailyPage } = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/daily/daily.js');

const base = '/api/gs2/daily';
const contextHeader = 'X-GS2-Daily-Context';
const contextFor = church => 'synthetic-context-' + church;
const a = 'ba1334c8-10ab-4eb9-96cf-409ccace1902';
const b = 'd58d7d37-47bd-4b73-bdbf-6e4d90d2a924';
const c = 'aff5c260-ecb2-4494-ac1e-a0232aabe310';
const userA = 'Uaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa';
const userB = 'Ubbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb';
const directory = rows => ({ status: 200, data: { members: rows } });
const ticket = { status: 200, data: { operationTicket: 'synthetic-operation' } };

/** 每案以獨立的頁面、合成登入及固定回應序列驗證互動，清理原始 owner 後斷言無殘留。 */
function fixture(t, answers) {
    const monitors = new Set();
    const timers = new Set();
    const calls = [];
    let church = 'A';
    let subject = userA;
    let login = 'synthetic-login';
    function node(tag) {
        const listeners = new Map();
        monitors.add(listeners);
        return {
            tag, children: [], value: '', textContent: '', hidden: false, disabled: false,
            append(...items) { this.children.push(...items); },
            replaceChildren(...items) {
                this.children = items.flatMap(item => item.tag === 'fragment' ? item.children : [item]);
                this.value = '';
            },
            addEventListener(name, fn) {
                if (!listeners.has(name)) listeners.set(name, new Set());
                listeners.get(name).add(fn);
            },
            removeEventListener(name, fn) {
                const callbacks = listeners.get(name);
                callbacks?.delete(fn);
                if (callbacks?.size === 0) listeners.delete(name);
            },
            async dispatch(name, event = { preventDefault() {} }) {
                for (const callback of [...(listeners.get(name) ?? [])]) await callback(event);
            }
        };
    }

    const keys = ['status', 'login', 'operations', 'prayer-form', 'prayer-status', 'prayer-body', 'prayer-submit',
        'prayer-retry', 'proxy-form', 'proxy-contact', 'proxy-sunday', 'proxy-submit', 'proxy-status'];
    const elements = Object.fromEntries(keys.map(key => [key, node(key)]));
    for (const name of ['login', 'operations', 'prayer-retry', 'proxy-form']) elements[name].hidden = true;
    const win = Object.assign(node('window'), {
        AbortController,
        document: { createElement: node, createDocumentFragment: () => node('fragment'),
            getElementById: name => elements[name.replace('daily-', '')] },
        liff: {
            async init() {},
            async login() {},
            getDecodedIDToken: () => subject ? { sub: subject } : null,
            getIDToken: () => login
        },
        setTimeout(fn, duration) { const timer = setTimeout(fn, duration); timers.add(timer); return timer; },
        clearTimeout(timer) { timers.delete(timer); clearTimeout(timer); },
        async fetch(path, options) {
            if (path === '/api/liff/config') return json({ status: 200, data: { liffId: 'synthetic' } });
            assert.match(path, /^\/api\/gs2\/daily\/(?:context|proxy-directory|prayer-ticket|prayer|proxy)$/);
            assert.equal(options.credentials, 'omit');
            assert.equal(options.cache, 'no-store');
            assert.equal(options.redirect, 'error');
            assert.equal(options.referrerPolicy, 'no-referrer');
            assert.equal(options.headers.Authorization, 'Bearer ' + login);
            calls.push({ path, options });
            const endpoint = path.slice(base.length + 1);
            if (endpoint === 'context') {
                assert.equal(options.method, 'GET');
                assert.equal(options.body, undefined);
                assert.equal(options.headers[contextHeader], undefined);
                if (!answers.context) return json({ status: 200, data: { contextTicket: contextFor(church) } });
            } else if (options.headers[contextHeader] !== contextFor(church)) {
                return json({ status: 428 });
            }
            const answer = answers[endpoint]?.shift();
            assert.ok(answer, path);
            if (typeof answer === 'function') return answer(options.signal, options);
            if (answer instanceof Error) throw answer;
            return json(answer);
        }
    });
    t.after(async () => {
        await win.dispatch('pagehide');
        assert.equal(timers.size, 0);
        assert.ok([...monitors].every(events => events.size === 0));
        for (const name of ['prayer-body', 'proxy-sunday', 'proxy-contact']) assert.equal(elements[name].value, '');
        assert.equal(elements['proxy-contact'].children.length, 0);
    });
    return {
        calls, elements, win,
        updateLogin(value, id) { login = value; subject = id; },
        changeChurch(value) { church = value; },
        submitPrayer: () => elements['prayer-form'].dispatch('submit'),
        retryPrayer: () => elements['prayer-retry'].dispatch('click'),
        submitProxy: () => elements['proxy-form'].dispatch('submit')
    };
}

/** 所有成功與錯誤只從合成回應提供，無實際 HTTP 運輸。 */
function json(answer) {
    return {
        status: answer.status,
        ok: answer.status >= 200 && answer.status < 300,
        async json() { return answer.data; },
        body: { async cancel() {} }
    };
}

test('代登名單保留同名不同正式識別，送件只包含名單 Contact 與週日', async t => {
    const page = fixture(t, {
        'proxy-directory': [directory([{ id: a, name: '<同名>' }, { id: b, name: '<同名>' }])],
        proxy: [{ status: 200 }]
    });
    await startDailyPage(page.win, router);
    assert.equal(page.elements['proxy-form'].hidden, false);
    assert.deepEqual(page.elements['proxy-contact'].children.slice(1).map(option => [option.value, option.textContent]),
        [[a, '<同名>'], [b, '<同名>']]);

    page.elements['proxy-contact'].value = c;
    page.elements['proxy-sunday'].value = '2026-12-06';
    await page.submitProxy();
    page.elements['proxy-contact'].value = b;
    page.elements['proxy-sunday'].value = '2026-12-07';
    await page.submitProxy();
    assert.equal(page.calls.filter(request => request.path === base + '/proxy').length, 0);

    page.elements['proxy-sunday'].value = '2026-12-06';
    await page.submitProxy();
    const write = page.calls.find(request => request.path === base + '/proxy');
    assert.deepEqual(JSON.parse(write.options.body), { contactId: b, localSunday: '2026-12-06' });
    assert.match(page.elements['proxy-status'].textContent, /已登記/);
    assert.equal(page.elements['proxy-contact'].value, '');
    assert.equal(page.elements['proxy-sunday'].value, '');
});

test('代登採用 API 允許的有界姓名，超限則隱藏整個表單', async t => {
    for (const length of [200, 201]) {
        await t.test(String(length), async sub => {
            const page = fixture(sub, { 'proxy-directory': [directory([{ id: a, name: '名'.repeat(length) }])] });
            await startDailyPage(page.win, router);
            assert.equal(page.elements['proxy-form'].hidden, length > 200);
            assert.equal(page.elements['proxy-contact'].children.length, length <= 200 ? 2 : 0);
        });
    }
});

test('代登整批拒絕缺 ID 或重複 ID 的目錄', async t => {
    for (const rows of [[{ id: a, name: '甲' }, { name: '乙' }],
        [{ id: a, name: '甲' }, { id: a.toUpperCase(), name: '乙' }]]) {
        await t.test('權威目錄無法驗證', async sub => {
            const page = fixture(sub, { 'proxy-directory': [directory(rows)] });
            await startDailyPage(page.win, router);
            assert.equal(page.elements['proxy-form'].hidden, true);
            assert.equal(page.elements['proxy-contact'].children.length, 0);
            assert.match(page.elements['proxy-status'].textContent, /無法讀取/);
        });
    }
});

test('代登 GET 或 POST 權限與資料來源失敗均不保留名單', async t => {
    for (const code of [403, 503]) {
        await t.test('名單未授權或暫不可用', async sub => {
            const page = fixture(sub, { 'proxy-directory': [{ status: code, data: { message: '不應回顯' } }] });
            await startDailyPage(page.win, router);
            assert.equal(page.elements['proxy-form'].hidden, true);
            assert.equal(page.elements['proxy-contact'].children.length, 0);
            assert.doesNotMatch(page.elements['proxy-status'].textContent, /不應回顯/);
            assert.equal(page.elements.operations.hidden, false);
        });
        await t.test('送件時資格已失效或服務不可用', async sub => {
            const page = fixture(sub, {
                'proxy-directory': [directory([{ id: a, name: '甲' }])],
                proxy: [{ status: code, data: { message: '不應回顯' } }]
            });
            await startDailyPage(page.win, router);
            page.elements['proxy-contact'].value = a;
            page.elements['proxy-sunday'].value = '2026-12-06';
            await page.submitProxy();
            assert.equal(page.elements['proxy-form'].hidden, true);
            assert.equal(page.elements['proxy-contact'].children.length, 0);
            assert.doesNotMatch(page.elements['proxy-status'].textContent, /不應回顯/);
        });
    }
});

test('代禱在 202、503 與失去回覆時保留原票與原正文，200 清除', async t => {
    const page = fixture(t, {
        'proxy-directory': [{ status: 403 }],
        'prayer-ticket': [ticket],
        prayer: [{ status: 202, data: { message: '不應回顯' } }, { status: 503 },
            new Error('合成回覆遺失'), { status: 200 }]
    });
    await startDailyPage(page.win, router);

    page.elements['prayer-body'].value = '  合成代禱正文甲\n保留空白  ';
    await page.submitPrayer();
    assert.equal(page.elements['prayer-retry'].hidden, false);
    assert.equal(page.elements['prayer-body'].readOnly, true);
    assert.match(page.elements['prayer-status'].textContent, /尚未確認/);
    assert.doesNotMatch(page.elements['prayer-status'].textContent, /合成代禱正文甲|不應回顯/);

    page.elements['prayer-body'].value = '不可替換原正文';
    await page.retryPrayer();
    await page.retryPrayer();
    await page.retryPrayer();

    assert.equal(page.calls.filter(request => request.path === base + '/prayer-ticket').length, 1);
    assert.equal(page.calls.find(request => request.path === base + '/prayer-ticket').options.method, 'GET');
    const writes = page.calls.filter(request => request.path === base + '/prayer');
    assert.equal(writes.length, 4);
    for (const write of writes) assert.deepEqual(JSON.parse(write.options.body), {
        operationTicket: 'synthetic-operation', body: '  合成代禱正文甲\n保留空白  '
    });
    assert.equal(page.elements['prayer-body'].value, '');
    assert.equal(page.elements['prayer-retry'].hidden, true);
    assert.match(page.elements['prayer-status'].textContent, /已送出/);
});

test('代禱空白或超限不領票，明確拒絕清除資料也不再領新票', async t => {
    const page = fixture(t, {
        'proxy-directory': [{ status: 403 }],
        'prayer-ticket': [ticket],
        prayer: [{ status: 202 }, { status: 403, data: { message: '不應回顯' } }]
    });
    await startDailyPage(page.win, router);
    page.elements['prayer-body'].value = '  ';
    await page.submitPrayer();
    page.elements['prayer-body'].value = '🙂'.repeat(1001);
    await page.submitPrayer();
    assert.equal(page.calls.filter(request => request.path === base + '/prayer-ticket').length, 0);

    page.elements['prayer-body'].value = '🙂'.repeat(1000);
    await page.submitPrayer();
    await page.retryPrayer();
    assert.equal(page.elements['prayer-body'].value, '');
    assert.equal(page.elements['prayer-retry'].hidden, true);
    assert.doesNotMatch(page.elements['prayer-status'].textContent, /不應回顯|已送出/);
    await page.submitPrayer();
    assert.equal(page.calls.filter(request => request.path === base + '/prayer-ticket').length, 1);
});

test('LIFF 登入切換清除未完成的原案和舊名單，另一身分不接觸正文', async t => {
    const page = fixture(t, {
        'proxy-directory': [directory([{ id: a, name: '甲' }])],
        'prayer-ticket': [ticket],
        prayer: [{ status: 202 }]
    });
    await startDailyPage(page.win, router);
    page.elements['prayer-body'].value = '原代禱';
    await page.submitPrayer();
    page.updateLogin('another-login', userB);
    await page.retryPrayer();

    assert.equal(page.calls.filter(request => request.path === base + '/prayer').length, 1);
    assert.equal(page.elements['prayer-body'].value, '');
    assert.equal(page.elements['proxy-contact'].children.length, 0);
    assert.equal(page.elements.operations.hidden, true);
    assert.match(page.elements.status.textContent, /重新開啟/);
});

test('離頁中止在途寫入，晚到確認仍清理且不發布', async t => {
    let settle;
    let began;
    let activeSignal;
    const started = new Promise(resolve => { began = resolve; });
    const page = fixture(t, {
        'proxy-directory': [directory([{ id: a, name: '甲' }])],
        'prayer-ticket': [ticket],
        prayer: [signal => new Promise(resolve => { activeSignal = signal; settle = resolve; began(); })]
    });
    await startDailyPage(page.win, router);
    page.elements['prayer-body'].value = '準備送出的正文';
    const sending = page.submitPrayer();
    await started;
    await page.win.dispatch('pagehide');
    await sending;
    assert.equal(activeSignal.aborted, true);
    settle(json({ status: 200 }));
    await new Promise(resolve => setImmediate(resolve));

    assert.equal(page.elements['prayer-body'].value, '');
    assert.equal(page.elements['proxy-contact'].children.length, 0);
    assert.equal(page.elements['prayer-status'].textContent, '');
    assert.equal(page.elements.operations.hidden, true);
});

test('登入在名單傳輸中變更而舊請求失敗時清空前頁資料', async t => {
    let fail;
    let began;
    const started = new Promise(resolve => { began = resolve; });
    const page = fixture(t, {
        'proxy-directory': [() => new Promise((_resolve, reject) => { fail = reject; began(); })]
    });
    const opening = startDailyPage(page.win, router);
    await started;
    page.elements['prayer-body'].value = '已登入舊身分的合成內容';
    page.updateLogin('another-login', userB);
    fail(new Error('合成連線中斷'));
    await opening;
    assert.equal(page.elements['prayer-body'].value, '');
    assert.equal(page.elements.operations.hidden, true);
    assert.match(page.elements.status.textContent, /重新開啟/);
});

test('教會 LIFF 路由指向實際表單，載入共用驗證與每日控制器', () => {
    const staticRoot = path.join(__dirname, '../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot');
    const { daily } = require(path.join(staticRoot, 'liff/routes.js'));
    assert.equal(daily, '/liff/daily/index.html');
    const html = fs.readFileSync(path.join(staticRoot, daily), 'utf8');
    assert.match(html, /<script defer src="\/liff\/liff-router\.js"><\/script>/);
    assert.match(html, /<script defer src="\/liff\/daily\/daily\.js"><\/script>/);
    assert.match(html, /id="daily-prayer-body"[^>]*maxlength="2000"/);
    assert.match(html, /<form id="daily-proxy-form"[^>]* hidden>/);
});

test('同一登入換教會後仍只用原頁授權，不核發新代禱票、不送舊草稿', async t => {
    const page = fixture(t, { 'proxy-directory': [directory([{ id: a, name: 'A 組原會友' }])] });
    await startDailyPage(page.win, router);
    assert.deepEqual(page.calls.map(call => call.path), [base + '/context', base + '/proxy-directory']);
    assert.equal(page.elements.operations.hidden, false);
    page.elements['prayer-body'].value = '舊教會的草稿';
    page.elements['proxy-contact'].value = a;
    page.elements['proxy-sunday'].value = '2026-12-06';

    page.changeChurch('B');
    await page.submitPrayer();
    const request = page.calls.at(-1);
    assert.equal(request.path, base + '/prayer-ticket');
    assert.equal(request.options.headers[contextHeader], contextFor('A'));
    assert.equal(request.options.body, undefined);
    await page.submitProxy();
    await page.retryPrayer();
    await page.submitPrayer();

    assert.deepEqual(page.calls.map(call => call.path), [base + '/context', base + '/proxy-directory', base + '/prayer-ticket']);
    assert.equal(page.elements['prayer-body'].value, '');
    assert.equal(page.elements['proxy-contact'].children.length, 0);
    assert.equal(page.elements['proxy-sunday'].value, '');
    assert.equal(page.elements.operations.hidden, true);
    assert.match(page.elements.status.textContent, /重新開啟/);
});

test('先取得有效頁面授權才顯示輸入或讀目錄', async t => {
    let deliver;
    let began;
    const started = new Promise(resolve => { began = resolve; });
    const page = fixture(t, {
        context: [() => new Promise(resolve => { deliver = resolve; began(); })],
        'proxy-directory': [directory([{ id: a, name: '原會友' }])]
    });
    const opening = startDailyPage(page.win, router);
    await Promise.race([started, opening]);
    assert.deepEqual(page.calls.map(request => request.path), [base + '/context']);
    assert.equal(page.elements.operations.hidden, true);
    await page.submitPrayer();
    assert.equal(page.calls.length, 1);

    deliver(json({ status: 200, data: { contextTicket: contextFor('A') } }));
    await opening;
    assert.deepEqual(page.calls.map(request => request.path), [base + '/context', base + '/proxy-directory']);
    assert.equal(page.calls[1].options.headers[contextHeader], contextFor('A'));
    assert.equal(page.elements.operations.hidden, false);
});

test('沒有有效頁面授權時不顯示輸入、不查目錄，也不再領票', async t => {
    for (const context of [
        { status: 428 }, { status: 503 }, { status: 200, data: {} },
        { status: 200, data: { contextTicket: 'a+b' } }, { status: 200, data: { contextTicket: 'x'.repeat(2049) } }
    ]) {
        await t.test('拒絕或無效頁面授權', async sub => {
            const page = fixture(sub, { context: [context] });
            await startDailyPage(page.win, router);
            await page.submitPrayer();
            assert.deepEqual(page.calls.map(request => request.path), [base + '/context']);
            assert.equal(page.elements.operations.hidden, true);
            assert.match(page.elements.status.textContent, /重新開啟/);
        });
    }
});

test('代登逾期回 428 立即排空同頁在途代禱與已持原票', async t => {
    let deliver;
    let began;
    let prayerSignal;
    let canceled = false;
    const inFlight = new Promise(resolve => { began = resolve; });
    const page = fixture(t, {
        'proxy-directory': [directory([{ id: a, name: '原會友' }])],
        'prayer-ticket': [ticket],
        prayer: [{ status: 202 }, signal => new Promise(resolve => {
            prayerSignal = signal;
            deliver = resolve;
            began();
        })],
        proxy: [() => Promise.resolve({
            status: 428,
            body: { cancel() { canceled = true; return Promise.reject(new Error('合成錯誤串流釋放')); } }
        })]
    });
    await startDailyPage(page.win, router);
    assert.equal(page.elements.operations.hidden, false);
    page.elements['prayer-body'].value = '合成待確認代禱';
    await page.submitPrayer();
    const retry = page.retryPrayer();
    await inFlight;

    page.elements['proxy-contact'].value = a;
    page.elements['proxy-sunday'].value = '2026-12-06';
    await page.submitProxy();
    assert.equal(prayerSignal.aborted, true);
    assert.equal(canceled, true);
    await retry;
    deliver(json({ status: 200 }));
    await new Promise(resolve => setImmediate(resolve));

    const paths = page.calls.map(call => call.path);
    assert.equal(paths.filter(path => path === base + '/context').length, 1);
    assert.equal(paths.filter(path => path === base + '/prayer-ticket').length, 1);
    for (const call of page.calls.slice(1)) assert.equal(call.options.headers[contextHeader], contextFor('A'));
    assert.equal(page.elements['prayer-body'].value, '');
    assert.equal(page.elements['prayer-retry'].hidden, true);
    assert.equal(page.elements['proxy-contact'].children.length, 0);
    assert.equal(page.elements.operations.hidden, true);
    assert.equal(page.elements['prayer-status'].textContent, '');
    assert.match(page.elements.status.textContent, /重新開啟/);
});
