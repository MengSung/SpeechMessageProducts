/*
檔案整體說明
目的與定位：以合成 LIFF、DOM 與同源回覆測試 G2-3 權威指派任務及結果送出。
主要功能與流程：注入不合法清單、精度超過 JavaScript 整數的版次、傳輸遺失、未知回覆、
版本衝突、權限撤銷、登入切換與同一登入換教會，核對原頁票、正式識別與固定欄位，原決定只依同一契約續查，
畫面只顯示安全狀態，舊資料與未經授權的資料不會傳出或留在畫面。
使用邊界與維護：每案獨立擁有合成身分、路由回覆、DOM、監聽與計時器，無外部連線。
觸發 pagehide 後，測試用零活動計時器、零事件監聽及零任務操控項確認排空。
*/
'use strict';

const assert = require('node:assert/strict');
const test = require('node:test');
const fs = require('node:fs');
const path = require('node:path');
const router = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/liff-router.js');
const { startCarePage } = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/care/care.js');

const base = '/api/gs2/care';
const a = 'a162f2fb-fa58-480e-a45f-51d4eb2d37f7';
const b = 'a162f2fb-fa58-480e-845f-51d4eb2d37f7';
const userA = 'Uaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa';
const userB = 'Ubbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb';
const largeVersion = '9007199254740993';
const task = (id = a, version = largeVersion) => ({
    id, status: 100000000, dueAtUtc: '2026-12-06T16:05:00.1234567+00:00', version
});
const originalPage = 'synthetic-original-page-ticket';
const list = (...tasks) => ({ status: 200, data: { tasks } });

/** 合成回覆將未消費的 body、JWT 借用及待處理請求留給個別測試觀察。 */
function fixture(t, reads, writes = [], { loggedIn = true, pageTicket = originalPage } = {}) {
    const monitors = new Set();
    const timers = new Set();
    const calls = [];
    let subject = loggedIn ? userA : null;
    let token = loggedIn ? 'synthetic-token' : null;
    let loggedInClicks = 0;

    function element(tag) {
        const listeners = new Map();
        monitors.add(listeners);
        return {
            tag, children: [], value: '', textContent: '', checked: false, disabled: false, hidden: false,
            append(...items) { this.children.push(...items); },
            replaceChildren(...items) {
                this.children = items.flatMap(item => item.tag === 'fragment' ? item.children : [item]);
                this.value = '';
            },
            addEventListener(name, callback) {
                if (!listeners.has(name)) listeners.set(name, new Set());
                listeners.get(name).add(callback);
            },
            removeEventListener(name, callback) {
                const callbacks = listeners.get(name);
                callbacks?.delete(callback);
                if (callbacks?.size === 0) listeners.delete(name);
            },
            async dispatch(name, event = { preventDefault() {} }) {
                for (const callback of [...(listeners.get(name) ?? [])]) await callback(event);
            }
        };
    }

    const names = ['status', 'login', 'content', 'tasks', 'form', 'details', 'code', 'close', 'submit', 'retry', 'reload'];
    const field = Object.fromEntries(names.map(name => [name, element(name)]));
    for (const name of ['login', 'content', 'form', 'retry']) field[name].hidden = true;

    const win = Object.assign(element('window'), {
        document: {
            getElementById: id => field[id.replace('care-', '')],
            createElement: element,
            createDocumentFragment: () => element('fragment')
        },
        liff: {
            async init() {},
            async login() { loggedInClicks++; },
            getIDToken: () => token,
            getDecodedIDToken: () => subject && ({ sub: subject })
        },
        AbortController,
        setTimeout(fn, duration) { const value = setTimeout(fn, duration); timers.add(value); return value; },
        clearTimeout(value) { clearTimeout(value); timers.delete(value); },
        async fetch(url, options) {
            if (url === '/api/liff/config') return response({ status: 200, data: { liffId: 'synthetic' } });
            const isGet = options.method === 'GET';
            const isOpening = url === base + '/page';
            if (isGet) assert.equal(url, calls.length === 0 ? base + '/page' : base);
            else assert.match(url, /^\/api\/gs2\/care\/[0-9a-f-]{36}\/result$/);
            assert.equal(options.headers['X-GS2-Care-Page'], isOpening ? undefined : pageTicket);
            assert.equal(options.credentials, 'omit');
            assert.equal(options.cache, 'no-store');
            assert.equal(options.redirect, 'error');
            assert.equal(options.referrerPolicy, 'no-referrer');
            assert.equal(options.headers.Authorization, 'Bearer ' + token);
            calls.push({ url, options });
            const next = (isGet ? reads : writes).shift();
            assert.ok(next, url);
            if (typeof next === 'function') return next(options.signal);
            if (next instanceof Error) throw next;
            const answer = isOpening && next.status === 200
                ? { ...next, data: { pageTicket, ...next.data } }
                : next;
            return response(answer);
        }
    });

    t.after(async () => {
        await win.dispatch('pagehide');
        assert.equal(timers.size, 0);
        assert.ok([...monitors].every(listeners => listeners.size === 0));
        assert.equal(field.tasks.children.length, 0);
        assert.equal(field.tasks.value, '');
        assert.equal(field.code.value, '');
        assert.equal(field.close.checked, false);
        assert.equal(field.details.textContent, '');
    });

    return {
        calls, field, win,
        get loggedInClicks() { return loggedInClicks; },
        changeIdentity(value, id) { token = value; subject = id; },
        async choose(id, code = '100000001', close = false) {
            field.tasks.value = id;
            await field.tasks.dispatch('change');
            field.code.value = code;
            field.close.checked = close;
        },
        submit: () => field.form.dispatch('submit'),
        retry: () => field.retry.dispatch('click'),
        reload: () => field.reload.dispatch('click')
    };
}

