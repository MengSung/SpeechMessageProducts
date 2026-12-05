/*
 * 檔案整體說明
 * 目的與定位：處理 T00 3a 宮格或核准通知的專用 LIFF 落地頁。
 * 主要流程：使用 Host 公開設定的固定 SpeechMessage LIFF ID 等待官方 SDK，核身後將合法提示交給同源入口。只依入口交付的正式主鍵導向固定付款頁。
 * 信任與隔離：提示不授權，不從網址讀 LIFF ID 或目的地。短期身分權杖只在入口請求標頭，不寫入網址、儲存區或診斷。
 * 資源與驗證：共用頁面 scope 管理 SDK 等待、有界 fetch 與離頁取消。方案頁缺席或本人核對失敗時不導頁。Node 合成測試核對兩種入口與離頁取消。
 */
(function (root, factory) {
    'use strict';
    if (typeof module === 'object' && module.exports) {
        module.exports = factory(require('../../liff-router.js'));
    } else {
        void factory(root.LiffRouter).start(root);
    }
}(typeof globalThis !== 'undefined' ? globalThis : this, function (liffRouter) {
    'use strict';

    /** 只在核身及伺服器查詢成功後導頁。離頁立即取消作業，任何錯誤都使用固定狀態。 */
    async function start(win) {
        const status = win.document.getElementById('activation-entry-status');
        const scope = liffRouter.createPageScope(win);
        try {
            const config = await liffRouter.loadConfig(win, scope, true);
            if (!config) throw new Error('SpeechMessage LIFF unavailable');
            await scope.waitFor(win.liff.init({ liffId: config.speechMessageLiffId }));
            scope.assertActive();
            if (!win.liff.isLoggedIn()) {
                status.textContent = '請先登入 LINE，再開啟啟用連結。';
                return;
            }

            const query = new win.URLSearchParams(win.location.search);
            const [hint, duplicate] = query.getAll('applicationId');
            const [mode, duplicateMode] = query.getAll('mode');
            const preferred = duplicateMode === undefined && (mode === 'trial' || mode === 'paid') ? mode : null;
            if (duplicate !== undefined || (hint !== undefined && !liffRouter.isGuid(hint)))
                throw new Error('Invalid activation case hint');
            const token = win.liff.getIDToken();
            if (typeof token !== 'string' || token.length === 0 || token.length > 16384 || /[^!-~]|,/.test(token))
                throw new Error('LIFF identity unavailable');
            const suffix = hint === undefined ? '' : '?applicationId=' + encodeURIComponent(hint);
            const result = await liffRouter.requestJson(win, scope, '/api/onboarding/activate/entry' + suffix,
                { Authorization: 'Bearer ' + token });
            const id = result.data?.applicationId;
            if (!result.ok || !liffRouter.isGuid(id) || (hint && hint.toLowerCase() !== id.toLowerCase()))
                throw new Error('Activation case unavailable');

            const target = '/liff/apply/activate.html';
            const probe = await liffRouter.probeLiffRoute(win, scope, target);
            scope.assertActive();
            if (probe === 'missing') {
                status.textContent = '啟用方案尚未開放。';
                return;
            }
            if (probe !== 'available') throw new Error('Activation page unavailable');
            const preference = preferred === null ? '' : '&mode=' + preferred;
            win.location.replace(target + '?applicationId=' + encodeURIComponent(id) + preference);
        } catch (_error) {
            if (!scope.closed) status.textContent = '無法開啟這筆申請的啟用方案。';
        } finally {
            scope.dispose();
        }
    }

    return Object.freeze({ start });
}));
