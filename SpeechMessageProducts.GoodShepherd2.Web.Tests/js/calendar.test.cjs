/*
檔案整體說明
目的與定位：驗證 G3-1 日曆 LIFF 頁用正式事件 ID 和同源受眾資料更新畫面。
主要功能與流程：用合成 DOM 與 router 驗完整內容原子發布、同名異 ID 並存、重複 ID／壞日期拒絕、
教會時區的表示及舊登入回覆取消。關鍵斷言有取消 body、textContent、每次查詢沒有 cookie、頁面關閉後清空。
使用邊界與維護：各案持有獨立 DOM、取消 scope、監聽與回應；沒有網路或 LINE SDK。完成後 pagehide 排空
監聽及請求。測試不連 D365，手機與正式權威需另外驗收。
*/
'use strict';

const assert = require('node:assert/strict');
const test = require('node:test');
const router = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/liff-router.js');
const { startCalendarPage, prepareCalendar } = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/calendar/calendar.js');

const user = 'Uaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa';
const idA = 'a162f2fb-fa58-480e-a45f-51d4eb2d37f7';
const idB = 'a162f2fb-fa58-480e-845f-51d4eb2d37f7';
const date = '2026-12-07';

function source(id, name) {
    return { id, name, type: 100000007, fromUtc: '2026-12-07T01:00:00Z', untilUtc: '2026-12-07T02:00:00+00:00' };
}

/** 固定 fake-DOM 擁有監聽名單，頁面離開後可確認沒有殘留 owner。 */
function element(name, owners) {
    const listeners = new Map();
    owners.push(listeners);
    return {
        name, value: '', textContent: '', hidden: false, disabled: false, children: [],
        append(...items) { this.children.push(...items); },
        replaceChildren(...items) {
            this.children = items.flatMap(item => item.name === 'fragment' ? item.children : [item]);
        },
        addEventListener(event, callback) {
            if (!listeners.has(event)) listeners.set(event, new Set());
            listeners.get(event).add(callback);
        },
        removeEventListener(event, callback) {
            listeners.get(event)?.delete(callback);
            if (listeners.get(event)?.size === 0) listeners.delete(event);
        },
        async dispatch(event, data = { preventDefault() {} }) {
            for (const callback of [...(listeners.get(event) ?? [])]) await callback(data);
        }
    };
}

/** 合成 LIFF 與同源 fetch，沒有跨案例共享狀態或外部請求。 */
function fixture(responses) {
    const owners = [];
    const timers = new Set();
    const pending = new Set();
    const fields = Object.fromEntries(['status', 'login', 'content', 'filter', 'view', 'date', 'submit',
        'result', 'period', 'events'].map(key => [key, element(key, owners)]));
    for (const key of ['login', 'content', 'result']) fields[key].hidden = true;
    const calls = [];
    const win = Object.assign(element('window', owners), {
        document: {
            getElementById: key => fields[key.replace('calendar-', '')],
            createElement: name => element(name, owners),
            createDocumentFragment: () => element('fragment', owners)
        },
        liff: {
            async init() {},
            async login() {},
            getIDToken: () => 'fake-token',
            getDecodedIDToken: () => ({ sub: user })
        },
        AbortController,
        setTimeout(fn, delay) { const timer = setTimeout(fn, delay); timers.add(timer); return timer; },
        clearTimeout(timer) { clearTimeout(timer); timers.delete(timer); },
        async fetch(url, options) {
            calls.push({ url, options });
            assert.equal(options.credentials, 'omit');
            assert.equal(options.cache, 'no-store');
            assert.equal(options.redirect, 'error');
            assert.equal(options.referrerPolicy, 'no-referrer');
            if (url === '/api/liff/config') return response({ status: 200, data: { liffId: 'synthetic' } });
            assert.match(url, /^\/api\/gs2\/calendar\/(week|day|month)\/(today|[0-9]{4}-[0-9]{2}-[0-9]{2})$/);
            const current = responses.shift();
            assert.ok(current);
            if (current.wait) {
                return new Promise(resolve => {
                    const finish = () => resolve(response(current.answer));
                    current.signal = options.signal;
                    pending.add(finish);
                    options.signal.addEventListener('abort', () => {
                        pending.delete(finish);
                        resolve(response({ status: 499 }));
                    }, { once: true });
                    current.release = () => { pending.delete(finish); finish(); };
                });
            }
            return response(current);
        }
    });
    return { owners, timers, fields, calls, pending, win };
}

function response(answer) {
    return {
        status: answer.status, ok: answer.status >= 200 && answer.status < 300,
        async json() { return answer.data; },
        body: { async cancel() {} }
    };
}

function calendar(...items) {
    return { status: 200, data: { selectedDate: date, from: date, until: '2026-12-14',
        ianaTimeZoneId: 'Asia/Taipei', items } };
}

test('正式事件鍵保留同名事件並以教會時區排序顯示', async t => {
    const page = fixture([calendar(source(idA, '主日'), source(idB, '主日'))]);
    t.after(async () => {
        await page.win.dispatch('pagehide');
        assert.equal(page.timers.size, 0);
        assert.ok([...page.owners].every(group => group.size === 0));
        assert.equal(page.fields.events.children.length, 0);
    });
    await startCalendarPage(page.win, router);
    assert.equal(page.fields.events.children.length, 2, page.fields.status.textContent);
    assert.equal(page.fields.events.children[0].children[0].textContent, '主日');
    assert.match(page.fields.events.children[0].children[1].textContent, /09:00/);
    assert.equal(page.fields.status.textContent, '');
    assert.equal(page.calls.find(call => call.url.startsWith('/api/gs2/calendar/')).url, '/api/gs2/calendar/week/today');
});

test('重複正式 ID 或不完整事件會丟棄整頁', () => {
    assert.throws(() => prepareCalendar(router, calendar(source(idA, '合法'), source(idA, '重複')), 'today'));
    assert.throws(() => prepareCalendar(router, calendar(source(idA, '合法'), { ...source(idB, ''), name: '' }), 'today'));
    assert.throws(() => prepareCalendar(router, calendar({ ...source(idA, '壞日期'), fromUtc: '2026-02-30T00:00:00Z' }), 'today'));
    assert.throws(() => prepareCalendar(router, calendar(source(idA, '<script>')), 'today'));
});

test('合法零事件與完整查詢中止可區分', async t => {
    const page = fixture([calendar()]);
    t.after(async () => { await page.win.dispatch('pagehide'); });
    await startCalendarPage(page.win, router);
    assert.equal(page.fields.result.hidden, false, page.fields.status.textContent);
    assert.match(page.fields.status.textContent, /沒有活動/);
});

test('登入身份在請求中改變時不會發布原頁回應', async t => {
    const delayed = { status: 200, data: calendar(source(idA, '不可發布')).data, wait: true };
    const page = fixture([delayed]);
    t.after(async () => { await page.win.dispatch('pagehide'); });
    const operation = startCalendarPage(page.win, router);
    await new Promise(resolve => setImmediate(resolve));
    page.win.liff.getDecodedIDToken = () => ({ sub: 'Ubbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb' });
    await page.win.dispatch('pagehide');
    await operation;
    assert.equal(page.fields.events.children.length, 0);
});