/** 固定 HTTP 替身不讀取實際資料；錯誤本體若誤解析可由傳入讀取 hook 使測試失敗。 */
function response(answer) {
    return {
        status: answer.status,
        ok: answer.status >= 200 && answer.status < 300,
        async json() { return answer.read ? answer.read() : answer.data; },
        body: { async cancel() { return answer.cancel?.(); } }
    };
}

test('只以正式任務 ID、原字串版次及核定結果碼送出', async t => {
    const page = fixture(t, [list(task(a), task(b, '9223372036854775807')), list()], [{ status: 200 }]);
    await startCarePage(page.win, router);
    assert.equal(page.field.content.hidden, false);
    assert.deepEqual(page.field.tasks.children.slice(1).map(option => option.value), [a, b]);
    await page.choose(b, '100000003', true);
    assert.match(page.field.details.textContent, /2026.*12.*0?7|2026.*12.*7/);
    assert.match(page.field.details.textContent, /00:05/);
    await page.submit();

    const writes = page.calls.filter(request => request.options.method === 'POST');
    assert.equal(writes.length, 1);
    assert.equal(writes[0].url, base + '/' + b + '/result');
    assert.deepEqual(JSON.parse(writes[0].options.body), {
        version: '9223372036854775807', code: 100000003, close: true
    });
    assert.match(page.field.status.textContent, /已記錄/);
    assert.equal(page.field.tasks.children.length, 0);
});

test('名單拒絕重複、缺正式 ID、異常版次與已結案狀態，不發布部分資料', async t => {
    for (const tasks of [
        [task(a), task(a.toUpperCase())],
        [task(a), { ...task(b), id: '' }],
        [task(a), { ...task(b), version: 123 }],
        [task(a), { ...task(b), version: '9223372036854775808' }],
        [task(a), { ...task(b), status: 100000002 }],
        [task(a), { ...task(b), dueAtUtc: '2026-02-30T01:00:00+00:00' }],
        Array.from({ length: 201 }, () => task(a))
    ]) {
        await t.test('不完整內容不會顯示', async sub => {
            const page = fixture(sub, [list(...tasks)]);
            await startCarePage(page.win, router);
            assert.equal(page.field.tasks.children.length, 0);
            assert.equal(page.field.form.hidden, true);
            assert.match(page.field.status.textContent, /無法讀取/);
        });
    }
});

