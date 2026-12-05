/*
 * 檔案整體說明
 * 目的與定位：離線驗證 C-044 靜態落地頁，記錄宮格及通知的實際共用 LIFF 啟動步驟。
 * 主要功能與流程：製造合成瀏覽器、固定部署設定、SDK 及同源 HTTP，攔截路徑、提示及憑據使用。
 * 使用邊界與維護：每案只持有自己的合成身分，不連線到 LINE、銀行或資料庫。
 * 資源與失敗：注入伺服器回錯案件及查詢中離頁，斷言不探測或跳轉，所有頁面 timer 和 listener 清空。
 * 驗證方式：Node 執行原始產品入口和共用 scope，核對固定 LIFF ID、核身查找、同源導頁及取消。
 */
'use strict';

const assert = require('node:assert/strict');
const test = require('node:test');
const { start } = require('../../SpeechMessageProducts.GoodShepherd2.Web/wwwroot/liff/speechmessage/activate/entry.js');

const applicationId = '51bf8529-9952-4ddb-bf3e-90c2f6bc4421';
const otherId = '998c16d6-6c13-43ff-ac68-9cc8126931a9';

/** 每次啟動都擁有自己的監聽及請求記錄，同一時鐘只對此頁生效。 */
function createPage(search, resolveCase) {
    const status = { textContent: '' };
    const calls = [];
    const navigation = [];
    const listeners = new Map();
    const timers = new Set();
    const win = {
        AbortController, URLSearchParams,
        location: { search, replace: path => navigation.push(path) },
        document: { getElementById: () => status },
        liff: {
            async init(options) { assert.deepEqual(options, { liffId: 'speechmessage-liff' }); },
            isLoggedIn: () => true,
            getIDToken: () => 'synthetic-id'
        },
        addEventListener(name, callback) { listeners.set(name, callback); },
        removeEventListener(name) { listeners.delete(name); },
        setTimeout(callback, duration) {
            const timer = setTimeout(callback, duration);
            timers.add(timer);
            return timer;
        },
        clearTimeout(timer) { timers.delete(timer); clearTimeout(timer); },
        async fetch(path, options) {
            calls.push({ path, options });
            if (path === '/api/liff/config')
                return { ok: true, status: 200, json: async () => ({ speechMessageLiffId: 'speechmessage-liff' }) };
            if (options.method === 'HEAD')
                return { status: 200, headers: { get: () => 'text/html' } };
            return resolveCase(options);
        }
    };
    return { win, status, calls, navigation, listeners, timers };
}

/** 模擬 API 僅給正式案件主鍵，其他資料不會出現在入口。 */
function resolved(id) {
    return { ok: true, status: 200, json: async () => ({ applicationId: id }) };
}

for (const hint of ['', '?applicationId=' + applicationId]) {
    test('3a 入口只向同源 API 提供憑據 ' + (hint ? '通知' : '宮格'), async () => {
        const page = createPage(hint, () => resolved(applicationId));
        await start(page.win);
        assert.equal(page.calls[1].path, '/api/onboarding/activate/entry' + hint);
        assert.equal(page.calls[1].options.headers.Authorization, 'Bearer synthetic-id');
        assert.equal(page.calls[2].options.method, 'HEAD');
        assert.equal(page.calls[2].options.headers, undefined);
        assert.deepEqual(page.navigation, ['/liff/apply/activate.html?applicationId=' + applicationId]);
        assert.equal(page.listeners.size + page.timers.size, 0);
    });
}

test('宮格方案只帶顯示偏好，查找 API 與頁面探測不收此值', async () => {
    const page = createPage('?mode=paid', () => resolved(applicationId));
    await start(page.win);
    assert.equal(page.calls[1].path, '/api/onboarding/activate/entry');
    assert.equal(page.calls[2].path, '/liff/apply/activate.html');
    assert.deepEqual(page.navigation, ['/liff/apply/activate.html?applicationId=' + applicationId + '&mode=paid']);
});

test('核准通知的提示與回應不同時不改為開啟另一案', async () => {
    const page = createPage('?applicationId=' + applicationId, () => resolved(otherId));
    await start(page.win);
    assert.equal(page.calls.length, 2);
    assert.equal(page.navigation.length, 0);
    assert.equal(page.listeners.size + page.timers.size, 0);
});

test('查詢尚未完成時離頁，遲到結果不能導頁', async () => {
    let began, finish;
    const requested = new Promise(resolve => { began = resolve; });
    const page = createPage('', () => new Promise(resolve => { finish = resolve; began(); }));
    const work = start(page.win);
    await requested;
    page.listeners.get('pagehide')();
    finish(resolved(applicationId));
    await work;
    assert.equal(page.calls[1].options.signal.aborted, true);
    assert.equal(page.calls.length, 2);
    assert.equal(page.navigation.length, 0);
    assert.equal(page.listeners.size + page.timers.size, 0);
});
