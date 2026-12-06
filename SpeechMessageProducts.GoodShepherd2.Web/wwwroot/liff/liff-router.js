/*
 * 檔案整體說明
 * 目的與定位：本檔提供 GoodShepherd2 共通層 F6 的 LIFF 純路由及首頁入口，
 * UMD 匯出供 node:test 直接驗證，瀏覽器只在 router 頁面自動啟動。
 * 主要功能與流程：教會首頁以固定同源 config 取得教會 LIFF ID 並載入 routes.js；
 * 固定 /liff/speechmessage/ 頁依靜態頁標記選 SpeechMessage LIFF ID，只使用五個 A0 路由。兩者等待 SDK
 * init 成功，才讀 liff.state；精確鍵只可導向自身 index.html。正式導頁前以同源無憑證 HEAD
 * 探測確認目標是 HTML，缺頁顯示固定「尚未開放」。註冊審核原卡只可攜帶唯一正式識別至管理中心。內建 whoami 不可覆寫，F12 enroll 仍只在
 * Development 的明確白名單啟用；邀請頁的既有 token／短碼流程不變。
 * 信任與隔離邊界：設定與 state 都不是授權，沒有 ID 顯示尚未設定，不產生替代值。
 * 共用 helper 不保存每頁身分；F12 只在初始化後的單次操作讀取邀請及 ID Token，
 * 立即以固定本機路徑清除網址，短碼只活於單次表單提交，離頁亦清空欄位；沒有 storage、cookie 或使用者快取。
 * JavaScript 字串實體回收由引擎管理，不宣稱安全覆寫；GET 與 POST 均禁止 cookie、
 * 快取、轉址與 referrer。伺服器才負責邀請、租戶及角色授權，頁面不推斷權限。
 * 資源與失敗：每次頁面啟動唯一 scope 擁有 AbortController、動態 script、fetch、離頁
 * listener 及最多一個十秒 timer。操作完成移除 callback／script、清 timer／abort listener；
 * pagehide 取消探測並執行清理。SDK init 沒有取消 API，只停止等待並禁止後續讀取或導頁。
 * 404 顯示固定「尚未開放」，其他失敗不顯示例外、網址、回應本文或設定內容。
 * 維護與驗證：node --test 執行產品 js 契約測試；必須檢查 init 前零參數讀寫、
 * 白名單拒絕、離頁排空及 UTF-8 無 BOM、CRLF、末尾 CRLF。離線測試不代表手機驗收。
 */
