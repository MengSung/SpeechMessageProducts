/*
 * 檔案整體說明
 * 目的與定位：保護好牧人 2.0 LIFF 路由表及 liff-router.js 對固定 index.html 目標的契約。
 * 主要流程：從同一工作樹載入真實產品 routes.js 與 UMD router，使用合成 LIFF init、state
 * reader 及 route callback 驗證所有固定鍵的對應、初始化順序、目標鍵一致與惡意路徑拒絕。
 * 使用邊界與清理：不建立瀏覽器、HTTP client、外部連線或共享身分；測試輸入皆為合成值，
 * callback 只記錄當案結果。每案 Promise 有界完成；本測試只證明離線路由契約，不代表手機實機。
 * 維護與驗證：以 node --test 執行，缺少任一產品檔必須失敗，不得內嵌替代實作；UTF-8 無 BOM、
 * CRLF 與檔尾 CRLF 由 RepoQuality 守門驗證。
 */
'use strict';

const assert = require('node:assert/strict');
const { existsSync, readFileSync } = require('node:fs');
const path = require('node:path');
const test = require('node:test');
const vm = require('node:vm');

function findWorkspaceRoot() {
    for (let directory = __dirname; ; directory = path.dirname(directory)) {
        if (existsSync(path.join(directory, 'SpeechMessageProducts.sln'))) return directory;
        assert.notEqual(directory, path.dirname(directory), '無法從 LIFF 路由測試找到本工作樹方案。');
    }
}

const workspaceRoot = findWorkspaceRoot();
const routeTablePath = path.join(workspaceRoot, 'SpeechMessageProducts.GoodShepherd2.Web',
    'wwwroot', 'liff', 'routes.js');
const routerPath = path.join(workspaceRoot, 'SpeechMessageProducts.GoodShepherd2.Web',
    'wwwroot', 'liff', 'liff-router.js');
const expectedRoutes = Object.freeze({
    apply: '/liff/apply/index.html',
    pricing: '/liff/pricing/index.html',
    'trial-help': '/liff/trial-help/index.html',
    faq: '/liff/faq/index.html',
    contact: '/liff/contact/index.html',
    courses: '/liff/courses/index.html',
    offering: '/liff/offering/index.html',
    venue: '/liff/venue/index.html',
    leave: '/liff/leave/index.html',
    billing: '/liff/billing/index.html',
    register: '/liff/register/index.html',
    me: '/liff/me/index.html',
    admin: '/liff/admin/index.html',
    bulletin: '/liff/bulletin/index.html',
    daily: '/liff/daily/index.html',
    care: '/liff/care/index.html',
    calendar: '/liff/calendar/index.html',
    service: '/liff/service/index.html',
    import: '/liff/import/index.html',
    weekly: '/liff/weekly/index.html',
    dashboard: '/liff/dashboard/index.html'
});

function loadRoutes() {
    assert.ok(existsSync(routeTablePath), `缺少產品路由表：${routeTablePath}`);
    delete require.cache[require.resolve(routeTablePath)];
    return require(routeTablePath);
}

function loadRouter() {
    assert.ok(existsSync(routerPath), `缺少產品路由器：${routerPath}`);
    delete require.cache[require.resolve(routerPath)];
    return require(routerPath);
}