test('未知結果與傳輸遺失只可依同一份原決定查回', async t => {
    const rejectsBody = () => assert.fail('錯誤回覆不可解析');
    const page = fixture(t, [list(task(a), task(b)), list(task(b))], [
        { status: 202, read: rejectsBody }, { status: 503, read: rejectsBody },
        new Error('合成連線中斷'), { status: 200 }
    ]);
    await startCarePage(page.win, router);
    await page.choose(a, '100000004', true);
    await page.submit();
    assert.equal(page.field.retry.hidden, false);
    assert.match(page.field.status.textContent, /尚未確認/);
    await page.choose(b, '100000000');
    await page.submit();
    await page.reload();
    assert.equal(page.calls.length, 2);
    await page.retry();
    await page.retry();
    await page.retry();

    const writes = page.calls.filter(request => request.options.method === 'POST');
    assert.equal(writes.length, 4);
    assert.ok(writes.every(write => write.url === base + '/' + a + '/result'));
    for (const write of writes) assert.deepEqual(JSON.parse(write.options.body), {
        version: largeVersion, code: 100000004, close: true
    });
    assert.equal(page.field.retry.hidden, true);
    assert.match(page.field.status.textContent, /已記錄/);
});

test('409 清除舊決定，手動重讀後須重新選擇才能使用新版次', async t => {
    const page = fixture(t, [list(task()), list(task(a, '456')), list()], [{ status: 409 }, { status: 200 }]);
    await startCarePage(page.win, router);
    await page.choose(a);
    await page.submit();
    assert.equal(page.field.retry.hidden, true);
    assert.equal(page.field.tasks.children.length, 0);
    assert.match(page.field.status.textContent, /重新讀取/);
    await page.submit();
    assert.equal(page.calls.length, 2);
    await page.reload();
    assert.equal(page.field.tasks.value, '');
    await page.submit();
    assert.equal(page.calls.length, 3);
    await page.choose(a);
    await page.submit();
    assert.equal(JSON.parse(page.calls[3].options.body).version, '456');
});

test('未在權威清單中的任務和自由輸入的結果碼都不會送出', async t => {
    const page = fixture(t, [list(task(a))]);
    await startCarePage(page.win, router);
    await page.choose(b);
    await page.submit();
    await page.choose(a, '自由診斷');
    await page.submit();
    await page.choose(a, '1e8');
    await page.submit();
    assert.equal(page.calls.length, 1);
});

test('撤銷指派清除任務及本次決定，目錄服務未就緒不提供寫入', async t => {
    for (const code of [403, 503]) {
        await t.test('清單空白且不會呈現錯誤本文', async sub => {
            const page = fixture(sub, [{ status: code, data: { message: '不應回顯' } }]);
            await startCarePage(page.win, router);
            assert.equal(page.field.tasks.children.length, 0);
            assert.equal(page.field.form.hidden, true);
            assert.doesNotMatch(page.field.status.textContent, /不應回顯/);
        });
    }
    const page = fixture(t, [list(task(a), task(b))], [{ status: 403 }]);
    await startCarePage(page.win, router);
    await page.choose(a, '100000003');
    await page.submit();
    assert.equal(page.field.content.hidden, true);
    assert.equal(page.field.tasks.children.length, 0);
    assert.equal(page.field.code.value, '');
    assert.match(page.field.status.textContent, /無權/);
});

test('未登入只使用同頁登入入口，換登入時不向其他主體送出原決定', async t => {
    await t.test('未登入沒有權威呼叫', async sub => {
        const page = fixture(sub, [], [], { loggedIn: false });
        await startCarePage(page.win, router);
        assert.equal(page.field.login.hidden, false);
        await page.field.login.dispatch('click');
        assert.equal(page.loggedInClicks, 1);
        assert.equal(page.calls.length, 0);
    });

    const page = fixture(t, [list(task())], [{ status: 503 }]);
    await startCarePage(page.win, router);
    await page.choose(a);
    await page.submit();
    page.changeIdentity('another-login', userB);
    await page.retry();
    assert.equal(page.calls.length, 2);
    assert.equal(page.field.content.hidden, true);
    assert.equal(page.field.tasks.children.length, 0);
    assert.match(page.field.status.textContent, /重新開啟/);
});

