/*
檔案整體說明
目的與定位：管理好牧人開通申請 LIFF 頁面的單次表單生命週期，呼叫 G1-1 受保護 API。
主要功能與流程：先取得匿名唯讀設定並初始化 LINE LIFF SDK；取得 ID Token 後向受保護 existing API 取得或恢復伺服器簽發的表單識別，再將欄位、表單識別與 token 送至 POST apply。同一帳號重送沿用原識別，服務端再以 D365 替代鍵判斷冪等。
使用邊界與維護：不採用瀏覽器提供的 userId 或教會 ID；ID Token、表單識別與申請內容不寫入 URL、console 或錯誤畫面。sessionStorage 只保存短效表單識別，查詢透過標頭傳送；伺服器會依已驗證的帳號及 Channel 拒絕使用他人的識別，並為新填寫簽發新值。
資源與失敗：每個頁面僅一個 AbortController、LIFF script、pagehide listener 與最多 10 秒請求 timer；初始化失敗、未登入、送出成功或離頁時結束表單生命週期，移除監聽器、取消在途抓取並清空表單與身分變數。未知送出結果保留 correlation ID，表單仍可用原識別重送。
驗證方式：Node 測試以合成 LIFF SDK、fetch、storage 與 timer 驗證初始化順序、資料欄位、ID Token 來源、冪等重送及離頁清理；ASP.NET Kestrel 測試驗證後端身分與資料隔離。離線結果不代表 LINE 或 D365 實機驗收。
*/
(function (root, factory) {
    'use strict';
    const api = factory();
    if (typeof module === 'object' && module.exports) {
        module.exports = api;
    } else if (root && root.document && root.document.getElementById('application-form')) {
        void api.start(root);
    }
}(typeof globalThis !== 'undefined' ? globalThis : this, function () {
    'use strict';

    const CORRELATION_KEY = 'gs2-apply-correlation-v1';
    const SDK_URL = 'https://static.line-scdn.net/liff/edge/2/sdk.js';
    const REQUEST_TIMEOUT_MS = 10000;
    const CORRELATION_FORMAT = /^[A-Za-z0-9_-]{1,256}$/;

    function createScope(win) {
        const controller = new win.AbortController();
        const cleanups = [];
        let closed = false;
        const scope = {
            signal: controller.signal,
            get closed() { return closed; },
            assertActive() {
                if (closed || controller.signal.aborted) throw new Error('Stopped');
            },
            addCleanup(cleanup) {
                if (closed) {
                    cleanup();
                    return () => {};
                }
                cleanups.push(cleanup);
                return () => {
                    const index = cleanups.indexOf(cleanup);
                    if (index >= 0) cleanups.splice(index, 1);
                };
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
            waitFor(work) {
                return new Promise((resolve, reject) => {
                    let settled = false;
                    const timer = win.setTimeout(() => finish(reject, new Error('Timed out')), REQUEST_TIMEOUT_MS);
                    const abort = () => finish(reject, new Error('Stopped'));
                    let removeAbortCleanup = () => {};
                    function finish(callback, value) {
                        if (settled) return;
                        settled = true;
                        win.clearTimeout(timer);
                        controller.signal.removeEventListener('abort', abort);
                        removeAbortCleanup();
                        callback(value);
                    }
                    controller.signal.addEventListener('abort', abort, { once: true });
                    Promise.resolve(work).then(value => finish(resolve, value), error => finish(reject, error));
                    removeAbortCleanup = scope.addCleanup(abort);
                });
            }
        };
        scope.listen(win, 'pagehide', () => scope.dispose());
        return scope;
    }

    async function loadConfig(win, scope) {
        const response = await request(win, scope, '/api/liff/config');
        if (!response.ok || !response.data || typeof response.data.speechMessageLiffId !== 'string' ||
            response.data.speechMessageLiffId.length === 0 || response.data.speechMessageLiffId.length > 128) {
            throw new Error('Configuration unavailable');
        }
        return response.data.speechMessageLiffId;
    }

    async function loadSdk(win, scope) {
        if (win.liff && typeof win.liff.init === 'function') return;
        await scope.waitFor(new Promise((resolve, reject) => {
            const script = win.document.createElement('script');
            script.src = SDK_URL;
            script.async = true;
            script.referrerPolicy = 'no-referrer';
            const cleanup = () => {
                script.onload = null;
                script.onerror = null;
                script.remove();
            };
            const removeCleanup = scope.addCleanup(cleanup);
            const finish = callback => {
                removeCleanup();
                cleanup();
                callback();
            };
            script.onload = () => {
                if (win.liff && typeof win.liff.init === 'function') finish(resolve);
                else finish(() => reject(new Error('LIFF SDK unavailable')));
            };
            script.onerror = () => finish(() => reject(new Error('LIFF SDK unavailable')));
            win.document.head.appendChild(script);
        }));
    }

    async function request(win, scope, url, options = {}) {
        scope.assertActive();
        return scope.waitFor((async () => {
            const response = await win.fetch(url, {
                ...options,
                cache: 'no-store',
                credentials: 'omit',
                redirect: 'error',
                referrerPolicy: 'no-referrer',
                signal: scope.signal
            });
            scope.assertActive();
            if (response.body && !response.ok) {
                await response.body.cancel();
                return { ok: false, status: response.status };
            }
            const data = await response.json();
            scope.assertActive();
            return { ok: response.ok, status: response.status, data };
        })());
    }

    function readIdToken(win) {
        const token = win.liff.getIDToken();
        if (typeof token !== 'string' || token.length === 0 || token.length > 16384 ||
            Array.from(token).some(character => character <= ' ' || character > '~')) {
            throw new Error('Identity unavailable');
        }
        return token;
    }

    function correlationId(win) {
        const value = win.sessionStorage.getItem(CORRELATION_KEY);
        return typeof value === 'string' && CORRELATION_FORMAT.test(value) ? value : null;
    }

    async function initializeApplicant(win, scope) {
        const speechMessageLiffId = await loadConfig(win, scope);
        await loadSdk(win, scope);
        scope.assertActive();
        await scope.waitFor(win.liff.init({ liffId: speechMessageLiffId }));
        scope.assertActive();
        if (!win.liff.isLoggedIn()) {
            win.document.getElementById('status').textContent = '請先登入 LINE 後再申請。';
            return null;
        }
        return readIdToken(win);
    }

    async function ensureCorrelation(win, scope, idToken, currentId) {
        const headers = { Authorization: `Bearer ${idToken}` };
        if (currentId) headers['X-Application-Correlation'] = currentId;
        const outcome = await request(win, scope, '/api/onboarding/apply/existing', {
            method: 'GET',
            headers
        });
        scope.assertActive();
        if (!outcome.ok || !outcome.data || typeof outcome.data.correlationId !== 'string' ||
            !CORRELATION_FORMAT.test(outcome.data.correlationId)) throw new Error('Application unavailable');
        win.sessionStorage.setItem(CORRELATION_KEY, outcome.data.correlationId);
        return outcome.data;
    }

    function readSubmission(win, form) {
        const values = new win.FormData(form);
        const text = name => String(values.get(name) || '').trim();
        return {
            organizationName: text('organizationName'),
            organizationAddress: text('organizationAddress'),
            estimatedMemberCount: Number(text('estimatedMemberCount')),
            taxId: text('taxId'),
            registrationNumber: text('registrationNumber'),
            contactName: text('contactName'),
            contactPhone: text('contactPhone'),
            contactEmail: text('contactEmail'),
            consentAccepted: values.get('consentAccepted') === 'on'
        };
    }

    function applyOutcome(data) {
        if (data.outcome === 'Created' || data.outcome === 'AlreadySubmitted') {
            return { kind: 'success', message: '申請已送出。' };
        }
        if (data.outcome === 'ExistingOpenApplication' && typeof data.maskedCaseSuffix === 'string' &&
            /^[0-9A-Za-z]{4}$/.test(data.maskedCaseSuffix)) {
            return { kind: 'error', message: `已有申請中的案件，案件編號末四碼為 ${data.maskedCaseSuffix}。` };
        }
        return { kind: 'error', message: '目前無法送出申請，請稍後再試。' };
    }

    async function submit(win, scope, form, idToken, correlation) {
        const response = await request(win, scope, '/api/onboarding/apply', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json', Authorization: `Bearer ${idToken}` },
            body: JSON.stringify({ correlationId: correlation, ...readSubmission(win, form) })
        });
        if (!response.ok || !response.data) throw new Error('Application unavailable');
        return applyOutcome(response.data);
    }

    async function start(win) {
        const scope = createScope(win);
        const form = win.document.getElementById('application-form');
        const button = win.document.getElementById('submit-application');
        const status = win.document.getElementById('status');
        let idToken = '';
        let correlation = '';
        let submitting = false;
        const show = (message, kind = '') => {
            status.textContent = message;
            status.dataset.kind = kind;
        };
        button.disabled = true;
        scope.addCleanup(() => {
            idToken = '';
            correlation = '';
            form.reset();
            button.disabled = true;
        });
        try {
            const initializedToken = await initializeApplicant(win, scope);
            if (scope.closed) return scope;
            if (initializedToken === null) {
                scope.dispose();
                return scope;
            }
            idToken = initializedToken;
            const existing = await ensureCorrelation(win, scope, idToken, correlationId(win));
            scope.assertActive();
            correlation = existing.correlationId;
            if (existing.outcome === 'AlreadySubmitted') {
                show('此申請已送出。', 'success');
                form.hidden = true;
                scope.dispose();
                return scope;
            }
            show('');
            scope.listen(form, 'submit', event => {
                event.preventDefault();
                if (scope.closed || submitting || !form.reportValidity()) return;
                submitting = true;
                button.disabled = true;
                show('正在送出申請…');
                void submit(win, scope, form, idToken, correlation).then(result => {
                    if (scope.closed) return;
                    show(result.message, result.kind);
                    if (result.kind === 'success') {
                        form.hidden = true;
                        scope.dispose();
                    }
                }).catch(() => {
                    if (!scope.closed) show('送出結果尚未確認。請保持本頁並再次送出，系統會沿用原申請。', 'error');
                }).finally(() => {
                    submitting = false;
                    if (!scope.closed && !form.hidden) button.disabled = false;
                });
            });
            button.disabled = false;
        } catch (_error) {
            if (!scope.closed) {
                show('無法開啟申請頁，請稍後再試。', 'error');
                scope.dispose();
            }
        }
        return scope;
    }

    return Object.freeze({ start, createScope, loadConfig, loadSdk, request, readIdToken,
        ensureCorrelation, readSubmission, applyOutcome, submit, correlationId });
}));