function routePageHarness(settings = {}) {
    const product = loadRouter();
    const window = new EventTarget();
    const status = { textContent: '' };
    const scripts = [];
    const requests = [];
    const navigations = [];
    const timers = new Set();
    const state = settings.state ?? 'apply';
    let initialized = false;
    let stateReads = 0;
    let resolveInit;
    let rejectInit;
    let resolveProbe;
    let probeStarted = false;
    const init = new Promise((resolve, reject) => { resolveInit = resolve; rejectInit = reject; });

    window.AbortController = AbortController;
    window.URLSearchParams = URLSearchParams;
    window.location = {
        get search() { assert.equal(initialized, true, 'LIFF state cannot be read before SDK init'); stateReads++; return `?liff.state=${state}`; },
        replace(target) { navigations.push(target); }
    };
    window.history = { replaceState() {} };
    window.liff = { init() { return init.then(() => { initialized = true; }); } };
    window.setTimeout = (callback, delay) => {
        const id = setTimeout(() => { timers.delete(id); callback(); }, delay);
        timers.add(id);
        return id;
    };
    window.clearTimeout = id => { timers.delete(id); clearTimeout(id); };
    const scriptHost = {
        appendChild(script) {
            scripts.push(script);
            script.parentNode = scriptHost;
            const source = readFileSync(routeTablePath, 'utf8');
            vm.runInNewContext(source, window, { filename: routeTablePath, timeout: 1000 });
            queueMicrotask(() => script.onload?.());
            return script;
        },
        removeChild(script) {
            scripts.splice(scripts.indexOf(script), 1);
            script.parentNode = null;
        }
    };
    window.document = {
        head: scriptHost,
        createElement(name) {
            assert.equal(name, 'script');
            return {
                async: false,
                src: '',
                onload: null,
                onerror: null,
                remove() { this.parentNode?.removeChild(this); }
            };
        },
        getElementById(name) { assert.equal(name, 'page-status'); return status; }
    };
    window.fetch = (url, options) => {
        requests.push({ url, options });
        if (url === '/api/liff/config') {
            return Promise.resolve({ ok: true, status: 200,
                async json() { return { liffId: 'synthetic-liff-id', isDevelopment: false }; } });
        }
        assert.equal(url, settings.target ?? '/liff/apply/index.html');
        assert.equal(options.method, 'HEAD');
        probeStarted = true;
        if (settings.pendingProbe) {
            options.signal.addEventListener('abort', () => settings.pendingProbe.reject?.(new Error('aborted')), { once: true });
            return new Promise(resolve => { resolveProbe = resolve; });
        }
        return Promise.resolve({
            status: settings.probeStatus ?? 200,
            headers: { get: () => settings.contentType ?? 'text/html; charset=utf-8' },
            body: { async cancel() {} }
        });
    };

    const work = () => product.startRouterPage(window);
    return {
        window, status, scripts, requests, navigations, timers, work,
        resolveInit() { resolveInit(); },
        rejectInit(error) { rejectInit(error); },
        get stateReads() { return stateReads; },
        get probeStarted() { return probeStarted; },
        resolveProbe(response) { resolveProbe(response); }
    };
}

async function flushRouterPage() {
    await new Promise(resolve => setImmediate(resolve));
    await new Promise(resolve => setImmediate(resolve));
}

test('routes_table_hasTheFrozenProductEntries', () => {
    const routes = loadRoutes();
    assert.deepEqual(routes, expectedRoutes);
    assert.equal(Object.isFrozen(routes), true);
    assert.equal(Object.getPrototypeOf(routes), Object.prototype);
});

test('router_routesIndexPagesOnlyWhenTheTargetMatchesItsKey', async () => {
    const routes = loadRoutes();
    const { bootstrapRouter } = loadRouter();
    const calls = [];

    await bootstrapRouter({ init: async () => { calls.push('init'); } }, {
        liffId: 'synthetic-liff-id',
        routes,
        readState() { calls.push('read'); return 'apply'; },
        onRoute(target) { calls.push(target); }
    });

    assert.deepEqual(calls, ['init', 'read', '/liff/apply/index.html']);
});

test('routerPage_loadsFixedRouteScriptAndNavigatesOnlyAfterInitAndHtmlProbe', async t => {
    const h = routePageHarness();
    const work = h.work();
    t.after(async () => { h.window.dispatchEvent(new Event('pagehide')); h.resolveInit(); await work; });
    await flushRouterPage();

    assert.equal(h.stateReads, 0);
    assert.deepEqual(h.requests.map(request => request.url), ['/api/liff/config']);
    assert.equal(h.scripts.length, 0, 'loaded route script is removed from the page');
    h.resolveInit();
    await work;

    const probe = h.requests.find(request => request.url === '/liff/apply/index.html');
    assert.ok(probe);
    assert.equal(probe.options.credentials, 'omit');
    assert.equal(probe.options.cache, 'no-store');
    assert.equal(probe.options.redirect, 'error');
    assert.equal(probe.options.referrerPolicy, 'no-referrer');
    assert.deepEqual(h.navigations, ['/liff/apply/index.html']);
    assert.equal(h.stateReads, 1);
    assert.equal(h.timers.size, 0);
});

