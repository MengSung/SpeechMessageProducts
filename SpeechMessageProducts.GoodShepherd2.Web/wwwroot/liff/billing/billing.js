/*
檔案整體說明
目的與定位：G4-1 本人帳單頁面控制器，沿用 LIFF 的同源授權與頁面資源 owner。
主要功能與流程：讀本人摘要，驗固定欄位後以文字顯示。未知只查同一原單，
只有伺服器標示可補繳且分類明確時才可讀取既有虛擬帳號。本頁無建單或扣款操作。
使用邊界與維護：Bearer 只保留在已開啟頁面的 scope，用於核對同一次登入，清除畫面或離頁就釋放。帳務資料不持久化。
清理與失敗：離頁或逾時取消等待並清空畫面，所有操作串行。逾時、未識別狀態及
不相符的回覆只顯示無法確認，無自動重送。合成測試檢查原單、未知和頁面排空。
*/
(function (root, factory) {
    'use strict';
    if (typeof module === 'object' && module.exports) module.exports = factory();
    else void factory().start(root, root.LiffRouter);
}(typeof window !== 'undefined' ? window : globalThis, function () {
    'use strict';

    const idPattern = /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i;
    const rejected = 'KnownRejected';
    const statuses = Object.freeze({
        Unknown: '付款結果尚無法確認。可查詢同一張原單。',
        Paid: '已入帳。',
        KnownRejected: '原單未付款。',
        Due: '帳款待繳。',
        RejectedForMismatch: '付款需由帳務人員核對。',
        OrderMissing: '付款需由帳務人員核對。'
    });

    /** 驗證正規帳期、唯一帳單與明確幣別，只有核定分類可改畫面。 */
    function validateBill(data, originalId) {
        if (!data || !idPattern.test(data.billId) || (originalId && data.billId !== originalId) ||
            !/^\d{4}-\d{2}$/.test(data.period) || !/^\d{4}-\d{2}-\d{2}$/.test(data.dueDate) ||
            data.amount?.currency !== 'TWD' || !Number.isFinite(data.amount.amount) || data.amount.amount <= 0 ||
            !Object.hasOwn(statuses, data.status) || typeof data.canUseVirtualAccount !== 'boolean') {
            throw new Error('Unconfirmed bill');
        }
    }

    /** 郵件、付款或銀行系統均不在本頁控制範圍，只向本產品固定同源路徑取得已授權資料。 */
    async function start(win, router) {
        const scope = router.createPageScope(win);
        const element = key => win.document.getElementById('billing-' + key);
        const status = element('status');
        const billPanel = element('bill');
        const login = element('login');
        const check = element('check');
        const account = element('account');
        const accountDetail = element('account-detail');
        let currentBill;
        let authenticatedToken;
        let busy = false;

        function clearAccount() {
            accountDetail.textContent = '';
            accountDetail.hidden = true;
        }

        function clear() {
            currentBill = undefined;
            authenticatedToken = undefined;
            status.textContent = '';
            billPanel.hidden = check.hidden = account.hidden = login.hidden = true;
            for (const field of ['period', 'amount', 'due']) element(field).textContent = '';
            clearAccount();
        }

        scope.addCleanup(clear);

        /** 先核對頁面與本次登入，回覆返回時再核對；拒絕重導與非本頁身分。 */
        function request(path, method = 'GET') {
            scope.assertActive();
            if (!authenticatedToken || win.liff.getIDToken() !== authenticatedToken) throw new Error('Login changed');
            const headers = { Authorization: 'Bearer ' + authenticatedToken };
            if (method === 'GET') return router.requestJson(win, scope, path, headers);
            return scope.waitFor((async () => {
                const response = await win.fetch(path, { method, headers, signal: scope.signal,
                    credentials: 'omit', cache: 'no-store', redirect: 'error', referrerPolicy: 'no-referrer' });
                if (response.status === 200) return { ok: true, data: await response.json() };
                if (response.body) await response.body.cancel();
                return { ok: false, status: response.status };
            })());
        }

        function verifyLogin() {
            scope.assertActive();
            if (win.liff.getIDToken() !== authenticatedToken) throw new Error('Login changed');
        }

        function publish(data, originalId) {
            verifyLogin();
            validateBill(data, originalId);
            currentBill = data;
            element('period').textContent = data.period;
            element('due').textContent = data.dueDate;
            element('amount').textContent = new Intl.NumberFormat('zh-TW', {
                style: 'currency', currency: data.amount.currency
            }).format(data.amount.amount);
            status.textContent = statuses[data.status];
            check.hidden = data.status !== 'Unknown';
            account.hidden = !data.canUseVirtualAccount || (data.status !== rejected && data.status !== 'Due');
            billPanel.hidden = false;
        }

        /** 點擊只讀相同正式帳單，一次一項。讀帳號前以相同授權再次核對。 */
        async function readOriginal(action) {
            const control = action === 'payment-status' ? check : account;
            if (busy || scope.closed || control.hidden || !currentBill) return;
            busy = true;
            check.disabled = account.disabled = true;
            clearAccount();
            const originalId = currentBill.billId;
            try {
                const result = await request('/api/billing/bills/' + originalId + '/' + action, 'POST');
                verifyLogin();
                if (!result.ok) throw new Error('Original bill unavailable');
                if (action === 'payment-status') {
                    publish(result.data, originalId);
                    return;
                }
                const data = result.data;
                if (data?.billId !== originalId || !/^\d{3}$/.test(data.bankCode) ||
                    !/^\d{8,20}$/.test(data.account) || !(Date.parse(data.expiresAt) > Date.now())) {
                    throw new Error('Virtual account unavailable');
                }
                accountDetail.textContent = '銀行代碼 ' + data.bankCode + '，帳號 ' + data.account;
                accountDetail.hidden = false;
            } catch (_error) {
                if (!scope.closed) {
                    clear();
                    status.textContent = '目前無法確認帳務。';
                }
            } finally {
                busy = false;
                if (!scope.closed) check.disabled = account.disabled = false;
            }
        }

        scope.listen(check, 'click', () => { void readOriginal('payment-status'); });
        scope.listen(account, 'click', () => { void readOriginal('virtual-account'); });
        scope.listen(login, 'click', async () => {
            if (scope.closed || login.hidden || login.disabled) return;
            login.disabled = true;
            try { await scope.waitFor(win.liff.login()); }
            catch (_error) { if (!scope.closed) status.textContent = '目前無法登入 LINE。'; }
            finally { if (!scope.closed) login.disabled = false; }
        });
        try {
            const config = await router.loadConfig(win, scope);
            if (!config) throw new Error('Billing is unavailable');
            await scope.waitFor(win.liff.init({ liffId: config.liffId }));
            scope.assertActive();
            authenticatedToken = win.liff.getIDToken();
            if (!authenticatedToken) {
                status.textContent = '請登入 LINE 後查看帳務。';
                login.hidden = false;
                return scope;
            }
            const result = await request('/api/billing/current');
            verifyLogin();
            if (result.status === 401) {
                clear();
                status.textContent = '請登入 LINE 後查看帳務。';
                login.hidden = false;
            } else if (result.status === 404) {
                status.textContent = '目前沒有可查看的帳單。';
            } else if (result.ok) {
                publish(result.data);
            } else {
                throw new Error('Billing is unavailable');
            }
        } catch (_error) {
            if (!scope.closed) {
                clear();
                status.textContent = '目前無法確認帳務。';
            }
        }
        return scope;
    }

    return Object.freeze({ start });
}));