(function (root, factory) {
    'use strict';
    if (typeof module === 'object' && module.exports) {
        module.exports = factory();
    } else {
        root.LiffRouter = factory();
        if (root.document && root.document.body.dataset.liffPage === 'router') {
            void root.LiffRouter.startRouterPage(root);
        } else if (root.document && root.document.body.dataset.liffPage === 'enroll') {
            void root.LiffRouter.startEnrollmentPage(root);
        }
    }
}(typeof globalThis !== 'undefined' ? globalThis : this, function () {
    'use strict';
    const WHOAMI = '/liff/whoami.html';
    const ENROLL = '/liff/enroll.html';
    const ROUTE_TABLE_SCRIPT = '/liff/routes.js';
    const ROUTE_REGISTER = '__goodShepherd2RegisterRoutes';
    const OWN = Object.prototype.hasOwnProperty;
    const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
    const SPEECHMESSAGE_ROUTES = Object.freeze({
        apply: '/liff/speechmessage/apply/',
        pricing: '/liff/speechmessage/pricing/',
        'trial-help': '/liff/speechmessage/trial-help/',
        faq: '/liff/speechmessage/faq/',
        contact: '/liff/speechmessage/contact/'
    });

    /** GUID 僅驗證本機輸入格式，不能代表 actor、教會選擇或授權。空 GUID 無效。 */
    function isGuid(value) {
        return typeof value === 'string' && GUID.test(value) &&
            value !== '00000000-0000-0000-0000-000000000000';
    }

    /**
     * 等待唯一必要 SDK 成員 init 成功後才呼叫 readState；不讀任何瀏覽器全域。
     * state 不解碼、不裁切、不補正，目標必須是已登錄的單層本機 HTML 路徑。
     * callback 及 SDK 的失敗原樣拒絕，呼叫端不得以預設路由掩蓋 init 失敗。
     */
    async function bootstrapRouter(liff, {
        liffId, readState, routes = {}, prepareRoute, onRoute, allowWhoami = true,
        allowSpeechMessageOaRoutes = false, onInvalidRoute
    }) {
        if (typeof liffId !== 'string' || !liffId.trim() || liffId !== liffId.trim() ||
            liffId.length > 128 || typeof readState !== 'function' || typeof onRoute !== 'function' ||
            typeof allowWhoami !== 'boolean' || typeof allowSpeechMessageOaRoutes !== 'boolean' ||
            (onInvalidRoute !== undefined && typeof onInvalidRoute !== 'function')) {
            throw new Error('Invalid router configuration');
        }
        await liff.init({ liffId });
        const state = readState();
        const key = state === null || state === undefined ? 'whoami' : state;
        if (typeof key !== 'string' || !/^[a-z][a-z0-9-]{0,31}$/.test(key) ||
            key === 'constructor' || key === 'prototype') {
            if (onInvalidRoute) { await onInvalidRoute(); return; }
            throw new Error('Unknown route');
        }
        if (prepareRoute !== undefined) {
            if (typeof prepareRoute !== 'function') throw new Error('Invalid route preparation');
            await prepareRoute(key);
        }
        let target;
        if (key === 'whoami' && allowWhoami) {
            if (OWN.call(routes, key) && routes[key] !== WHOAMI) throw new Error('Invalid route');
            target = WHOAMI;
        } else if (OWN.call(routes, key)) {
            if (key === 'enroll') {
                if (routes[key] !== ENROLL) throw new Error('Invalid route');
                target = ENROLL;
            } else {
                const churchTarget = `/liff/${key}/index.html`;
                const speechMessageOaTarget = allowSpeechMessageOaRoutes && routes[key] === SPEECHMESSAGE_ROUTES[key];
                if (routes[key] !== churchTarget && !speechMessageOaTarget)
                    throw new Error('Invalid route');
                target = routes[key];
            }
        }
        if (typeof target !== 'string' ||
            !(target === WHOAMI || target === ENROLL || /^\/liff\/[a-z][a-z0-9-]{0,31}\/index\.html$/.test(target) ||
                (allowSpeechMessageOaRoutes && Object.values(SPEECHMESSAGE_ROUTES).includes(target)))) {
            if (onInvalidRoute) { await onInvalidRoute(); return; }
            throw new Error('Invalid route');
        }
        await onRoute(target);
    }

    /**
     * 驗證同源 routes.js 的不可變純值表；瀏覽器全域只暫存一個 callback，script 完成、失敗、
     * 逾時或離頁時均移除節點與 callback。此表不是授權資料，目標仍由鍵導出而不信任表內任意 URL。
     */
    function loadRouteTable(win, scope) {
        scope.assertActive();
        if (!win.document || !win.document.head || typeof win.document.createElement !== 'function' ||
            OWN.call(win, ROUTE_REGISTER)) throw new Error('Route table unavailable');

        return scope.waitFor(new Promise((resolve, reject) => {
            const script = win.document.createElement('script');
            let settled = false;
            let candidate;
            const cleanup = () => {
                script.onload = null;
                script.onerror = null;
                if (typeof script.remove === 'function') script.remove();
                else if (script.parentNode) script.parentNode.removeChild(script);
                delete win[ROUTE_REGISTER];
            };
            const finish = (callback, value) => {
                if (settled) return;
                settled = true;
                cleanup();
                callback(value);
            };
            Object.defineProperty(win, ROUTE_REGISTER, {
                configurable: true,
                value: routes => { candidate = routes; }
            });
            scope.addCleanup(() => finish(reject, new Error('Route table stopped')));
            script.async = true;
            script.src = ROUTE_TABLE_SCRIPT;
            script.referrerPolicy = 'no-referrer';
            script.onload = () => {
                if (isValidRouteTable(candidate)) finish(resolve, candidate);
                else finish(reject, new Error('Invalid route table'));
            };
            script.onerror = () => finish(reject, new Error('Route table unavailable'));
            try { win.document.head.appendChild(script); }
            catch (error) { finish(reject, error); }
        }));
    }

    /** 路由表只能含有界 ASCII 功能鍵與鍵值完全相同的本機 index.html 目標。 */
    function isValidRouteTable(routes) {
        if (!routes || typeof routes !== 'object' || Array.isArray(routes) || !Object.isFrozen(routes)) return false;
        const keys = Object.keys(routes);
        if (keys.length === 0 || keys.length > 32) return false;
        return keys.every(key => {
            const descriptor = Object.getOwnPropertyDescriptor(routes, key);
            return /^[a-z][a-z0-9-]{0,31}$/.test(key) && key !== 'whoami' && key !== 'enroll' &&
                descriptor && OWN.call(descriptor, 'value') && descriptor.value === `/liff/${key}/index.html`;
        });
    }

    /** 探測固定 index.html 只使用無憑證 HEAD，消費／取消回應後才回傳有限分類。 */
    async function probeLiffRoute(win, scope, target) {
        const result = await scope.waitFor((async () => {
            const response = await win.fetch(target, {
                method: 'HEAD', credentials: 'omit', cache: 'no-store', redirect: 'error',
                referrerPolicy: 'no-referrer', signal: scope.signal
            });
            scope.assertActive();
            const contentType = response.headers?.get('content-type') ?? '';
            if (response.body) await response.body.cancel();
            scope.assertActive();
            return { status: response.status, contentType };
        })());
        if (result.status === 404) return 'missing';
        if (result.status === 200 && /^text\/html(?:\s*;|$)/i.test(result.contentType)) return 'available';
        return 'unavailable';
    }

    /**
     * 建立每頁獨立且冪等的資源 owner。清理只存 callback、不存身分或請求 headers；
     * pagehide 先中止所有等待，再移除 DOM listener 與清除頁面資料，禁止離頁後發布。
     */
    function createPageScope(win) {
        const controller = new win.AbortController();
        const cleanups = [];
        let closed = false;
        const scope = {
            signal: controller.signal,
            get closed() { return closed; },
            assertActive() {
                if (closed || controller.signal.aborted) throw new Error('Page operation stopped');
            },
            addCleanup(cleanup) {
                if (closed) cleanup(); else cleanups.push(cleanup);
            },
            listen(target, name, callback) {
                target.addEventListener(name, callback);
                scope.addCleanup(() => target.removeEventListener(name, callback));
            },
            dispose() {
                if (closed) return;
                closed = true;
                controller.abort();
                for (const cleanup of cleanups.splice(0)) cleanup();
            },
            /** 操作最多十秒；finally 等價的 settle 清除 timer 與取消註冊，不建立重試。 */
            waitFor(work) {
                return new Promise((resolve, reject) => {
                    let settled = false;
                    let timer;
                    const settle = (callback, value) => {
                        if (settled) return;
                        settled = true;
                        if (timer !== undefined) win.clearTimeout(timer);
                        controller.signal.removeEventListener('abort', abort);
                        callback(value);
                    };
                    const abort = () => settle(reject, new Error('Page operation stopped'));
                    Promise.resolve(work).then(value => settle(resolve, value), error => settle(reject, error));
                    if (controller.signal.aborted || closed) { abort(); return; }
                    controller.signal.addEventListener('abort', abort, { once: true });
                    timer = win.setTimeout(() => controller.abort(), 10000);
                });
            }
        };
        scope.listen(win, 'pagehide', () => scope.dispose());
        return scope;
    }

    /**
     * 固定同源 GET helper：同一 scope.signal 同時取消 fetch 與讀取回應，十秒包含
     * JSON 消費。失敗回應取消 body，禁止自動跟隨轉址將 Bearer 帶往其他位置。
     * 呼叫端只可傳固定產品路徑；本 helper 不保存 headers 或回應到模組狀態。
     */
    async function requestJson(win, scope, url, headers = {}) {
        scope.assertActive();
        return scope.waitFor((async () => {
            const response = await win.fetch(url, { method: 'GET', headers,
                cache: 'no-store', credentials: 'omit', redirect: 'error',
                referrerPolicy: 'no-referrer', signal: scope.signal });
            scope.assertActive();
            if (!response.ok) {
                if (response.body) await response.body.cancel();
                return { ok: false, status: response.status };
            }
            const data = await response.json();
            scope.assertActive();
            return { ok: true, status: response.status, data };
        })());
    }

    /** 只接受部署回應的真實 ID；空白／缺少固定回傳 null，其他設定故障拒絕。 */
    async function loadConfig(win, scope, speechMessageOa = false) {
        const response = await requestJson(win, scope, '/api/liff/config');
        if (!response.ok || !response.data || typeof response.data !== 'object') {
            throw new Error('Configuration unavailable');
        }
        const config = response.data;
        const normalizeMissingId = value => value === undefined || value === null ||
            (typeof value === 'string' && value.trim() === '') ? '' : value;
        const liffId = normalizeMissingId(config.liffId);
        const speechMessageLiffId = normalizeMissingId(config.speechMessageLiffId);
        const validateId = value => value === '' ||
            (typeof value === 'string' && value === value.trim() && value.length <= 128);
        const selectedLiffId = speechMessageOa ? speechMessageLiffId : liffId;
        if (!validateId(selectedLiffId))
            throw new Error('Invalid configuration');
        if (!selectedLiffId) return null;
        return {
            liffId,
            speechMessageLiffId,
            isDevelopment: config.isDevelopment === true
        };
    }

    /**
     * 首頁唯一導頁入口：config 不讀 location；bootstrap 內的 init 經 scope 有界等待。
     * 只在 init 成功後讀取一次查詢，多重 state 拒絕，缺省才用 whoami。
     * 真正 replace 前再次檢查離頁；錯誤固定顯示且不嘗試任何備援導頁。
     */
    async function startRouterPage(win) {
        const scope = createPageScope(win);
        const status = win.document.getElementById('page-status');
        const speechMessageOa = win.document.body?.dataset?.liffApp === 'speechmessage';
        try {
            const config = await loadConfig(win, scope, speechMessageOa);
            scope.assertActive();
            const liffId = speechMessageOa ? config?.speechMessageLiffId : config?.liffId;
            if (!liffId) { status.textContent = '尚未設定'; scope.dispose(); return scope; }
            const routes = speechMessageOa ? Object.assign(Object.create(null), SPEECHMESSAGE_ROUTES) : Object.create(null);
            if (!speechMessageOa && config.isDevelopment) routes.enroll = ENROLL;
            let registrationReview = null;
            await bootstrapRouter({ init: options => scope.waitFor(win.liff.init(options)) }, {
                liffId,
                routes,
                allowWhoami: !speechMessageOa,
                allowSpeechMessageOaRoutes: speechMessageOa,
                onInvalidRoute: speechMessageOa ? () => {
                    scope.assertActive();
                    status.textContent = '尚未開放';
                } : undefined,
                async prepareRoute(key) {
                    scope.assertActive();
                    if (!speechMessageOa && key !== 'whoami' && key !== 'enroll') {
                        Object.assign(routes, await loadRouteTable(win, scope));
                    }
                },
                readState() {
                    scope.assertActive();
                    const values = new win.URLSearchParams(win.location.search).getAll('liff.state');
                    if (values.length > 1) throw new Error('Ambiguous route');
                    if (values.length === 0) return speechMessageOa ? 'apply' : null;
                    const state = values[0];
                    if (!speechMessageOa && /^\/?admin\?review=/.test(state)) {
                        const id = state.slice(state.indexOf('=') + 1);
                        if (id.length !== 36 || !isGuid(id)) throw new Error('Invalid registration review route');
                        registrationReview = id.toLowerCase();
                        return 'admin';
                    }
                    return state;
                },
                async onRoute(target) {
                    scope.assertActive();
                    if (target === ENROLL) {
                        await consumeEnrollment(win, scope);
                        return;
                    }
                    if (target !== WHOAMI) {
                        const probe = await probeLiffRoute(win, scope, target);
                        scope.assertActive();
                        if (probe === 'missing') { status.textContent = '尚未開放'; return; }
                        if (probe !== 'available') throw new Error('LIFF route unavailable');
                    }
                    win.location.replace(registrationReview && target === '/liff/admin/index.html'
                        ? target + '?review=' + registrationReview : target);
                }
            });
        } catch (_error) {
            if (!scope.closed) status.textContent = '無法開啟頁面，請稍後再試。';
        }
        scope.dispose();
        return scope;
    }

    /**
     * 初始化已完成的唯一邀請操作。fragment 是明確 handoff，讀取後立即改寫固定
     * URL；只接受單一正規 token，沒有 tenant／role／userId。ID Token 每次向 SDK
     * 取得，不保存在模組、DOM listener 或 storage；完成清除局部參照，禁止自動重試。
     * fetch 與本文取消共用十秒及離頁 signal，晚到完成只能清理，不能發布成功。
     */
    async function consumeEnrollment(win, scope) {
        const status = win.document.getElementById('page-status');
        let token = '', idToken = '';
        try {
            scope.assertActive();
            const fragment = win.location.hash;
            win.history.replaceState(null, '', ENROLL);
            const parameters = new win.URLSearchParams(fragment.startsWith('#') ? fragment.slice(1) : '');
            const values = parameters.getAll('token');
            if (Array.from(parameters.keys()).length !== 1 || values.length !== 1 || values[0].length !== 43 ||
                !/^[A-Za-z0-9_-]{42}[AEIMQUYcgkosw048]$/.test(values[0])) throw new Error('Invalid invitation');
            token = values[0];
            idToken = win.liff.getIDToken();
            if (typeof idToken !== 'string' || !idToken || idToken.length > 16384) throw new Error('Identity unavailable');
            status.textContent = '正在加入測試教會，請稍候…';
            const code = await scope.waitFor((async () => {
                const response = await win.fetch('/api/liff/dev/enroll', {
                    method: 'POST', headers: { 'Content-Type': 'application/json', Authorization: `Bearer ${idToken}` },
                    body: JSON.stringify({ token }), credentials: 'omit', cache: 'no-store', redirect: 'error',
                    referrerPolicy: 'no-referrer', signal: scope.signal
                });
                // 無論成功、拒絕或離頁後才到達，都關閉本文；不讀取可能含有錯誤或身分的資料。
                if (response.body) await response.body.cancel();
                scope.assertActive();
                return response.status;
            })());
            scope.assertActive();
            status.textContent = code === 200 ? '已加入測試教會。' : '無法加入測試教會。';
        } catch (_error) {
            if (!scope.closed) status.textContent = '無法加入測試教會。';
        } finally { token = ''; idToken = ''; }
    }

    /**
     * M1 的輪次只用來選擇服務端有界計數；不讀 URL 憑據、不顯示碼。SDK 已經完成才
     * 綁定唯一 submit。欄位提交即清空，成功關閉，拒絕可人工重新輸入，離頁取消並排空。
     */
    function bindManualEnrollment(win, scope, round) {
        const status = win.document.getElementById('page-status');
        const form = win.document.getElementById('enrollment-form');
        const input = win.document.getElementById('enrollment-code');
        const button = win.document.getElementById('enrollment-submit');
        if (!form || !input || !button) throw new Error('Enrollment inputs unavailable');
        let pending = false;
        function clear() { input.value = ''; }
        scope.addCleanup(() => { clear(); input.disabled = true; button.disabled = true; form.hidden = true; });
        scope.listen(form, 'submit', event => {
            event.preventDefault();
            if (scope.closed || pending) return;
            pending = true;
            input.disabled = true;
            button.disabled = true;
            void submit();
        });
        clear();
        status.textContent = '請輸入本輪邀請碼。';
        form.hidden = false;
        input.disabled = false;
        button.disabled = false;

        async function submit() {
            let code = '', idToken = '';
            try {
                scope.assertActive();
                code = input.value.trim().toUpperCase();
                clear();
                if (!/^[ABCDEFGHJKMNPQRSTUVWXYZ23456789]{8}$/.test(code)) throw new Error('Invalid invitation shape');
                idToken = win.liff.getIDToken();
                if (typeof idToken !== 'string' || !idToken || idToken.length > 16384) throw new Error('Identity unavailable');
                status.textContent = '正在加入測試教會，請稍候…';
                const outcome = await scope.waitFor((async () => {
                    const response = await win.fetch('/api/liff/dev/enroll', {
                        method: 'POST', headers: { 'Content-Type': 'application/json', Authorization: `Bearer ${idToken}` },
                        body: JSON.stringify({ round, code }), credentials: 'omit', cache: 'no-store', redirect: 'error',
                        referrerPolicy: 'no-referrer', signal: scope.signal
                    });
                    if (response.body) await response.body.cancel();
                    scope.assertActive();
                    return response.status;
                })());
                scope.assertActive();
                if (outcome === 200) {
                    status.textContent = '已加入測試教會。';
                    scope.dispose();
                } else status.textContent = '無法加入測試教會。';
            } catch (_error) {
                if (!scope.closed) status.textContent = '無法加入測試教會。';
            } finally {
                code = ''; idToken = ''; pending = false;
                if (!scope.closed) {
                    if (scope.signal.aborted) scope.dispose();
                    else { input.disabled = false; button.disabled = false; }
                }
            }
        }
    }

    /**
     * 獨立邀請頁的唯一 owner。先讀固定公開 config 並確認 Development，再完整等待
     * SDK init，最後才讀 fragment／ID Token；所有出口關閉 scope、timer 與 listener。
     * 手機與官方 SDK 的 fragment 保留行為仍須實機驗收，離線測試不能冒稱完成。
     */
    async function startEnrollmentPage(win) {
        const scope = createPageScope(win);
        let manual = false;
        try {
            const config = await loadConfig(win, scope);
            scope.assertActive();
            if (!config || !config.isDevelopment) throw new Error('Enrollment unavailable');
            await scope.waitFor(win.liff.init({ liffId: config.liffId }));
            scope.assertActive();
            const query = new win.URLSearchParams(win.location.search);
            const rounds = query.getAll('round');
            if (rounds.length !== 0) {
                const round = rounds[0];
                if (rounds.length !== 1 || !/^[0-9a-f]{32}$/.test(round) || /^0{32}$/.test(round))
                    throw new Error('Invalid enrollment round');
                win.history.replaceState(null, '', ENROLL);
                bindManualEnrollment(win, scope, round);
                manual = true;
            } else await consumeEnrollment(win, scope);
        } catch (_error) {
            if (!scope.closed) win.document.getElementById('page-status').textContent = '無法加入測試教會。';
        } finally { if (!manual) scope.dispose(); }
        return scope;
    }

    return Object.freeze({ bootstrapRouter, startRouterPage, startEnrollmentPage, createPageScope,
        requestJson, loadConfig, loadRouteTable, probeLiffRoute, isGuid });
}));