test('routerPage_missingHtmlShowsFixedNotOpenWithoutNavigation', async t => {
    const h = routePageHarness({ probeStatus: 404 });
    const work = h.work();
    t.after(async () => { h.window.dispatchEvent(new Event('pagehide')); h.resolveInit(); await work; });
    await flushRouterPage();
    h.resolveInit();
    await work;

    assert.equal(h.status.textContent, '尚未開放');
    assert.deepEqual(h.navigations, []);
    assert.equal(h.timers.size, 0);
});

test('routerPage_pagehideCancelsPendingHtmlProbeAndPreventsLateNavigation', async t => {
    const probeState = {};
    const h = routePageHarness({ pendingProbe: probeState });
    const work = h.work();
    t.after(async () => { h.window.dispatchEvent(new Event('pagehide')); h.resolveInit(); h.resolveProbe?.({
        status: 200, headers: { get: () => 'text/html' }, body: { async cancel() {} }
    }); await work; });
    await flushRouterPage();
    h.resolveInit();
    await flushRouterPage();
    assert.equal(h.probeStarted, true);
    h.window.dispatchEvent(new Event('pagehide'));
    await work;
    h.resolveProbe({ status: 200, headers: { get: () => 'text/html' }, body: { async cancel() {} } });
    await flushRouterPage();

    assert.deepEqual(h.navigations, []);
    assert.equal(h.timers.size, 0);
});

for (const [state, target] of [
    ['apply', '/liff/courses/index.html'],
    ['apply', '/liff/apply/../admin/index.html'],
    ['apply', '/liff/apply/index.html?next=admin'],
    ['apply', 'https://attacker.invalid/liff/apply/index.html'],
    ['apply', '//attacker.invalid/liff/apply/index.html'],
    ['__proto__', '/liff/__proto__/index.html']
]) {
    test(`router_rejectsUntrustedIndexTarget ${JSON.stringify([state, target])}`, async () => {
        const { bootstrapRouter } = loadRouter();
        const dispatched = [];
        await assert.rejects(() => bootstrapRouter({ init: async () => {} }, {
            liffId: 'synthetic-liff-id',
            routes: { [state]: target },
            readState: () => state,
            onRoute: value => dispatched.push(value)
        }));
        assert.deepEqual(dispatched, []);
    });
}

test('原註冊卡只將唯一正式審核案提示帶到管理中心', async () => {
    const id = '10000000-0000-4000-8000-000000000001';
    const page = routePageHarness({ state: encodeURIComponent('/admin?review=' + id), target: '/liff/admin/index.html' });
    const work = page.work();
    assert.equal(page.stateReads, 0);
    page.resolveInit();
    await work;
    assert.deepEqual(page.navigations, ['/liff/admin/index.html?review=' + id]);
    assert.deepEqual(page.requests.map(x => x.url), ['/api/liff/config', '/liff/admin/index.html']);
    assert.equal(page.timers.size, 0);
});

test('原註冊卡路由拒絕額外欄位與重複正式審核識別', async () => {
    const id = '10000000-0000-4000-8000-000000000001';
    for (const suffix of ['&tenant=other', '&review=' + id, '&token=synthetic']) {
        const page = routePageHarness({ state: encodeURIComponent('/admin?review=' + id + suffix) });
        const work = page.work();
        page.resolveInit();
        await work;
        assert.deepEqual(page.navigations, []);
        assert.equal(page.requests.length, 1);
    }
});
