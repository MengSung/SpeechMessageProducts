/*
檔案整體說明
目的與定位：G4-4 營運空殼的前端控制，核身並只取伺服器回傳的兩個正式數字。
主要功能與流程：以部署的公開 SpeechMessage LIFF app 及官方 SDK 取得當次憑據，
向同源固定 API 讀取。成功值須為兩個可精確呈現的非負整數，才一次更新兩欄。
使用邊界與維護：不使用 URL 身分、localStorage、Session 或其他使用者資料。共用頁面
scope 擁有 fetch 與取消。離頁清除兩個數字，bfcache 回復重新核權，錯誤只顯示固定提示。
*/
(function (root, factory) {
    'use strict';
    if (typeof module === 'object' && module.exports) {
        module.exports = factory;
    } else {
        void factory(root.LiffRouter).start(root);
    }
}(typeof globalThis !== 'undefined' ? globalThis : this, function (router) {
    'use strict';

    /** 等候官方驗證及本次 F8，只有同源回覆兩個整數才顯示數字。 */
    async function start(win) {
        const status = win.document.getElementById('operations-status');
        const numbers = win.document.getElementById('operations-numbers');
        const slots = win.document.getElementById('operations-slots');
        const quota = win.document.getElementById('operations-quota');
        const clean = () => {
            numbers.hidden = true;
            slots.textContent = '';
            quota.textContent = '';
            status.textContent = '正在確認營運權限…';
        };

        clean();

        // 頁面 scope 負責取消在途作業。這兩個頁生命週期事件另處理已呈現數字的快取還原。
        const lifecycle = new win.AbortController();
        win.addEventListener('pagehide', event => {
            clean();
            if (!event.persisted) lifecycle.abort();
        }, { once: true, signal: lifecycle.signal });
        win.addEventListener('pageshow', event => {
            if (!event.persisted) return;
            lifecycle.abort();
            win.location.reload();
        }, { signal: lifecycle.signal });
        const scope = router.createPageScope(win);
        try {
            const config = await router.loadConfig(win, scope, true);
            if (!config) throw new Error('Operations LIFF unavailable');
            await scope.waitFor(win.liff.init({ liffId: config.speechMessageLiffId }));
            scope.assertActive();
            if (!win.liff.isLoggedIn()) {
                status.textContent = '請從音訊科技 LINE 官方帳號開啟。';
                return;
            }

            const token = win.liff.getIDToken();
            if (typeof token !== 'string' || token.length === 0 || token.length > 16384 || /[^!-~]|,/.test(token))
                throw new Error('LIFF identity unavailable');
            const result = await router.requestJson(win, scope, '/api/gs2/operations/dashboard', { Authorization: 'Bearer ' + token });
            scope.assertActive();
            if (result.status === 401 || result.status === 403) {
                status.textContent = '目前沒有營運儀表板讀取權限。';
                return;
            }
            const counts = result.data;
            if (!result.ok || !counts || Object.keys(counts).length !== 2 ||
                !Number.isSafeInteger(counts.availableSlots) || counts.availableSlots < 0 ||
                !Number.isSafeInteger(counts.remainingMessageQuota) || counts.remainingMessageQuota < 0)
                throw new Error('Operations snapshot unavailable');
            slots.textContent = counts.availableSlots.toLocaleString('zh-TW');
            quota.textContent = counts.remainingMessageQuota.toLocaleString('zh-TW');
            numbers.hidden = false;
            status.textContent = '';
        } catch (_error) {
            if (!scope.closed) status.textContent = '目前無法讀取營運儀表板。';
        } finally {
            scope.dispose();
        }
    }

    return Object.freeze({ start });
}));