test('同一登入換教會後，重讀或續查的 428 清空原任務和未確認決定', async t => {
    const rejectBody = () => assert.fail('失配回覆不可讀取');
    await t.test('原頁重讀失配', async sub => {
        const page = fixture(sub, [list(task(a)), { status: 428, read: rejectBody }]);
        await startCarePage(page.win, router);
        await page.choose(a, '100000003', true);
        await page.reload();
        assert.equal(page.field.content.hidden, true);
        assert.equal(page.field.tasks.children.length, 0);
        assert.equal(page.field.code.value, '');
        assert.equal(page.field.close.checked, false);
        assert.equal(page.field.details.textContent, '');
        assert.match(page.field.status.textContent, /重新開啟/);
        await page.reload();
        assert.equal(page.calls.length, 2);
    });
    await t.test('未知結果續查失配', async sub => {
        let cancellationCalls = 0;
        const page = fixture(sub, [list(task(a))], [
            { status: 503 },
            { status: 428, read: rejectBody, cancel() { cancellationCalls++; } }
        ]);
        await startCarePage(page.win, router);
        await page.choose(a, '100000003', true);
        await page.submit();
        assert.equal(page.field.retry.hidden, false);
        await page.retry();
        assert.equal(page.field.retry.hidden, true);
        assert.equal(page.field.content.hidden, true);
        assert.equal(page.field.tasks.children.length, 0);
        assert.equal(page.field.code.value, '');
        assert.equal(page.field.close.checked, false);
        assert.equal(page.field.details.textContent, '');
        assert.match(page.field.status.textContent, /重新開啟/);
        assert.equal(page.calls[1].options.body, page.calls[2].options.body);
        assert.equal(cancellationCalls, 0);
        assert.equal(page.calls[2].options.signal.aborted, true);
        await page.submit();
        await page.retry();
        await page.reload();
        assert.equal(page.calls.length, 3);
    });
});

test('初次清單缺少有效頁票時不發布任何任務', async t => {
    const page = fixture(t, [{ status: 200, data: { tasks: [task(a)], pageTicket: '' } }]);
    await startCarePage(page.win, router);
    assert.equal(page.field.tasks.children.length, 0);
    assert.equal(page.field.form.hidden, true);
    assert.match(page.field.status.textContent, /無法讀取/);
});

test('離頁取消尚未確認的送出，晚到成功只排空而不重讀或恢復頁面', async t => {
    let finish;
    let markStarted;
    let activeSignal;
    const started = new Promise(resolve => { markStarted = resolve; });
    const page = fixture(t, [list(task())], [signal => new Promise(resolve => {
        activeSignal = signal;
        finish = resolve;
        markStarted();
    })]);
    await startCarePage(page.win, router);
    await page.choose(a);
    const submission = page.submit();
    await started;
    await page.win.dispatch('pagehide');
    await submission;
    assert.equal(activeSignal.aborted, true);
    finish(response({ status: 200 }));
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(page.calls.length, 2);
    assert.equal(page.field.status.textContent, '');
    assert.equal(page.field.tasks.children.length, 0);
});

test('並行的兩頁分別使用已指派任務，重複點擊只產生一筆當頁送出', async t => {
    let complete;
    let markStarted;
    const started = new Promise(resolve => { markStarted = resolve; });
    const first = fixture(t, [list(task(a)), list()], [() => new Promise(resolve => {
        complete = resolve;
        markStarted();
    })]);
    const second = fixture(t, [list(task(b, '88')), list()], [{ status: 200 }],
        { pageTicket: 'another-page-ticket' });
    second.changeIdentity('other-synthetic-login', userB);
    await Promise.all([startCarePage(first.win, router), startCarePage(second.win, router)]);
    await first.choose(a, '100000000');
    await second.choose(b, '100000002', true);
    const original = first.submit();
    await started;
    await Promise.all([first.submit(), first.retry(), second.submit()]);
    complete(response({ status: 200 }));
    await original;

    for (const [page, id, version] of [[first, a, largeVersion], [second, b, '88']]) {
        const writes = page.calls.filter(request => request.options.method === 'POST');
        assert.equal(writes.length, 1);
        assert.equal(writes[0].url, base + '/' + id + '/result');
        assert.equal(JSON.parse(writes[0].options.body).version, version);
    }
});

test('care 路由以既有共用驗證開啟 LIFF，表單沒有診斷文字欄', () => {
    const staticRoot = path.join(__dirname, '../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot');
    const { care } = require(path.join(staticRoot, 'liff/routes.js'));
    assert.equal(care, '/liff/care/index.html');
    const html = fs.readFileSync(path.join(staticRoot, care), 'utf8');
    assert.match(html, /<script defer src="\/liff\/liff-router\.js"><\/script>/);
    assert.match(html, /<script defer src="\/liff\/care\/care\.js"><\/script>/);
    assert.doesNotMatch(html, /<textarea|type="text"/i);
});
