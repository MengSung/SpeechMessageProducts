/*
檔案整體說明
目的與定位：驗證 G3-3 LIFF 管理端使用自身原班表與原版次查詢、發布和續查。
主要功能與流程：以合成 DOM、LINE SDK 及同源 fetch 模擬正常、重複、跨班表、未確認及舊登入晚到。
驗證只發布完整候選、同名異 ID 保留、張貼原表單及字串版次精確，以及退出後歸零。
使用邊界與維護：每案擁有獨立事件監聽、計時器、待回應閘與令牌。pagehide 排空，取消釋放等待。
無 Storage、cookie、憑證或外部網路，只證明瀏覽器控制器離線行為。
*/
'use strict';

const assert = require('node:assert/strict');
const test = require('node:test');
const router = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/liff-router.js');
const { startServicePage } = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/service/service.js');

const subject = 'Uaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa';
const id = 'a162f2fb-fa58-480e-a45f-51d4eb2d37f7';
const foreign = 'a162f2fb-fa58-480e-845f-51d4eb2d37f7';
const slotA = 'b262f2fb-fa58-480e-845f-51d4eb2d37f7';
const slotB = 'b262f2fb-fa58-480e-a45f-51d4eb2d37f7';
const version = '9223372036854775806';

function element(name, owners) {
    const listeners = new Map();
    owners.push(listeners);
    return {
        name, value: '', textContent: '', hidden: false, disabled: false, checked: false, children: [],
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

function row(rowId, roleName, state = 1) {
    return { id: rowId, roleName, state, rowVersion: '24' };
}

function dashboard(slots, changes) {
    return { status: 200, data: { scheduleId: id, published: false, rowVersion: version, slots, ...changes } };
}

function response(answer) {
    return {
        status: answer.status,
        ok: answer.status >= 200 && answer.status < 300,
        async json() { return answer.data; },
        body: { async cancel() {} }
    };
}

/** 各案獨立控制網路回傳及登入，Node 模擬既有一次請求 owner 的關閉。 */
function fixture(t, answers) {
    const owners = [];
    const timers = new Set();
    const fields = Object.fromEntries(['status', 'login', 'content', 'lookup', 'schedule-id', 'read', 'result',
        'publication', 'rows', 'confirm-form', 'confirm', 'publish', 'retry']
        .map(key => [key, element(key, owners)]));
    for (const key of ['login', 'content', 'result', 'confirm-form', 'retry']) fields[key].hidden = true;
    const calls = [];
    let identity = { token: 'fake-token', sub: subject };
    const win = Object.assign(element('window', owners), {
        document: Object.assign(element('document', owners), {
            visibilityState: 'visible',
            getElementById: key => fields[key.replace('service-', '')],
            createElement: name => element(name, owners),
            createDocumentFragment: () => element('fragment', owners)
        }),
        liff: {
            async init() {},
            async login() {},
            getIDToken: () => identity?.token ?? null,
            getDecodedIDToken: () => identity
        },
        AbortController,
        setTimeout(fn, delay) { const timer = setTimeout(fn, delay); timers.add(timer); return timer; },
        clearTimeout(timer) { clearTimeout(timer); timers.delete(timer); },
        async fetch(url, options) {
            if (url === '/api/liff/config') return response({ status: 200, data: { liffId: 'synthetic' } });
            calls.push({ url, options });
            assert.equal(options.cache, 'no-store');
            assert.equal(options.credentials, 'omit');
            assert.equal(options.referrerPolicy, 'no-referrer');
            assert.equal(options.redirect, 'error');
            assert.equal(options.headers.Authorization, 'Bearer fake-token');
            assert.match(url, /\/schedules\/(publish|[0-9a-f-]{36}\/dashboard)$/);
            const answer = answers.shift();
            assert.ok(answer, url);
            if (answer.wait) {
                return new Promise(resolve => {
                    options.signal.addEventListener('abort', () => resolve(response({ status: 499 })), { once: true });
                    answer.release = () => resolve(response(answer));
                });
            }
            if (answer.throws) throw new Error('synthetic network loss');
            return response(answer);
        }
    });
    t.after(async () => {
        await win.dispatch('pagehide');
        assert.equal(timers.size, 0);
        assert.ok(owners.every(owner => owner.size === 0));
        assert.deepEqual(fields.rows.children, []);
    });
    return {
        calls, fields, win,
        setIdentity(value) { identity = value; },
        async read(key = id) {
            fields['schedule-id'].value = key;
            await fields['schedule-id'].dispatch('input');
            await fields.lookup.dispatch('submit');
        },
        async confirm() {
            fields.confirm.checked = true;
            await fields.confirm.dispatch('change');
            await fields['confirm-form'].dispatch('submit');
        }
    };
}

test('完整正式班表保留同名不同名額並以安全文字顯示', async t => {
    const page = fixture(t, [dashboard([row(slotA, '<b>同名</b>'), row(slotB, '<b>同名</b>', 2)])]);
    await startServicePage(page.win, router);
    assert.equal(page.calls.length, 0);
    await page.read();
    assert.equal(page.fields.result.hidden, false);
    assert.equal(page.fields.rows.children.length, 2);
    assert.equal(page.fields.rows.children[0].children[0].textContent, '<b>同名</b>');
    assert.equal(page.fields.rows.children[1].children[1].textContent, '待回覆');
    assert.equal(page.fields.publish.disabled, true);
});

test('重複正式識別與跨班表資料使完整查詢失效', async t => {
    const page = fixture(t, [
        dashboard([row(slotA, '有效')]),
        dashboard([row(slotA, '重複'), row(slotA.toUpperCase(), '同一正式列')]),
        dashboard([row(slotB, '錯誤班表')], { scheduleId: foreign })
    ]);
    await startServicePage(page.win, router);
    await page.read();
    assert.equal(page.fields.rows.children.length, 1);
    await page.read();
    assert.equal(page.fields.result.hidden, true);
    assert.deepEqual(page.fields.rows.children, []);
    await page.read();
    assert.equal(page.fields.result.hidden, true);
    assert.deepEqual(page.fields.rows.children, []);
    assert.equal(page.fields.publish.disabled, true);
});

test('含私有欄位或超出 Int64 版次的快照無法形成發布表單', async t => {
    const page = fixture(t, [
        dashboard([{ ...row(slotA, '注入資料'), rank: 1 }]),
        dashboard([row(slotB, '待確認')], { rowVersion: '9223372036854775808' })
    ]);
    await startServicePage(page.win, router);
    await page.read();
    assert.equal(page.fields.result.hidden, true);
    await page.read();
    await page.confirm();
    assert.equal(page.fields['confirm-form'].hidden, true);
    assert.equal(page.calls.length, 2);
});

test('班表與名額識別的換行不能改寫同源路由或繞過唯一性', async t => {
    const page = fixture(t, [dashboard([row(slotA, '唯一'), row(slotA + '\n', '相同原名額')])]);
    await startServicePage(page.win, router);
    await page.read(id + '\n');
    assert.equal(page.calls.length, 0);
    await page.read();
    assert.equal(page.fields.result.hidden, true);
    assert.deepEqual(page.fields.rows.children, []);
});

test('待確認及網路遺失只可送原表單，確認後重讀同一班表', async t => {
    const page = fixture(t, [
        dashboard([row(slotA, '服事')]), { status: 202 }, { throws: true }, { status: 204 },
        dashboard([row(slotA, '服事', 2)], { published: true, rowVersion: '9223372036854775807' })
    ]);
    await startServicePage(page.win, router);
    await page.read();
    await page.confirm();
    assert.equal(page.fields.retry.hidden, false);
    assert.equal(page.fields.read.disabled, true);
    await page.read(foreign);
    assert.equal(page.calls.length, 2);
    await page.fields.retry.dispatch('click');
    assert.equal(page.fields.retry.hidden, false);
    await page.fields.retry.dispatch('click');
    const posts = page.calls.filter(call => call.options.method === 'POST');
    assert.equal(posts.length, 3);
    assert.ok(posts.every(call => call.options.body === posts[0].options.body));
    assert.deepEqual(JSON.parse(posts[0].options.body), { scheduleId: id, expectedRowVersion: version });
    assert.equal(page.calls.at(-1).url, '/api/gs2/admin/service/schedules/' + id + '/dashboard');
    assert.equal(page.fields.publication.textContent, '已發布');
    assert.equal(page.fields['schedule-id'].value, id);
    assert.equal(page.fields.retry.hidden, true);
});

test('版本衝突要求重新查詢確認，舊版次無法繼續發布', async t => {
    const page = fixture(t, [dashboard([]), { status: 409 }]);
    await startServicePage(page.win, router);
    await page.read();
    await page.confirm();
    assert.equal(page.fields.retry.hidden, true);
    assert.equal(page.fields.result.hidden, true);
    await page.confirm();
    assert.equal(page.calls.filter(call => call.options.method === 'POST').length, 1);
    assert.match(page.fields.status.textContent, /重新查詢/);
});

test('登入或授權失效清空班表和原未確認作業', async t => {
    const page = fixture(t, [dashboard([]), { status: 202 }, { status: 403 }]);
    await startServicePage(page.win, router);
    await page.read();
    await page.confirm();
    await page.fields.retry.dispatch('click');
    assert.equal(page.fields.content.hidden, true);
    assert.equal(page.fields['schedule-id'].value, '');
    assert.equal(page.fields.retry.hidden, true);
    assert.deepEqual(page.fields.rows.children, []);
    assert.match(page.fields.status.textContent, /無權/);
});

test('舊登入的晚到回覆不可發布；切回頁面會清除已失效身份', async t => {
    const late = { ...dashboard([row(slotA, '不可見')]), wait: true };
    const page = fixture(t, [late]);
    await startServicePage(page.win, router);
    const read = page.read();
    await new Promise(resolve => setImmediate(resolve));
    page.setIdentity(undefined);
    await page.win.dispatch('focus');
    late.release();
    await read;
    assert.deepEqual(page.fields.rows.children, []);
    assert.equal(page.fields.content.hidden, true);
});
