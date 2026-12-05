/*
檔案整體說明
目的與定位：載入好牧人 2.0 已核准申請的啟用方案，供申請人在 LINE 查看伺服器核定的試用及直接付款資訊。
主要功能與流程：借用共用 LIFF owner 初始化固定 SpeechMessage SDK、查詢正式案件報價與已保存的付款狀態，再依本人明確點選提交單一方案。已有提交時只顯示付款狀態，付款確認而池滿時顯示等待教會名額；銀行付款頁由已授權的同源回應提供。
使用邊界與維護：案件 ID 只是查找提示，後端重新驗人、定價及驗證銀行來源。SDK 憑據只放入當次同源請求標頭，不寫入網址、儲存區、訊息或錯誤。
資源與失敗：同頁只提交一次並停用兩個選項。傳輸或結果未明時可手動查原單，每頁同時只允許一次查詢。離頁中止等待，清除報價與監聽，封鎖遲到的導頁。
驗證方式：Node 合成 LIFF、window 和 fetch 核對身分、單次提交、離頁及 HTTPS 導頁。Kestrel 驗證 API 授權。手機登入及永豐沙箱仍依 G1-3 驗收。
*/
(function (root, factory) {
    'use strict';
    if (typeof module === 'object' && module.exports) {
        module.exports = factory(require('../liff-router.js'));
    } else {
        void factory(root.LiffRouter).start(root);
    }
}(typeof globalThis !== 'undefined' ? globalThis : this, function (liffRouter) {
    'use strict';

    const PROCESSING = '付款確認中，請勿重複付款。';

    /** 付款結果只取服務端狀態，未知值仍顯示確認中。 */
    function paymentMessage(status) {
        switch (status) {
            case 'confirmed': return '付款已確認，系統將接續開通。';
            case 'waitingForSlot': return '付款已確認，正在等待教會名額。';
            case 'declined': return '銀行已拒絕本次付款。';
            case 'cancelled': return '銀行已確認取消本次付款。';
            default: return PROCESSING;
        }
    }

    /** 只顯示由伺服器提供、可無損表示的正額 TWD。 */
    function formatPrice(amount) {
        if (!Number.isInteger(amount) || amount < 1 || amount > 2000000)
            throw new Error('Invalid activation price');
        return 'NT$' + new Intl.NumberFormat('zh-TW').format(amount);
    }

    /** 先把兩個選項轉為本次顯示候選，任一已回覆的方案格式不符就不發布。 */
    function prepareOffers(quote) {
        if (quote?.currency !== 'TWD') throw new Error('Invalid activation currency');
        let trial = '';
        if (quote.trial !== null) {
            const { days, requiresCardBinding, amount } = quote.trial;
            if (!Number.isInteger(days) || days < 1 || days > 30 || typeof requiresCardBinding !== 'boolean' ||
                (!requiresCardBinding && amount !== null)) throw new Error('Invalid trial terms');
            trial = requiresCardBinding
                ? `${days} 天，綁卡金額 ${formatPrice(amount)}`
                : `${days} 天，免綁卡`;
        }
        return { trial, direct: quote.direct === null ? '' : formatPrice(quote.direct.amount) };
    }

    /** 每次操作向 SDK 取憑據，頁面不跨操作保存。 */
    function authorization(win) {
        const token = win.liff.getIDToken();
        if (typeof token !== 'string' || token.length === 0 || token.length > 16384 || /[^\x21-\x7e]/.test(token))
            throw new Error('LIFF identity unavailable');
        return { Authorization: `Bearer ${token}` };
    }

    /** 送出一個固定方案。頁面價格只用於顯示，後端另驗案件與金額。 */
    async function submitPayment(win, scope, path) {
        scope.assertActive();
        return scope.waitFor((async () => {
            const response = await win.fetch(path, {
                method: 'POST', headers: authorization(win), signal: scope.signal,
                cache: 'no-store', credentials: 'omit', redirect: 'error', referrerPolicy: 'no-referrer'
            });
            scope.assertActive();
            if (!response.ok) {
                if (response.body) await response.body.cancel();
                return null;
            }
            const result = await response.json();
            scope.assertActive();
            return result;
        })());
    }

    /** 付款結果未明時只開放查單，已有終態就關閉查詢。離頁由同一頁面 scope 統一清理。 */
    function showPaymentCheck(win, scope, path, status) {
        const button = win.document.getElementById('payment-status-check');
        button.hidden = false;
        button.disabled = scope.signal.aborted;
        scope.addCleanup(() => {
            button.hidden = true;
            button.disabled = true;
            status.textContent = '請從 LINE 重新開啟啟用連結。';
        });
        scope.listen(button, 'click', async () => {
            if (scope.closed || button.disabled) return;
            button.disabled = true;
            try {
                const result = await submitPayment(win, scope, `${path}/payment-status`);
                scope.assertActive();
                const message = paymentMessage(result?.status);
                status.textContent = message;
                button.hidden = message !== PROCESSING;
            } catch (_error) {
                // 查詢未確認時保留原提示；沒有任何付款重送。
            } finally {
                button.disabled = scope.closed || scope.signal.aborted || button.hidden;
            }
        });
    }

    /** 從固定產品組態核身再查報價。頁面只在兩個選項都驗證完成且未離頁時發布。 */
    async function start(win) {
        const status = win.document.getElementById('activation-status');
        if (!liffRouter || typeof win.liff?.init !== 'function') {
            status.textContent = '無法開啟這筆申請的啟用方案。';
            return;
        }

        const scope = liffRouter.createPageScope(win);
        let keepPageOpen = false;
        try {
            const config = await liffRouter.loadConfig(win, scope, true);
            if (!config) throw new Error('SpeechMessage LIFF unavailable');
            scope.assertActive();
            await scope.waitFor(win.liff.init({ liffId: config.speechMessageLiffId }));
            scope.assertActive();
            if (!win.liff.isLoggedIn()) {
                status.textContent = '請先登入 LINE，再開啟啟用連結。';
                return;
            }

            const [applicationId, duplicate] = new win.URLSearchParams(win.location.search).getAll('applicationId');
            if (duplicate !== undefined || !liffRouter.isGuid(applicationId))
                throw new Error('Invalid activation case');
            const path = `/api/onboarding/activate/${applicationId}`;
            const response = await liffRouter.requestJson(win, scope, `${path}/quote`, authorization(win));
            if (!response.ok) throw new Error('Activation quote rejected');
            scope.assertActive();
            if (response.data?.paymentStatus != null) {
                status.textContent = paymentMessage(response.data.paymentStatus);
                if (status.textContent === PROCESSING) {
                    showPaymentCheck(win, scope, path, status);
                    keepPageOpen = true;
                }
                return;
            }
            const offers = prepareOffers(response.data);
            if (!offers.trial && !offers.direct) {
                status.textContent = '目前沒有可用的啟用方案。';
                return;
            }
            const rows = Object.entries(offers).map(([mode, price]) => ({
                mode, price,
                label: win.document.getElementById(`${mode}-price`),
                section: win.document.getElementById(`${mode}-offer`),
                button: win.document.getElementById(`${mode}-submit`)
            }));
            scope.addCleanup(() => {
                for (const { label, section, button } of rows) {
                    label.textContent = '';
                    section.hidden = true;
                    button.disabled = true;
                }
                status.textContent = '請從 LINE 重新開啟啟用連結。';
            });
            let submitted = false;
            for (const { mode, price, label, section, button } of rows) {
                label.textContent = price;
                section.hidden = !price;
                button.disabled = !price || (mode === 'trial' && !response.data.trial.requiresCardBinding);
                if (button.disabled) continue;

                scope.listen(button, 'click', async () => {
                    if (scope.closed || submitted) return;
                    submitted = true;
                    for (const row of rows) row.button.disabled = true;
                    status.textContent = PROCESSING;
                    try {
                        const result = await submitPayment(win, scope, `${path}/payment/${mode}`);
                        scope.assertActive();
                        if (result?.status === 'checkout') {
                            const target = new win.URL(result.checkoutUrl);
                            if (target.protocol === 'https:' && !target.username && !target.password && !target.hash) {
                                win.location.assign(target.href);
                                return;
                            }
                        } else {
                            status.textContent = paymentMessage(result?.status);
                        }
                    } catch (_error) {
                        // 付款可能已送達，維持確認中的提示並保留提交鎖。
                    }
                    if (!scope.closed && status.textContent === PROCESSING)
                        showPaymentCheck(win, scope, path, status);
                });
            }
            status.textContent = '';
            keepPageOpen = true;
        } catch (_error) {
            if (!scope.closed) status.textContent = '無法開啟這筆申請的啟用方案。';
        } finally {
            if (!keepPageOpen) scope.dispose();
        }
    }

    return Object.freeze({ start });
}));
